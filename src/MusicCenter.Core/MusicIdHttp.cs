using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
namespace MusicCenter.Core;

/// <summary>Keeps requests to one server apart, retries included. Share one instance per server.</summary>
public sealed class RateGate(TimeSpan interval, TimeProvider? clock = null)
{
    // MusicBrainz allows one request a second for the whole application, so its gate is static.
    public static readonly RateGate MusicBrainz = new(TimeSpan.FromSeconds(1.05)), AcoustId = new(TimeSpan.FromSeconds(.4)), Gracenote = new(TimeSpan.FromSeconds(.3));

    /// <summary>Longest silent wait; a server that asks for more is reported as busy instead.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30); static readonly TimeSpan MaxHold = TimeSpan.FromDays(1);
    readonly TimeProvider _clock = clock ?? TimeProvider.System; readonly SemaphoreSlim _turn = new(1, 1); readonly Lock _lock = new(); DateTimeOffset _next;
    public TimeProvider Clock => _clock;
    // Wall clock can jump; monotonic time cannot.
    readonly long _start = (clock ?? TimeProvider.System).GetTimestamp();
    DateTimeOffset Now => DateTimeOffset.UnixEpoch + _clock.GetElapsedTime(_start);

    /// <summary>Throws RateLimited when the server has asked for a longer pause than anyone should sit through.</summary>
    public async Task WaitAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                TimeSpan d; lock (_lock) { d = _next - Now; if (d <= TimeSpan.Zero) { _next = Now + interval; return; } }
                if (d > MaxWait) throw new MusicIdException(MusicIdError.RateLimited, "The service is busy.") { RetryAfter = d };
                await Task.Delay(d < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : d, _clock, ct).ConfigureAwait(false);
            }
        }
        finally { _turn.Release(); }
    }
    /// <summary>Nobody asks again before this much time has passed.</summary>
    public void Hold(TimeSpan d) { if (d > MaxHold) d = MaxHold; lock (_lock) if (Now + d > _next) _next = Now + d; }
}

/// <summary>Requests of one lookup that can do without each other: failures are noted, and asking ends when they pile up.</summary>
sealed class Partial(int limit = 4)
{
    int _cost; public MusicIdException? Failed { get; private set; }
    /// <summary>A server that is unreachable or wants a pause will not do better on the next question; one bad answer says little.</summary>
    public bool Stop => _cost >= limit;
    public void Note(MusicIdException e) { Failed ??= e; _cost += e.Reason switch { MusicIdError.RateLimited or MusicIdError.NotConfigured => limit, MusicIdError.Offline => 2, _ => 1 }; }
    public async Task<T?> Try<T>(Func<Task<T?>> ask) where T : class
    {
        if (Stop) return null;
        try { return await ask().ConfigureAwait(false); } catch (MusicIdException e) { Note(e); return null; }
    }
    /// <summary>The results, or the failure when there are none. The warning is for results that may lack something.</summary>
    public IReadOnlyList<T> End<T>(IReadOnlyList<T> found, string service, out string? warning)
    {
        if (found.Count == 0 && Failed != null) throw Failed;
        warning = Failed == null ? null : $"{service}: the result may be incomplete. {Failed.Message}"; return found;
    }
}

/// <summary>HTTPS client of the lookup services: rate limit, retry, size and time limits, checked redirects, disk cache.</summary>
sealed class MusicIdHttp : IDisposable
{
    const int Attempts = 3;
    readonly HttpClient _http; readonly string _dir; readonly TimeSpan _timeout; readonly long _maxCache; readonly TimeSpan _maxAge; readonly Lock _lock = new(); long _size = -1;

    public MusicIdHttp(string cacheDir, HttpMessageHandler? handler, TimeSpan? timeout = null, long maxCache = 200 << 20, TimeSpan? maxAge = null)
    {
        // Redirects are followed here, not by the handler, so that each step is checked.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) }, handler == null) { Timeout = Timeout.InfiniteTimeSpan };
        _dir = cacheDir; _timeout = timeout ?? TimeSpan.FromSeconds(25); _maxCache = maxCache; _maxAge = maxAge ?? TimeSpan.FromDays(30);
    }

    /// <summary>
    /// Null = 404. <paramref name="key"/> names the cache entry and must not hold credentials; null = do not cache.
    /// Only answers <paramref name="parse"/> accepts are cached.
    /// </summary>
    public async Task<T?> Get<T>(Func<HttpRequestMessage> request, string? key, int maxBytes, RateGate? gate, Func<byte[], T> parse, CancellationToken ct) where T : class
    {
        var file = key == null ? null : Path.Combine(_dir, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
        if (file != null && ReadCache(file) is { } old) { if (old.Length == 0) return null; try { return parse(old); } catch (Exception e) when (IsBad(e) || e is MusicIdException) { } }
        var body = await Send(request, maxBytes, gate, ct).ConfigureAwait(false);
        if (body == null) { WriteCache(file, []); return null; }
        T r; try { r = parse(body); } catch (Exception e) when (IsBad(e)) { throw new MusicIdException(MusicIdError.ServerError, "The service sent an answer that cannot be read.", e); }
        WriteCache(file, body); return r;
    }
    static bool IsBad(Exception e) => e is JsonException or XmlException or InvalidDataException or FormatException;

    async Task<byte[]?> Send(Func<HttpRequestMessage> request, int maxBytes, RateGate? gate, CancellationToken ct)
    {
        var clock = gate?.Clock ?? TimeProvider.System;
        for (var attempt = 1; ; attempt++)
        {
            if (gate != null) await gate.WaitAsync(ct).ConfigureAwait(false);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(_timeout);
            try
            {
                using var res = await Follow(request(), limit.Token).ConfigureAwait(false); var code = (int)res.StatusCode;
                if (code == 404) return null;
                if (code is 429 or 500 or 502 or 503 or 504)
                {
                    var ask = res.Headers.RetryAfter is { } h ? h.Delta ?? h.Date - clock.GetUtcNow() : null; if (ask < TimeSpan.Zero) ask = TimeSpan.Zero;
                    var wait = ask ?? TimeSpan.FromSeconds(1 << attempt); gate?.Hold(wait);
                    if (attempt == Attempts || wait > RateGate.MaxWait)
                        throw new MusicIdException(code == 429 || ask != null ? MusicIdError.RateLimited : MusicIdError.ServerError, code is 429 or 503 ? "The service is busy." : $"The service answered {code}.") { RetryAfter = wait };
                    if (gate == null) await Task.Delay(wait, clock, ct).ConfigureAwait(false);
                    continue;
                }
                // AcoustID explains a refusal in the body of a 400.
                if (code is >= 200 and < 300 or 400) { var b = await Read(res, maxBytes, limit.Token).ConfigureAwait(false); if (code != 400 || b.Length > 0 && b[0] == '{' && b.AsSpan().IndexOf("\"status\""u8) >= 0) return b; }
                throw new MusicIdException(code >= 500 ? MusicIdError.ServerError : MusicIdError.Refused, $"The service answered {code}.");
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new MusicIdException(MusicIdError.Offline, "The service did not answer in time.", e); }
            catch (Exception e) when (e is HttpRequestException or IOException) { throw new MusicIdException(MusicIdError.Offline, "The service cannot be reached.", e); }
            // Damaged compression: Brotli reports it as an InvalidOperationException, the others as InvalidDataException.
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException and not ObjectDisposedException) { throw new MusicIdException(MusicIdError.ServerError, "The service sent an answer that cannot be read.", e); }
        }
    }

    async Task<HttpResponseMessage> Follow(HttpRequestMessage first, CancellationToken ct)
    {
        Uri? next = null;
        for (var hop = 0; ; hop++)
        {
            using var req = next == null ? first : new HttpRequestMessage(HttpMethod.Get, next);
            if (req.RequestUri is not { IsAbsoluteUri: true, Scheme: "https" }) throw new MusicIdException(MusicIdError.Refused, "Only HTTPS addresses are used.");
            req.Headers.TryAddWithoutValidation("User-Agent", "MusicCenterNative/1.0");
            var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)res.StatusCode is not (301 or 302 or 303 or 307 or 308) || res.Headers.Location is not { } to) return res;
            res.Dispose();
            // A query with a body carries the user's key; it goes nowhere but where it was addressed.
            if (req.Method != HttpMethod.Get || hop == 5) throw new MusicIdException(MusicIdError.Refused, "The service redirected the request.");
            next = Uri.TryCreate(req.RequestUri, to, out var u) ? Secure(u) : throw new MusicIdException(MusicIdError.ServerError, "The service redirected to an address that is none.");
        }
    }

    /// <summary>The cover archive still writes http:// addresses in places, although it serves the same over https.</summary>
    public static Uri Secure(Uri u) => u is { Scheme: "http", IsDefaultPort: true } ? new UriBuilder(u) { Scheme = "https", Port = -1 }.Uri : u;

    static async Task<byte[]> Read(HttpResponseMessage res, int max, CancellationToken ct)
    {
        if (res.Content.Headers.ContentLength > max) throw TooBig();
        using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false); using var m = new MemoryStream(); var b = new byte[65536];
        for (int n; (n = await s.ReadAsync(b, ct).ConfigureAwait(false)) > 0;) { if (m.Length + n > max) throw TooBig(); m.Write(b, 0, n); }
        return m.ToArray();
    }
    static MusicIdException TooBig() => new(MusicIdError.ServerError, "The answer is too large.");

    public static HttpContent Gzip(byte[] body, string type)
    {
        var m = new MemoryStream(); using (var z = new GZipStream(m, CompressionLevel.Fastest, true)) z.Write(body);
        var c = new ByteArrayContent(m.ToArray()); c.Headers.ContentType = new(type); c.Headers.ContentEncoding.Add("gzip"); return c;
    }

    byte[]? ReadCache(string file)
    {
        try
        {
            var f = new FileInfo(file); if (!f.Exists) return null;
            // "Not there" is remembered for a day only: someone may add it.
            if (DateTime.UtcNow - f.LastWriteTimeUtc > (f.Length == 0 ? TimeSpan.FromDays(1) : _maxAge)) { f.Delete(); return null; }
            return File.ReadAllBytes(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    void WriteCache(string? file, byte[] data)
    {
        if (file == null || data.Length > _maxCache) return;
        lock (_lock)
            try
            {
                Directory.CreateDirectory(_dir); AppPaths.WriteAtomic(file, s => s.Write(data));
                if (_size < 0) _size = Files().Sum(f => f.Length); else _size += data.Length;
                if (_size <= _maxCache) return;
                var all = Files().OrderBy(f => f.LastWriteTimeUtc).ToList(); _size = all.Sum(f => f.Length);
                foreach (var f in all) { if (_size <= _maxCache * 8 / 10) break; if (f.FullName == Path.GetFullPath(file)) continue; var n = f.Length; f.Delete(); _size -= n; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the cache is a convenience
    }
    // Only our own 64-digit names, in case the folder holds anything else.
    IEnumerable<FileInfo> Files() => new DirectoryInfo(_dir).EnumerateFiles().Where(f => Path.GetFileNameWithoutExtension(f.Name) is { Length: 64 } n && n.All(char.IsAsciiHexDigitLower));

    public void ClearCache()
    {
        lock (_lock)
        {
            _size = -1; if (!Directory.Exists(_dir)) return;
            foreach (var f in Files().ToList()) try { f.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
    public void Dispose() => _http.Dispose();

    public const int MaxImage = 15 << 20;
    public async Task<byte[]?> Cover(IEnumerable<string> urls, CancellationToken ct)
    {
        MusicIdException? failed = null;
        foreach (var url in urls.Distinct())
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) continue; u = Secure(u);
            try { if (await Get(() => new(HttpMethod.Get, u), "image " + u, MaxImage, null, Image, ct).ConfigureAwait(false) is { } b) return b; }
            catch (MusicIdException e) { failed = e; if (e.Reason == MusicIdError.Offline) break; }
        }
        return failed == null ? null : throw failed;
    }
    static byte[] Image(byte[] b) => b.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) || b.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? b : throw new InvalidDataException("not a JPEG or PNG image");
}
