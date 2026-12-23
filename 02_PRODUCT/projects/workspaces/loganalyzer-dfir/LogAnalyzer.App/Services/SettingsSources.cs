using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Services
{
    /// <summary>One line of „Setări”: a name and its value now.</summary>
    public sealed record SettingLine(string Label, string Value)
    {
        /// <summary>What a screen reader says for the line.</summary>
        public override string ToString() => $"{Label}: {Value}";
    }

    /// <summary>What „Setări” shows of the sealed audit: whether it verifies, and the last codes and signatures written in it.</summary>
    public sealed record AuditRead(string State, bool Readable, IReadOnlyList<SettingLine> Signatures);

    /// <summary>Where „Setări” reads what it shows; a test gives its own folders and files.</summary>
    public sealed class SettingsSources
    {
        public delegate ReportHeaderProfile HeaderReader(out string? problem);

        public HeaderReader ReportHeader { get; init; } = (out string? problem) => ReportHeaderProfile.Load(null, out problem);
        public Func<AuditRead> Audit { get; init; } = SettingsAudit.Read;
        public string BaseDirectory { get; init; } = AppContext.BaseDirectory;
        /// <summary>The cases, the working database and the choices of this Windows user.</summary>
        public string DataDirectory { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer");
        /// <summary>The accounts, the registers, the profiles and the sealed audit of the station.</summary>
        public string CommonDirectory { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LogAnalyzer");
        public Func<string, string?> OpenFolder { get; init; } = path => ShellOpen.OpenFolder(path);
        public Func<AboutViewModel?> About { get; init; } = AboutThisProgram;
        /// <summary>The application's own log.</summary>
        public string LogDirectory { get; init; } = StartupLog.DefaultDirectory;
        /// <summary>What the package for the support says about the program and its state; the station itself is read by <see cref="Services.SupportFacts"/>.</summary>
        public Func<SupportFacts> SupportFacts { get; init; } = FactsOfThisProgram;
        /// <summary>The checks of „--self-test”, on the folder of the program; they take a few seconds.</summary>
        public Func<string, IReadOnlyList<SupportCheck>> SelfChecks { get; init; } = directory => [.. SelfTest.Run(directory).Select(SelfCheckNames.Of)];

        /// <summary>The same facts as „Despre și licență”, without reading the identifier of the station again (it is not shown on the page).</summary>
        private static AboutViewModel? AboutThisProgram() =>
            AppComposition.ServiceProvider?.GetService(typeof(LicenseService)) is LicenseService license
                ? new AboutViewModel(license, ReleaseSignature.Current?.DisplayText, LicenseGate.ReadOnlyBanner, LicenseGate.EffectiveUtcNow, AppContext.BaseDirectory, () => "")
                : null;

        private static SupportFacts FactsOfThisProgram()
        {
            var licence = AppComposition.ServiceProvider?.GetService(typeof(LicenseService)) as LicenseService;
            ChainStatus? audit = null;
            try { if (AuthApp.IsReady) audit = AuthApp.Service.VerifyAuditSnapshot(out _).Status; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // said in the package: „nu a putut fi citit”
            return new SupportFacts
            {
                Edition = StationPostureContext.Current, Version = AboutViewModel.VersionOf(typeof(AboutViewModel).Assembly), AirGapped = AppModeContext.IsAirGapped, Signature = ReleaseSignature.Current?.Verdict,
                LicenceUntil = (licence?.VerifiedClaims ?? licence?.ExpiredClaims)?.ExpiresUtcDate, LicenceReadOnly = LicenseGate.IsReadOnly, Audit = audit,
            };
        }
    }

    /// <summary>A step of the self-test for a person: its name in words, and only the type of the error when it failed.</summary>
    internal static class SelfCheckNames
    {
        public static SupportCheck Of(SelfTest.Step step) => new(step.Name switch
        {
            "assemblies" => "Componentele programului", "sqlcipher" => "Baza de date criptată", "pdf" => "Raportul PDF", "pipeline" => "Analiza unui caz de probă",
            "motor" => step.Note ? "Motorul rapid de analiză (nu este folosit aici; analiza merge fără el)" : "Motorul rapid de analiză", _ => "Altă verificare",
        }, step.Ok, step.Ok ? "" : SupportLog.TypeOf(step.Detail));
    }

    /// <summary>The state of the sealed audit and the last things signed or anchored in it.</summary>
    internal static class SettingsAudit
    {
        public const int Shown = 5;

        public static AuditRead Read()
        {
            if (!AuthApp.IsReady) return new("Jurnalul de audit nu se poate citi: autentificarea aplicației nu este pornită.", false, []);
            try
            {
                var verdict = AuthApp.Service.VerifyAuditSnapshot(out var content);
                return Read(verdict, content);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new("Jurnalul de audit nu a putut fi citit: " + ErrorText.Of(ex), false, []); }
        }

        /// <summary>The newest entries first. A journal that does not verify proves nothing, so none of its entries is shown.</summary>
        internal static AuditRead Read(ChainVerification verdict, byte[] content)
        {
            if (verdict.Status == ChainStatus.Broken)
                return new($"Jurnalul de audit nu se verifică: {verdict.Message}. Ce este scris în el nu se arată aici până nu se lămurește cauza.", false, []);
            var lines = new List<SettingLine>();
            foreach (var line in Enumerable.Reverse(HashChain.Lines(content)))
            {
                if (lines.Count == Shown) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                AuthAuditEntry? entry;
                try { entry = JsonSerializer.Deserialize<AuthAuditEntry>(line, Json.Line); }
                catch (JsonException) { continue; }   // the verdict above already covers the lines; an entry of another shape is not a signature
                if (entry is not null && Describe(entry) is { } what) lines.Add(new(CaseClock.At(entry.WhenUtc, TimeZoneInfo.Local), what));   // the clock of this station, not the one of an open case
            }
            return new(RoText.Capitalize(verdict.Message) + ".", true, lines);
        }

        private static string? Describe(AuthAuditEntry e)
        {
            string V(string key) => e.Detail.Split("; ").FirstOrDefault(p => p.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..].Trim() ?? "";
            return e.Event switch
            {
                OperationAudit.AnchorRecorded => $"cod de ancorare pentru hârtie {V("anchor")} (înregistrarea {V("seq")} a jurnalului)",
                OperationAudit.AnchorExported => $"cod de ancorare {V("anchor")} dat într-un fișier (înregistrarea {V("seq")} a jurnalului)",
                OperationAudit.ReportOfficerSigned => $"raportul „{V("report")}”, semnat de {V("signer")}; verificare: {V("verdict")}",
                _ => null,
            };
        }
    }

    /// <summary>Where the data is and how much room it takes. Reads only; meant to run off the interface thread.</summary>
    internal static class StationData
    {
        public static IReadOnlyList<SettingLine> Read(string dataDirectory, string commonDirectory, Func<string, (long Free, long Total)?>? drive = null) =>
        [
            new("Folderul cazurilor și al bazei de lucru", dataDirectory),
            new("Spațiu liber pe acel disc", (drive ?? DriveOf)(dataDirectory) is { } d ? $"{Size(d.Free)} din {Size(d.Total)}" : "nu a putut fi aflat"),
            new("Cazuri în acest folder", Cases(Path.Combine(dataDirectory, "Cases"))),
            new("Baza de lucru", WorkingDatabase(Path.Combine(dataDirectory, "LogAnalyzer.db"))),
            new("Datele comune ale stației", $"{commonDirectory} (conturi, registre, profiluri, jurnalul de audit)"),
        ];

        /// <summary>As Windows Explorer shows it, with the decimal comma.</summary>
        internal static string Size(long bytes) => DeviceText.BinaryBytes(bytes).Replace('.', ',');

        private static (long, long)? DriveOf(string directory)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(directory));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                var drive = new DriveInfo(root);
                return drive.IsReady ? (drive.AvailableFreeSpace, drive.TotalSize) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        private static string WorkingDatabase(string path)
        {
            try { return DatabaseFileSize.Text(path).Replace('.', ','); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "mărimea nu a putut fi citită"; }
        }

        /// <summary>A case is a folder with its case.json. What cannot be read is counted, never left out in silence.</summary>
        private static string Cases(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return "niciun caz";
                int cases = 0, unread = 0;
                long bytes = 0;
                foreach (var folder in Directory.EnumerateDirectories(directory))
                {
                    if (!File.Exists(Path.Combine(folder, "case.json"))) continue;
                    cases++;
                    try { bytes += new DirectoryInfo(folder).EnumerateFiles("*", Every).Sum(f => f.Length); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unread++; }
                }
                if (cases == 0) return "niciun caz";
                return RoText.Count(cases, "caz", "cazuri") + ", " + Size(bytes)
                    + (unread > 0 ? $" (mărimea nu a putut fi citită pentru {RoText.CountMasc(unread, "caz", "cazuri")})" : "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "folderul cazurilor nu a putut fi citit: " + ErrorText.Of(ex); }
        }

        private static readonly EnumerationOptions Every = new() { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
    }

    /// <summary>What the files beside the program say about the version.</summary>
    internal static class ReleaseFacts
    {
        /// <summary>The date of the version, from the list of components (CycloneDX) that the package carries; null when the folder has none, or more than one.</summary>
        public static string? VersionDate(string baseDirectory)
        {
            try
            {
                if (Directory.GetFiles(baseDirectory, "*.cdx.json") is not [var file]) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object
                    && m.TryGetProperty("timestamp", out var t) && t.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(t.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                    ? at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }
}
