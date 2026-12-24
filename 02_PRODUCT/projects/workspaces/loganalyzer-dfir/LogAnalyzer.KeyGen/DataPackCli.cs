using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using LogAnalyzer.Dfir.Reporting;

namespace LogAnalyzer.KeyGen;

/// <summary>
/// Signing tooling of the offline detection data packs, run on the owner's offline machine only. The private key is protected exactly like the licence
/// key (DPAPI for the current user by default, or a passphrase asked without echo); it is never overwritten and never written inside a git repository.
/// A key written unencrypted by an earlier version is still read, with a warning. Exit codes: 0 done, 1 refused or failed.
/// </summary>
public static class DataPackCli
{
    public const string UnprotectedKeyWarning =
        "[!] Atenție: cheia pachetelor de date este stocată NECRIPTAT (format vechi): oricine poate citi fișierul poate semna pachete în numele dumneavoastră. " +
        "Protejați-o cu: LogAnalyzer.KeyGen report-key-protect <fișier-cheie> [--passphrase].";

    public static int Keygen(string[] args, TextWriter o, TextReader? input = null)
    {
        const string usage = "Utilizare: datapack-keygen <fișier-cheie-privată> [--passphrase]";
        var flags = args.Skip(1).Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var pos = args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (pos.Count != 1 || flags.Except(["--passphrase"]).Any()) { o.WriteLine(usage); return 1; }
        var path = Path.GetFullPath(pos[0]);
        if (File.Exists(path)) { o.WriteLine("[-] Fișierul cheii există deja; nu se suprascrie."); return 1; }
        if (ReportCli.InsideGitRepository(path)) { o.WriteLine("[-] Cheia privată nu se scrie într-un depozit git. Alegeți un mediu înregistrat, offline, în afara depozitului."); return 1; }
        var usePass = flags.Contains("--passphrase");
        string? pass = null;
        if (usePass)
        {
            pass = Environment.GetEnvironmentVariable(ReportCli.PassphraseEnvironmentVariable);
            if (string.IsNullOrEmpty(pass))
            {
                o.WriteLine("Parola cheii (nu se afișează pe ecran și nu se scrie în jurnal):");
                pass = ReportCli.ReadSecret(input);
                if (string.IsNullOrEmpty(pass)) { o.WriteLine("[-] Parola nu poate fi goală."); return 1; }
                o.WriteLine("Repetați parola:");
                if (!string.Equals(pass, ReportCli.ReadSecret(input), StringComparison.Ordinal)) { o.WriteLine("[-] Cele două parole nu coincid; nu s-a scris nicio cheie."); return 1; }
            }
        }
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var plain = Convert.ToBase64String(key.ExportPkcs8PrivateKey());
            var stored = usePass ? ReportKeyProtection.ProtectWithPassphrase(plain, pass!) : ReportKeyProtection.ProtectForCurrentUser(plain);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ReportCli.WriteOwnerOnly(path, stored);
            o.WriteLine("[+] Cheia privată a fost scrisă în " + path + " (" + (usePass ? "criptată cu parolă" : "criptată pentru utilizatorul Windows curent, DPAPI") + "; acces doar pentru utilizatorul curent).");
            o.WriteLine("    Păstrați-o offline, pe un mediu înregistrat, sigilat. Fișierul cheii NU se copiază la clienți și nu se pune în depozit sau în aplicație.");
            o.WriteLine("[+] Cheia publică (se trece în LogAnalyzer.App/Services/DataPackTrust.cs):");
            o.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or PlatformNotSupportedException or ArgumentException)
        {
            o.WriteLine("[-] " + ex.Message);
            return 1;
        }
    }

    /// <summary>datapack-sign &lt;private-key-file&gt; &lt;pack-id&gt; &lt;version&gt; &lt;out.zip&gt; &lt;file.json&gt;...: builds a signed pack from the given data files.</summary>
    public static int Sign(string[] args, TextWriter o, TextReader? input = null)
    {
        if (args.Length < 6 || !long.TryParse(args[3], out var version)) { o.WriteLine("Utilizare: datapack-sign <fișier-cheie-privată> <id-pachet> <versiune> <ieșire.zip> <fișier.json>..."); return 1; }
        try
        {
            var text = File.ReadAllText(args[1]);
            if (!ReportKeyProtection.IsProtected(text)) o.WriteLine(UnprotectedKeyWarning);
            string? pass = null;
            if (ReportKeyProtection.NeedsPassphrase(text))
            {
                pass = Environment.GetEnvironmentVariable(ReportCli.PassphraseEnvironmentVariable);
                if (string.IsNullOrEmpty(pass)) { o.WriteLine("Parola cheii (nu se afișează pe ecran):"); pass = ReportCli.ReadSecret(input); }
            }
            using var key = ReportSignature.LoadPrivateKey(text, pass);
            var files = args.Skip(5).ToDictionary(f => Path.GetFileName(f), f => File.ReadAllText(f));
            var unknown = files.Keys.Where(k => !LogAnalyzer.Dfir.Analysis.DataPack.AllowedFiles.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
            if (unknown.Count > 0) { o.WriteLine("[-] Fișiere neacceptate într-un pachet: " + string.Join(", ", unknown)); return 1; }
            LogAnalyzer.Dfir.Analysis.DataPack.Create(args[4], args[2], version, files, key);
            o.WriteLine($"[+] Pachetul {args[2]} versiunea {version} a fost semnat: {args[4]} (SHA-256 {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(args[4])))})");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or CryptographicException or ArgumentException)
        {
            o.WriteLine("[-] " + ex.Message);
            return 1;
        }
    }
}
