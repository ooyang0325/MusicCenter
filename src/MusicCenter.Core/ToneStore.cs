namespace MusicCenter.Core;

/// <summary>SMFMF data kept beside the library, for files that cannot hold it (WAV, APE, Ogg, DFF). Music Center does the same.</summary>
public sealed class ToneStore(string dir)
{
    string PathOf(string id) => Path.Combine(dir, AppPaths.Sanitize(id) + ".smfmf");
    public bool Has(string id) => File.Exists(PathOf(id));
    public byte[]? Read(string id)
    {
        try { return File.ReadAllBytes(PathOf(id)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    public void Write(string id, byte[] data) { Directory.CreateDirectory(dir); AppPaths.WriteAtomic(PathOf(id), s => s.Write(data)); }
    public void Delete(string id) => File.Delete(PathOf(id));

    /// <summary>The stored data, else what the music file holds.</summary>
    public byte[]? Find(Track t) => Read(t.Id) ?? SmfmfTag.Read(t.Path);

    /// <summary>Keep an analysis in the music file, or here if the file has no place for it. True if the file holds it.</summary>
    public bool Save(Track t, byte[] data)
    {
        if (SmfmfTag.CanWrite(t.Path))
            try { SmfmfTag.Write(t.Path, SmfmfTag.Read(t.Path) is { } old ? Smfmf.Replace(old, data) : data); if (Has(t.Id)) Delete(t.Id); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or OverflowException) { } // read-only or unusual file
        Write(t.Id, data); return false;
    }
}
