using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
[assembly: InternalsVisibleTo("MusicCenter.Tests")]
namespace MusicCenter.Core;

/// <summary>Unsupported: Music Center converts DSD with a method this program does not have, so its result cannot be reproduced.</summary>
public enum ToneError { TooShort, TooLong, Unreadable, TablesMissing, Unsupported }

public sealed class ToneException(ToneError reason, string message, Exception? inner = null) : Exception(message, inner)
{
    public ToneError Reason => reason;
}

/// <summary>
/// The trained coefficients of 12 TONE ANALYSIS. They are Sony's data and not part of this program:
/// they are read from MMLib11.dll of the user's own Music Center installation. The file is only read, never executed.
/// </summary>
public sealed class ToneTables
{
    public const string FileName = "MMLib11.dll";
    /// <summary>MMLib11.dll 1.1.02.0643, installed by Music Center for PC 2.7.4.</summary>
    public const string Sha256 = "0629f59999dea2e9199354f0361bb8e170b165fdbca434796f303aff6b6ca27a";

    // In this DLL file offsets equal the addresses used by the formulas.
    internal const int CoefAt = 0x39f58, CoefEnd = 0x3e6c8, LpAt = 0x46138, GainAt = 0x47338, BandAt = 0x47c38;
    readonly byte[] _coef;
    internal double[] Lp { get; }
    internal double[] Gain { get; }
    internal double[] Band { get; }

    internal ToneTables(ReadOnlySpan<byte> image)
    {
        _coef = image[CoefAt..CoefEnd].ToArray(); Lp = Doubles(image[LpAt..], 256); Gain = Doubles(image[GainAt..], 12); Band = Doubles(image[BandAt..], 12 * 47);
    }
    static double[] Doubles(ReadOnlySpan<byte> s, int n) { var r = new double[n]; for (var i = 0; i < n; i++) r[i] = BinaryPrimitives.ReadDoubleLittleEndian(s[(8 * i)..]); return r; }

    internal double D(int at) => BinaryPrimitives.ReadDoubleLittleEndian(_coef.AsSpan(at - CoefAt));
    internal float F(int at) => BinaryPrimitives.ReadSingleLittleEndian(_coef.AsSpan(at - CoefAt));

    public static ToneTables Load(string path)
    {
        byte[] b;
        try { b = new FileInfo(path).Length > 1 << 24 ? [] : File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { throw new ToneException(ToneError.TablesMissing, $"12 TONE ANALYSIS needs {FileName} from Music Center for PC 2.7.4. It could not be read: {e.Message}", e); }
        if (Convert.ToHexStringLower(SHA256.HashData(b)) != Sha256)
            throw new ToneException(ToneError.TablesMissing, $"{Path.GetFileName(path)} is not the {FileName} of Music Center for PC 2.7.4 (version 1.1.02.0643). Other versions are not supported.");
        return new(b);
    }

    /// <summary>The DLL of a Music Center installation on this computer, or null.</summary>
    public static string? FindInstalled() => !OperatingSystem.IsWindows() ? null :
        new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), "Sony", "Music Center", "AVLib", FileName)).FirstOrDefault(File.Exists);
}
