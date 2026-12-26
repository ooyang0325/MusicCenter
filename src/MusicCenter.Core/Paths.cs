namespace MusicCenter.Core;

public sealed class AppPaths
{
    public string Root { get; }
    public string Library => Path.Combine(Root, "library.json");
    public string Settings => Path.Combine(Root, "settings.json");
    public string Covers => Path.Combine(Root, "covers");
    public string DeviceCache(string root) => Path.Combine(Root, "device-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(Normalize(root))))[..12] + ".json");

    public AppPaths(string? root = null)
    {
        Root = root ?? Environment.GetEnvironmentVariable("MUSICCENTER_HOME") ?? DefaultRoot();
        Directory.CreateDirectory(Covers);
    }

    static string DefaultRoot()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS()) return Path.Combine(home, "Library", "Application Support", "Music Center Native");
        if (OperatingSystem.IsWindows()) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicCenterNative");
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(string.IsNullOrEmpty(xdg) ? Path.Combine(home, ".local", "share") : xdg, "music-center-native");
    }

    public static string DefaultMusicFolder()
    {
        var m = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (string.IsNullOrEmpty(m)) m = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        return Path.Combine(m, "Music Center");
    }

    /// <summary>File names compare case-insensitively on the default macOS and Windows volumes.</summary>
    public static readonly StringComparer Comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>macOS hands out decomposed (NFD) names; compare in one form.</summary>
    public static string Normalize(string path)
    {
        path = Path.GetFullPath(path);
        return OperatingSystem.IsMacOS() ? path.Normalize(System.Text.NormalizationForm.FormC) : path;
    }

    public static void WriteAtomic(string path, Action<Stream> write)
    {
        var tmp = path + ".tmp";
        using (var s = File.Create(tmp)) { write(s); s.Flush(true); }
        File.Move(tmp, path, true);
    }

    static readonly char[] Bad = "\\/:*?\"<>|".ToCharArray();
    /// <summary>Make a name valid on every OS and on the FAT volumes players use.</summary>
    public static string Sanitize(string name)
    {
        var s = new string(name.Select(c => c < 32 || Array.IndexOf(Bad, c) >= 0 ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (s.Length > 100) s = s[..(char.IsHighSurrogate(s[99]) ? 99 : 100)].TrimEnd('.', ' ');
        return s.Length == 0 ? "_" : s;
    }

    public static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!; var n = Path.GetFileNameWithoutExtension(path); var e = Path.GetExtension(path);
        for (var i = 1; ; i++) { var p = Path.Combine(dir, $"{n} ({i}){e}"); if (!File.Exists(p)) return p; }
    }
}
