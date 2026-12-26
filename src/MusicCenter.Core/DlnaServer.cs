using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
namespace MusicCenter.Core;

/// <summary>
/// Lightweight cross-platform UPnP / DLNA MediaServer:1 (SSDP + ContentDirectory:1 + HTTP Range streaming).
/// Uses raw TcpListener so no Windows URLACL / administrator privileges are required.
/// </summary>
public sealed class DlnaServer : IDisposable
{
    readonly Library _lib;
    readonly string _udn;
    TcpListener? _http;
    UdpClient? _ssdp;
    CancellationTokenSource? _cts;
    Task? _httpTask, _ssdpTask, _notifyTask;

    public string FriendlyName { get; private set; } = "";
    public string HostIp { get; private set; } = "127.0.0.1";
    public int Port { get; private set; }
    public bool Running => _http != null;
    public string DescriptionUrl => $"http://{HostIp}:{Port}/description.xml";
    public string? LastError { get; private set; }

    public DlnaServer(Library lib)
    {
        _lib = lib;
        var seed = Encoding.UTF8.GetBytes("MusicCenter-DLNA-" + Environment.MachineName);
        var hash = System.Security.Cryptography.MD5.HashData(seed);
        _udn = "uuid:" + new Guid(hash).ToString("D");
    }

    public void Start(string? friendlyName = null, int port = 8290)
    {
        Stop();
        LastError = null;
        FriendlyName = string.IsNullOrWhiteSpace(friendlyName) ? $"Music Center ({Environment.MachineName})" : friendlyName.Trim();
        HostIp = PickLanIp();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            _http = new TcpListener(IPAddress.Any, Math.Clamp(port, 0, 65535));
            _http.Start();
            Port = ((IPEndPoint)_http.LocalEndpoint).Port;
        }
        catch (SocketException)
        {
            // Requested port busy: fall back to an ephemeral port.
            _http = new TcpListener(IPAddress.Any, 0);
            _http.Start();
            Port = ((IPEndPoint)_http.LocalEndpoint).Port;
        }
        _httpTask = Task.Run(() => AcceptLoopAsync(ct), ct);
        TryStartSsdp(ct);
    }

    public void Stop()
    {
        if (_cts != null)
        {
            try { SendNotify("ssdp:byebye"); } catch { }
            try { _cts.Cancel(); } catch { }
        }
        try { _http?.Stop(); } catch { } _http = null;
        try { _ssdp?.Close(); _ssdp?.Dispose(); } catch { } _ssdp = null;
        _cts?.Dispose(); _cts = null;
        _httpTask = _ssdpTask = _notifyTask = null;
    }

    public void Dispose() => Stop();

    static string PickLanIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
            }
        }
        catch { }
        return "127.0.0.1";
    }

    // ---- SSDP ----
    void TryStartSsdp(CancellationToken ct)
    {
        try
        {
            _ssdp = new UdpClient();
            _ssdp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _ssdp.ExclusiveAddressUse = false;
            _ssdp.Client.Bind(new IPEndPoint(IPAddress.Any, 1900));
            _ssdp.JoinMulticastGroup(IPAddress.Parse("239.255.255.250"));
            _ssdpTask = Task.Run(() => SsdpListenAsync(ct), ct);
            _notifyTask = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try { SendNotify("ssdp:alive"); } catch { }
                    try { await Task.Delay(TimeSpan.FromSeconds(60), ct); } catch (OperationCanceledException) { break; }
                }
            }, ct);
        }
        catch (Exception e) { LastError = e.Message; }
    }

    static readonly string[] SsdpTargets =
    [
        "upnp:rootdevice",
        "urn:schemas-upnp-org:device:MediaServer:1",
        "urn:schemas-upnp-org:service:ContentDirectory:1",
        "urn:schemas-upnp-org:service:ConnectionManager:1"
    ];

    void SendNotify(string nts)
    {
        if (_ssdp == null) return;
        var mcast = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        foreach (var nt in SsdpTargets)
        {
            var msg = nts == "ssdp:alive"
                ? $"NOTIFY * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nCACHE-CONTROL: max-age=1800\r\nLOCATION: {DescriptionUrl}\r\nNT: {nt}\r\nNTS: ssdp:alive\r\nSERVER: MusicCenter/1.1 UPnP/1.0 DLNADOC/1.50\r\nUSN: {_udn}::{nt}\r\n\r\n"
                : $"NOTIFY * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nNT: {nt}\r\nNTS: ssdp:byebye\r\nUSN: {_udn}::{nt}\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(msg);
            _ssdp.Send(bytes, bytes.Length, mcast);
        }
    }

    async Task SsdpListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _ssdp != null)
        {
            try
            {
                var res = await _ssdp.ReceiveAsync(ct);
                var text = Encoding.ASCII.GetString(res.Buffer);
                if (!text.StartsWith("M-SEARCH", StringComparison.OrdinalIgnoreCase)) continue;
                var st = ReadHeader(text, "ST") ?? "";
                if (st is "ssdp:all" or "upnp:rootdevice" or "urn:schemas-upnp-org:device:MediaServer:1" or "urn:schemas-upnp-org:service:ContentDirectory:1")
                {
                    var replyTarget = st == "ssdp:all" ? "urn:schemas-upnp-org:device:MediaServer:1" : st;
                    var reply = $"HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=1800\r\nEXT:\r\nLOCATION: {DescriptionUrl}\r\nSERVER: MusicCenter/1.1 UPnP/1.0 DLNADOC/1.50\r\nST: {replyTarget}\r\nUSN: {_udn}::{replyTarget}\r\n\r\n";
                    var b = Encoding.ASCII.GetBytes(reply);
                    await _ssdp.SendAsync(b, b.Length, res.RemoteEndPoint);
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    static string? ReadHeader(string raw, string name)
    {
        foreach (var line in raw.Split("\r\n"))
        {
            var idx = line.IndexOf(':');
            if (idx > 0 && line[..idx].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(idx + 1)..].Trim();
        }
        return null;
    }

    // ---- HTTP ----
    async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _http != null)
        {
            try
            {
                var client = await _http.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 10000;
            using var stream = client.GetStream();
            var req = await ReadHttpRequestAsync(stream, ct);
            if (req == null) return;
            var (method, path, headers, body) = req.Value;
            var host = headers.GetValueOrDefault("host") is { Length: > 0 } h ? $"http://{h}" : $"http://{HostIp}:{Port}";

            if (path == "/description.xml")
                await WriteTextAsync(stream, 200, "OK", "text/xml; charset=\"utf-8\"", BuildDescriptionXml(), ct);
            else if (path == "/scpd/ContentDirectory.xml")
                await WriteTextAsync(stream, 200, "OK", "text/xml; charset=\"utf-8\"", ContentDirectoryScpd, ct);
            else if (path == "/scpd/ConnectionManager.xml")
                await WriteTextAsync(stream, 200, "OK", "text/xml; charset=\"utf-8\"", ConnectionManagerScpd, ct);
            else if (path == "/control/ContentDirectory" && method == "POST")
                await WriteTextAsync(stream, 200, "OK", "text/xml; charset=\"utf-8\"", HandleContentDirectorySoap(headers.GetValueOrDefault("soapaction") ?? "", body, host), ct);
            else if (path == "/control/ConnectionManager" && method == "POST")
                await WriteTextAsync(stream, 200, "OK", "text/xml; charset=\"utf-8\"", HandleConnectionManagerSoap(headers.GetValueOrDefault("soapaction") ?? ""), ct);
            else if (path.StartsWith("/media/", StringComparison.Ordinal))
            {
                var id = Uri.UnescapeDataString(path[7..]);
                var track = _lib.Find(id);
                if (track == null || !File.Exists(track.Path))
                    await WriteTextAsync(stream, 404, "Not Found", "text/plain", "Not Found", ct);
                else
                    await StreamFileAsync(stream, track.Path, MimeTypeOf(track.Path), headers.GetValueOrDefault("range"), method == "HEAD", ct);
            }
            else if (path.StartsWith("/cover/", StringComparison.Ordinal))
            {
                var name = Path.GetFileName(Uri.UnescapeDataString(path[7..]));
                var cp = _lib.Covers.PathOf(name);
                if (cp == null || !File.Exists(cp))
                    await WriteTextAsync(stream, 404, "Not Found", "text/plain", "Not Found", ct);
                else
                    await StreamFileAsync(stream, cp, "image/jpeg", headers.GetValueOrDefault("range"), method == "HEAD", ct);
            }
            else
                await WriteTextAsync(stream, 404, "Not Found", "text/plain", "Not Found", ct);
        }
    }

    static async Task<(string Method, string Path, Dictionary<string, string> Headers, string Body)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        int headerEnd = -1;
        while (headerEnd < 0 && ms.Length < 65536)
        {
            var n = await stream.ReadAsync(buf, ct);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);
            var arr = ms.GetBuffer();
            var len = (int)ms.Length;
            for (var i = 0; i <= len - 4; i++)
                if (arr[i] == '\r' && arr[i + 1] == '\n' && arr[i + 2] == '\r' && arr[i + 3] == '\n') { headerEnd = i + 4; break; }
        }
        if (headerEnd < 0) return null;
        var headText = Encoding.UTF8.GetString(ms.GetBuffer(), 0, headerEnd - 4);
        var lines = headText.Split("\r\n");
        if (lines.Length == 0) return null;
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var method = first[0].ToUpperInvariant();
        var rawPath = first[1];
        var qIdx = rawPath.IndexOf('?');
        var path = qIdx >= 0 ? rawPath[..qIdx] : rawPath;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var c = lines[i].IndexOf(':');
            if (c > 0) headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
        }
        var contentLength = headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out var clv) ? Math.Clamp(clv, 0, 262144) : 0;
        var bodyBytes = new byte[contentLength];
        var already = Math.Min(contentLength, (int)ms.Length - headerEnd);
        if (already > 0) Buffer.BlockCopy(ms.GetBuffer(), headerEnd, bodyBytes, 0, already);
        var pos = already;
        while (pos < contentLength)
        {
            var n = await stream.ReadAsync(bodyBytes.AsMemory(pos, contentLength - pos), ct);
            if (n <= 0) break;
            pos += n;
        }
        return (method, path, headers, Encoding.UTF8.GetString(bodyBytes, 0, pos));
    }

    static async Task WriteTextAsync(NetworkStream stream, int code, string reason, string contentType, string body, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\nConnection: close\r\nEXT:\r\n\r\n");
        await stream.WriteAsync(head, ct);
        await stream.WriteAsync(payload, ct);
    }

    static async Task StreamFileAsync(NetworkStream stream, string filePath, string mime, string? rangeHeader, bool headOnly, CancellationToken ct)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var total = fs.Length;
        long start = 0, end = total - 1;
        var partial = false;
        if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = rangeHeader[6..].Split(',')[0].Trim();
            var dash = spec.IndexOf('-');
            if (dash >= 0)
            {
                var a = spec[..dash].Trim(); var b = spec[(dash + 1)..].Trim();
                if (long.TryParse(a, out var s)) start = Math.Clamp(s, 0, Math.Max(0, total - 1));
                if (long.TryParse(b, out var e)) end = Math.Clamp(e, start, Math.Max(0, total - 1));
                partial = true;
            }
        }
        var len = Math.Max(0, end - start + 1);
        var sb = new StringBuilder();
        sb.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        sb.Append($"Content-Type: {mime}\r\n");
        sb.Append($"Content-Length: {len}\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        sb.Append("transferMode.dlna.org: Streaming\r\n");
        if (partial) sb.Append($"Content-Range: bytes {start}-{end}/{total}\r\n");
        sb.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
        if (headOnly || len == 0) return;
        fs.Position = start;
        var buf = new byte[65536];
        var rem = len;
        while (rem > 0 && !ct.IsCancellationRequested)
        {
            var read = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, rem)), ct);
            if (read <= 0) break;
            await stream.WriteAsync(buf.AsMemory(0, read), ct);
            rem -= read;
        }
    }

    // ---- UPnP XML & SOAP ----
    public string BuildDescriptionXml() =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?><root xmlns=\"urn:schemas-upnp-org:device-1-0\"><specVersion><major>1</major><minor>0</minor></specVersion><device><deviceType>urn:schemas-upnp-org:device:MediaServer:1</deviceType><friendlyName>{Esc(FriendlyName)}</friendlyName><manufacturer>Music Center</manufacturer><modelName>Music Center</modelName><modelNumber>1.1</modelNumber><UDN>{_udn}</UDN><serviceList><service><serviceType>urn:schemas-upnp-org:service:ContentDirectory:1</serviceType><serviceId>urn:upnp-org:serviceId:ContentDirectory</serviceId><SCPDURL>/scpd/ContentDirectory.xml</SCPDURL><controlURL>/control/ContentDirectory</controlURL><eventSubURL>/event/ContentDirectory</eventSubURL></service><service><serviceType>urn:schemas-upnp-org:service:ConnectionManager:1</serviceType><serviceId>urn:upnp-org:serviceId:ConnectionManager</serviceId><SCPDURL>/scpd/ConnectionManager.xml</SCPDURL><controlURL>/control/ConnectionManager</controlURL><eventSubURL>/event/ConnectionManager</eventSubURL></service></serviceList></device></root>";

    public string HandleContentDirectorySoap(string soapAction, string body, string baseUrl)
    {
        if (soapAction.Contains("GetSystemUpdateID", StringComparison.OrdinalIgnoreCase))
            return WrapSoap("GetSystemUpdateIDResponse", "urn:schemas-upnp-org:service:ContentDirectory:1", "<Id>1</Id>");
        if (soapAction.Contains("GetSearchCapabilities", StringComparison.OrdinalIgnoreCase))
            return WrapSoap("GetSearchCapabilitiesResponse", "urn:schemas-upnp-org:service:ContentDirectory:1", "<SearchCaps></SearchCaps>");
        if (soapAction.Contains("GetSortCapabilities", StringComparison.OrdinalIgnoreCase))
            return WrapSoap("GetSortCapabilitiesResponse", "urn:schemas-upnp-org:service:ContentDirectory:1", "<SortCaps></SortCaps>");

        string objId = "0", flag = "BrowseDirectChildren";
        int start = 0, reqCount = 0;
        try
        {
            var doc = XDocument.Parse(body);
            objId = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ObjectID")?.Value ?? "0";
            flag = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "BrowseFlag")?.Value ?? "BrowseDirectChildren";
            int.TryParse(doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "StartingIndex")?.Value, out start);
            int.TryParse(doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "RequestedCount")?.Value, out reqCount);
        }
        catch { }

        var (didl, returned, total) = BuildBrowseDidl(objId, flag, start, reqCount, baseUrl);
        return WrapSoap("BrowseResponse", "urn:schemas-upnp-org:service:ContentDirectory:1",
            $"<Result>{Esc(didl)}</Result><NumberReturned>{returned}</NumberReturned><TotalMatches>{total}</TotalMatches><UpdateID>1</UpdateID>");
    }

    static string HandleConnectionManagerSoap(string soapAction)
    {
        if (soapAction.Contains("GetProtocolInfo", StringComparison.OrdinalIgnoreCase))
            return WrapSoap("GetProtocolInfoResponse", "urn:schemas-upnp-org:service:ConnectionManager:1",
                "<Source>http-get:*:audio/flac:*,http-get:*:audio/mpeg:*,http-get:*:audio/wav:*,http-get:*:audio/mp4:*,http-get:*:audio/aiff:*,http-get:*:audio/x-dsf:*</Source><Sink></Sink>");
        return WrapSoap("GetCurrentConnectionIDsResponse", "urn:schemas-upnp-org:service:ConnectionManager:1", "<ConnectionIDs>0</ConnectionIDs>");
    }

    public (string Didl, int Returned, int Total) BuildBrowseDidl(string objId, string flag, int start, int reqCount, string baseUrl)
    {
        var items = new List<string>();
        if (flag == "BrowseMetadata")
        {
            items.Add(ContainerXml(objId, "-1", objId == "0" ? FriendlyName : objId, 4));
        }
        else if (objId == "0")
        {
            items.Add(ContainerXml("songs", "0", "Songs", _lib.Tracks.Count));
            items.Add(ContainerXml("albums", "0", "Albums", _lib.Albums.Count));
            items.Add(ContainerXml("artists", "0", "Artists", _lib.Artists.Count));
            items.Add(ContainerXml("playlists", "0", "Playlists", _lib.Playlists.Count));
        }
        else if (objId == "songs")
        {
            foreach (var t in _lib.Tracks) items.Add(TrackXml(t, "songs", baseUrl));
        }
        else if (objId == "albums")
        {
            var albums = _lib.Albums;
            for (var i = 0; i < albums.Count; i++) items.Add(ContainerXml($"album:{i}", "albums", albums[i].Title == "" ? "Unknown Album" : albums[i].Title, albums[i].Tracks.Count));
        }
        else if (objId.StartsWith("album:", StringComparison.Ordinal) && int.TryParse(objId[6..], out var ai) && ai >= 0 && ai < _lib.Albums.Count)
        {
            foreach (var t in _lib.Albums[ai].Tracks) items.Add(TrackXml(t, objId, baseUrl));
        }
        else if (objId == "artists")
        {
            var artists = _lib.Artists;
            for (var i = 0; i < artists.Count; i++) items.Add(ContainerXml($"artist:{i}", "artists", artists[i].Name == "" ? "Unknown Artist" : artists[i].Name, artists[i].Tracks.Count));
        }
        else if (objId.StartsWith("artist:", StringComparison.Ordinal) && int.TryParse(objId[7..], out var ri) && ri >= 0 && ri < _lib.Artists.Count)
        {
            foreach (var t in _lib.Artists[ri].Tracks) items.Add(TrackXml(t, objId, baseUrl));
        }
        else if (objId == "playlists")
        {
            foreach (var p in _lib.Playlists) items.Add(ContainerXml($"playlist:{p.Id}", "playlists", p.Title, p.TrackIds.Count));
        }
        else if (objId.StartsWith("playlist:", StringComparison.Ordinal))
        {
            var pid = objId[9..];
            if (_lib.Playlists.FirstOrDefault(p => p.Id == pid) is { } pl)
                foreach (var t in _lib.TracksOf(pl)) items.Add(TrackXml(t, objId, baseUrl));
        }

        var total = items.Count;
        var slice = items.Skip(Math.Max(0, start));
        if (reqCount > 0) slice = slice.Take(reqCount);
        var list = slice.ToList();
        var didl = "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">" + string.Concat(list) + "</DIDL-Lite>";
        return (didl, list.Count, total);
    }

    static string ContainerXml(string id, string parentId, string title, int childCount) =>
        $"<container id=\"{Esc(id)}\" parentID=\"{Esc(parentId)}\" restricted=\"1\" childCount=\"{childCount}\"><dc:title>{Esc(title)}</dc:title><upnp:class>object.container.storageFolder</upnp:class></container>";

    static string TrackXml(Track t, string parentId, string baseUrl)
    {
        var mime = MimeTypeOf(t.Path);
        var dur = TimeSpan.FromSeconds(Math.Max(0, t.Duration));
        var durStr = $"{(int)dur.TotalHours}:{dur.Minutes:00}:{dur.Seconds:00}";
        var art = t.Cover != null ? $"<upnp:albumArtURI>{Esc(baseUrl)}/cover/{Uri.EscapeDataString(t.Cover)}</upnp:albumArtURI>" : "";
        return $"<item id=\"track:{Esc(t.Id)}\" parentID=\"{Esc(parentId)}\" restricted=\"1\"><dc:title>{Esc(t.DisplayTitle)}</dc:title><upnp:artist>{Esc(t.Artist)}</upnp:artist><upnp:album>{Esc(t.Album)}</upnp:album><upnp:genre>{Esc(t.Genre)}</upnp:genre>{art}<upnp:class>object.item.audioItem.musicTrack</upnp:class><res protocolInfo=\"http-get:*:{mime}:DLNA.ORG_OP=01;DLNA.ORG_FLAGS=01700000000000000000000000000000\" size=\"{t.Size}\" duration=\"{durStr}\" sampleFrequency=\"{t.SampleRate}\" nrAudioChannels=\"{Math.Max(1, t.Channels)}\">{Esc(baseUrl)}/media/{Uri.EscapeDataString(t.Id)}</res></item>";
    }

    static string WrapSoap(string respName, string ns, string inner) =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{respName} xmlns:u=\"{ns}\">{inner}</u:{respName}></s:Body></s:Envelope>";

    static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    public static string MimeTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".flac" => "audio/flac",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".m4a" or ".mp4" or ".alac" or ".aac" => "audio/mp4",
        ".aiff" or ".aif" or ".aifc" => "audio/aiff",
        ".dsf" => "audio/x-dsf",
        ".dff" => "audio/x-dff",
        ".ogg" => "audio/ogg",
        ".opus" => "audio/opus",
        ".wma" => "audio/x-ms-wma",
        _ => "application/octet-stream"
    };

    const string ContentDirectoryScpd = "<?xml version=\"1.0\" encoding=\"utf-8\"?><scpd xmlns=\"urn:schemas-upnp-org:service-1-0\"><specVersion><major>1</major><minor>0</minor></specVersion><actionList><action><name>Browse</name></action><action><name>GetSystemUpdateID</name></action><action><name>GetSearchCapabilities</name></action><action><name>GetSortCapabilities</name></action></actionList></scpd>";
    const string ConnectionManagerScpd = "<?xml version=\"1.0\" encoding=\"utf-8\"?><scpd xmlns=\"urn:schemas-upnp-org:service-1-0\"><specVersion><major>1</major><minor>0</minor></specVersion><actionList><action><name>GetProtocolInfo</name></action><action><name>GetCurrentConnectionIDs</name></action></actionList></scpd>";
}
