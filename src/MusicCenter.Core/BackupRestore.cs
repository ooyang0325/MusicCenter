using System.IO.Compression;
namespace MusicCenter.Core;

/// <summary>Exports and restores the user's Music Center library, playlists, covers, and 12 TONE sidecar store as a zip archive.</summary>
public static class BackupRestore
{
    public static void Backup(AppPaths paths, string zipPath)
    {
        var tmp = zipPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            void AddFile(string full, string entry)
            {
                if (File.Exists(full)) zip.CreateEntryFromFile(full, entry, CompressionLevel.Optimal);
            }
            void AddDir(string dir, string prefix)
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
                    zip.CreateEntryFromFile(f, $"{prefix}/{rel}", CompressionLevel.Optimal);
                }
            }

            AddFile(paths.Library, "library.json");
            AddFile(paths.Settings, "settings.json");
            AddDir(paths.Covers, "covers");
            AddDir(Path.Combine(paths.Root, "smfmf"), "smfmf");
        }
        File.Move(tmp, zipPath, overwrite: true);
    }

    public static void Restore(AppPaths paths, string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        Directory.CreateDirectory(paths.Root);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (norm.Contains("..")) continue;
            string dest;
            if (norm == "library.json") dest = paths.Library;
            else if (norm == "settings.json") dest = paths.Settings;
            else if (norm.StartsWith("covers/", StringComparison.Ordinal)) dest = Path.Combine(paths.Covers, norm["covers/".Length..]);
            else if (norm.StartsWith("smfmf/", StringComparison.Ordinal)) dest = Path.Combine(paths.Root, "smfmf", norm["smfmf/".Length..]);
            else continue;

            var dir = Path.GetDirectoryName(dest)!;
            Directory.CreateDirectory(dir);
            var tmp = dest + ".tmp";
            entry.ExtractToFile(tmp, overwrite: true);
            File.Move(tmp, dest, overwrite: true);
        }
    }
}
