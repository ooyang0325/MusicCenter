namespace MusicCenter.Core;

/// <summary>Applies what music recognition and 12 TONE ANALYSIS found to a library track and its file. Run on a worker thread.</summary>
public static class TrackInfo
{
    /// <summary>
    /// Null <paramref name="found"/> records "looked up, no match". With <paramref name="overwrite"/> (a manual lookup) the service's
    /// values replace the tags and a file that cannot be written is an error; otherwise only empty fields are filled.
    /// </summary>
    public static void Apply(Library lib, Track t, RecognizedTrack? found, bool overwrite, bool songInfo, bool coverArt, byte[]? cover = null)
    {
        var u = MusicIdUpdate.Create(t, found, overwrite, songInfo, coverArt, cover);
        if (u.HasEdit && (overwrite || Tags.CanWrite(t.Path))) lib.Edit(t, u.Edit);
        t.MusicId = u.MusicId; t.MusicIdState = u.MusicIdState; lib.MarkDirty();
    }

    /// <summary>Analyse and store the SMFMF data in the file, or beside the library. False when the song cannot be analysed.</summary>
    public static bool Analyze(Library lib, Track t, ToneTables tables, CancellationToken ct = default)
    {
        // A drive that is not connected says nothing about the song.
        if (!File.Exists(t.Path)) throw new FileNotFoundException("File not found: " + t.Path, t.Path);
        try { lib.Tone.Save(t, ToneAnalyzer.Analyze(t.Path, tables, ct)); }
        catch (ToneException e) when (e.Reason != ToneError.TablesMissing) { t.ToneState = -1; lib.MarkDirty(); return false; }
        var f = new FileInfo(t.Path); t.Size = f.Length; t.Modified = f.LastWriteTimeUtc; t.ToneState = 1; lib.MarkDirty(); return true;
    }
}
