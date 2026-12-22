using System;
using System.Globalization;
using System.IO;
using System.Text;
using LogAnalyzer.Core.Services;

namespace LogAnalyzer.KeyGen;

public static class Program
{
    public static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        // B10: a runtime older than .NET 10.0.13 is reported on stderr (the output of the commands stays clean); it never stops the command and needs no network
        if (LogAnalyzer.Dfir.Reporting.RuntimeGuard.Warning(Environment.Version) is { } runtimeWarning) Console.Error.WriteLine("[!] Atenție .NET: " + runtimeWarning + ".");
        // Offline detection data packs (docs/dfir/ANALYSIS_2026-10-11_APPLICATION_UPDATES.md): run on the owner's offline machine only.
        if (args.Length >= 1 && args[0] == "datapack-keygen") { Environment.ExitCode = DataPackCli.Keygen(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "datapack-sign") { Environment.ExitCode = DataPackCli.Sign(args, Console.Out); return; }
        // F3: report signing key of the operator / organisation, and the independent verifier of a signed report.
        if (args.Length >= 1 && args[0] == "report-keygen") { Environment.ExitCode = ReportCli.Keygen(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "report-key-protect") { Environment.ExitCode = ReportCli.Protect(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "report-sign") { Environment.ExitCode = ReportCli.Sign(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "verify-report") { Environment.ExitCode = ReportCli.Verify(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "verify-archive") { Environment.ExitCode = ReportCli.VerifyArchive(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "compare-case") { Environment.ExitCode = ReportCli.CompareCase(args, Console.Out); return; }
        // Security audit #3: licences are ECDSA signatures made with an offline key (the former salted-hash scheme is gone).
        if (args.Length >= 1 && args[0] == "license-keygen") { Environment.ExitCode = LicenseCli.Keygen(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "license-sign") { Environment.ExitCode = LicenseCli.Sign(args, Console.Out); return; }
        // Master plan 6.6: the administrator approves the Volatility 3 executable and its symbol folder (pinned hashes in tools.json).
        if (args.Length >= 1 && args[0] == "volatility-profile") { Environment.ExitCode = ToolsCli.VolatilityProfile(args, Console.Out); return; }
        if (args.Length >= 1 && args[0] == "hardware-id")
        {
            try { Console.WriteLine(new LicenseService().GetHardwareId()); }
            catch (HardwareIdUnavailableException ex) { Console.WriteLine("[-] " + ex.Message); Environment.ExitCode = 2; }
            return;
        }

        ShowUsage();
        if (!(args.Length == 1 && (args[0] == "--help" || args[0] == "-h"))) Environment.ExitCode = 1;
    }

    private static void ShowUsage()
    {
        Console.WriteLine("Utilizare:");
        Console.WriteLine("Licențe (pe mașina offline a celui care emite licențele):");
        Console.WriteLine("  LogAnalyzer.KeyGen license-keygen <fișier-cheie-privată> [<fișier-cheie-publică>] [--passphrase | --plain]");
        Console.WriteLine("  LogAnalyzer.KeyGen license-sign <fișier-cheie-privată> --hardware-id <16 hex> --expires <AAAA-LL-ZZ> --module <insula|arhipelag|continent> --holder <titular>");
        Console.WriteLine("                                  [--feature <capabilitate>]… [--id <id>] [--out <license.lic>]");
        Console.WriteLine("    Capabilități (--feature; fără --feature se emit cele implicite ale modulului):");
        foreach (var f in LicenseFeatures.All) Console.WriteLine($"      {f,-16} {LicenseFeatures.DisplayName(f)}");
        Console.WriteLine("  LogAnalyzer.KeyGen hardware-id");
        Console.WriteLine("  Cheile din schema veche (\"CHEIE|AAAA-LL-ZZ\") nu mai sunt acceptate de aplicație.");
        Console.WriteLine();
        Console.WriteLine("Rapoarte semnate digital:");
        Console.WriteLine("  LogAnalyzer.KeyGen report-keygen <fișier-cheie-privată> [<fișier-cheie-publică>] [--passphrase | --plain]");
        Console.WriteLine("  LogAnalyzer.KeyGen report-key-protect <fișier-cheie-privată> [--passphrase]   (criptează o cheie veche necriptată)");
        Console.WriteLine("  LogAnalyzer.KeyGen report-sign <fișier-cheie-privată> <raport.pdf> <semnatar>");
        Console.WriteLine("  LogAnalyzer.KeyGen verify-report <raport.pdf> <cheie-publică-base64 | fișier-cheie-publică>...");
        Console.WriteLine("  LogAnalyzer.KeyGen verify-report <raport-semnat.pdf> --officer-fingerprint <amprenta certificatului> --report-sha256 <amprenta raportului> [--ca <CA>]... [--crl <CRL>]...");
        Console.WriteLine("  LogAnalyzer.KeyGen verify-archive <arhivă-caz.zip> [<sha256-manifest> | <cheie-publică>]...");
        Console.WriteLine("  LogAnalyzer.KeyGen compare-case <caz-1 (folder sau arhivă .zip)> <caz-2>   (compară jurnalele înlănțuite: identice / copie mai veche / ramificate la Seq N)");
        Console.WriteLine();
        Console.WriteLine("Unelte externe (administratorul stației):");
        Console.WriteLine("  LogAnalyzer.KeyGen volatility-profile <vol.exe> <folder-simboluri> [--timeout <minute>] [--profile-dir <folder>]");
        Console.WriteLine("    ca administrator: fixează amprentele folderului uneltei și ale simbolurilor în %PROGRAMDATA%\\LogAnalyzer\\tools (protejat).");
        Console.WriteLine();
        Console.WriteLine("Pachete de date de detecție:");
        Console.WriteLine("  LogAnalyzer.KeyGen datapack-keygen <fișier-cheie-privată> [--passphrase]   (cheia se scrie criptată; nu se copiază la clienți)");
        Console.WriteLine("  LogAnalyzer.KeyGen datapack-sign <fișier-cheie-privată> <id-pachet> <versiune> <ieșire.zip> <fișier.json>...");
    }
}

