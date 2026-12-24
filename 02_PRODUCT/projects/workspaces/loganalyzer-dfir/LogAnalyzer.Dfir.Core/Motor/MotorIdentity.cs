using System.Reflection;
using System.Security.Cryptography;

namespace LogAnalyzer.Dfir.Motor;

/// <summary>
/// Which file is the engine of this build. Its SHA-256 is taken when the application is built (MSBuild property LaMotorPath, eng/Motor.targets) and compiled
/// into this assembly, which is inside the signed executable; the native library manifest covers only the DLLs next to it. The engine is started only from
/// the installation folder and only when the file there has this fingerprint.
/// </summary>
public static class MotorIdentity
{
    public const string FileName = "LogAnalyzer.Motor.exe";
    public const string MetadataKey = "LaMotorSha256";

    /// <summary>Said by the self-test and by the description of the parser when the build was made without the engine.</summary>
    public const string MissingFromBuild = "motorul rapid lipsește din această versiune";

    /// <summary>The compiled fingerprint (64 hex digits); null = a build without the engine.</summary>
    public static string? Sha256 { get; } = Fingerprint(typeof(MotorIdentity).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == MetadataKey)?.Value);

    public static string InstalledPath => Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>A compiled value that is not a SHA-256 never matches a file: the engine then stays refused instead of being called missing.</summary>
    internal static string? Fingerprint(string? compiled) => string.IsNullOrWhiteSpace(compiled) ? null : compiled.Trim();

    /// <summary>
    /// The engine's file, opened so that nobody can write, replace or delete it while the stream is open, after its fingerprint was found to be the expected
    /// one. The caller keeps the stream open until the process runs.
    /// </summary>
    public static FileStream OpenVerified(string path, string expectedSha256)
    {
        if (!Path.IsPathFullyQualified(path)) throw new MotorException("calea motorului nu este completă");
        FileStream file;
        try { file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { throw new MotorException($"fișierul {FileName} lipsește din folderul aplicației", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MotorException($"fișierul {FileName} nu poate fi deschis pentru verificare", ex); }
        try
        {
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new MotorException($"fișierul {FileName} nu este cel livrat cu această versiune (amprenta SHA-256 diferă)");
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
