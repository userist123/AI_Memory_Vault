using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Investigation;

namespace LogAnalyzer.UI.Services
{
    /// <summary>One file of the package: the text the person reads on the page is the text that is written.</summary>
    public sealed record SupportFile(string Name, string Text)
    {
        public override string ToString() => Name;
    }

    /// <summary>One check the application makes on itself, reduced to its result: the name comes from the program, a failure is told only by the type of the error.</summary>
    public sealed record SupportCheck(string Name, bool Ok, string Failure = "");

    /// <summary>
    /// What the package says about the program and the station. Only numbers, dates, versions and values of closed lists: there is no field in which a name, a path, a serial
    /// number or the text of an error could arrive.
    /// </summary>
    public sealed record SupportFacts
    {
        public StationPosture Edition { get; init; }
        public string Version { get; init; } = "";
        public string? VersionDate { get; init; }
        public bool AirGapped { get; init; }
        public ReleaseSignatureVerdict? Signature { get; init; }
        public DateTime? LicenceUntil { get; init; }
        public bool LicenceReadOnly { get; init; }
        public UiSettings Display { get; init; } = new();
        public bool ExpertLevel { get; init; }

        public Version Windows { get; init; } = Environment.OSVersion.Version;
        public Architecture Machine { get; init; } = RuntimeInformation.OSArchitecture;
        public Architecture Process { get; init; } = RuntimeInformation.ProcessArchitecture;
        public Version Runtime { get; init; } = Environment.Version;
        public int Processors { get; init; } = Environment.ProcessorCount;
        public long MemoryBytes { get; init; } = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        public long UsedBytes { get; init; } = Environment.WorkingSet;
        public CultureInfo Language { get; init; } = CultureInfo.InstalledUICulture;
        public CultureInfo Formats { get; init; } = CultureInfo.CurrentCulture;
        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

        public ChainStatus? Audit { get; init; }
        public InstalledCheck? Files { get; init; }
        public IReadOnlyList<SupportCheck> Checks { get; init; } = [];
    }

    /// <summary>
    /// „Pachet pentru asistență”: what the maker of the application needs to understand a fault, and nothing personal. Nothing is searched for and hidden, because a name that no
    /// list knows would pass: the package is made only of <see cref="SupportFacts"/> and of the lines <see cref="SupportLog"/> recognises as the program's own.
    /// </summary>
    public sealed class SupportPackage
    {
        public const string FactsName = "informatii.txt";
        /// <summary>The logs of the application (<see cref="StartupLog"/>) that go into the package, under these names.</summary>
        public static readonly IReadOnlyList<string> Logs = ["startup_debug.log", "startup_crash.log"];

        private SupportPackage(IReadOnlyList<SupportFile> files, string suggestedName) { Files = files; SuggestedName = suggestedName; }

        public IReadOnlyList<SupportFile> Files { get; }
        public string SuggestedName { get; }

        public static SupportPackage Build(SupportFacts facts, string logDirectory, DateTimeOffset now) => new(
            [new(FactsName, Describe(facts, now)), .. Logs.Select(l => new SupportFile(Path.ChangeExtension(l, ".txt"), SupportLog.Read(Path.Combine(logDirectory, l))))],
            $"Asistenta_LogAnalyzer_{now.UtcDateTime.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture)}.zip");

        /// <summary>The bytes of the .zip: exactly <see cref="Files"/>, as UTF-8 text.</summary>
        public byte[] ToZip()
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var f in Files)
                {
                    using var s = zip.CreateEntry(f.Name).Open();
                    s.Write([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(f.Text)]);
                }
            return bytes.ToArray();
        }

        private static string Describe(SupportFacts f, DateTimeOffset now)
        {
            var t = new StringBuilder();
            void Head(string s) => t.AppendLine().AppendLine(s);
            void Row(string name, string value) => t.AppendLine($"  {name}: {value}");
            t.AppendLine("Pachet pentru asistență, LogAnalyzer").AppendLine("Făcut la " + now.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC")
                .AppendLine("Nu conține nume de persoane, de conturi, de stații sau de organizații, numere de serie, căi de fișiere, fișierul sau numărul licenței, date din cazuri.");
            Head("Programul");
            Row("Ediția", StationPostures.EditionLabel(f.Edition) + " (" + ModuleCatalog.ModuleName(f.Edition) + ")");
            Row("Versiunea", Plain(f.Version) + (f.VersionDate is { } d ? ", din " + Plain(d) : ""));
            Row("Modul de lucru", f.AirGapped ? "izolat" : "cu rețea");
            Row("Semnătura programului", f.Signature switch
            {
                ReleaseSignatureVerdict.Allowed => "acceptată la pornire", ReleaseSignatureVerdict.Refused => "refuzată la pornire", _ => "neverificată (versiune fără semnătură configurată)",
            });
            Row("Licența", f.LicenceUntil is { } until ? $"valabilă până la {until:yyyy-MM-dd}" + (f.LicenceReadOnly ? "; aplicația este în mod doar citire" : "") : "nu a putut fi citită");
            var start = f.Display.StartPage switch
            {
                StartPage.StationControl => "Control stație", StartPage.Investigation => "Investigație", StartPage.LastUsed => "ultima folosită", _ => "Acasă",
            };
            Row("Afișare", $"nivelul {(f.ExpertLevel ? "Expert" : "Simplu")}, textul {f.Display.TextScale} %, pagina de pornire: {start}");
            Head("Stația");
            Row("Windows", $"{f.Windows}, {f.Machine}");
            Row(".NET", $"{f.Runtime}, {f.Process}");
            Row("Procesoare", f.Processors.ToString(CultureInfo.InvariantCulture));
            Row("Memorie", $"{StationData.Size(f.MemoryBytes)}, din care aplicația folosește {StationData.Size(f.UsedBytes)}");
            Row("Limba Windows", $"{Plain(f.Language.Name)}; formatul datelor și al numerelor {Plain(f.Formats.Name)}");
            var offset = f.Zone.GetUtcOffset(now);
            Row("Fusul orar", $"UTC{(offset < TimeSpan.Zero ? '-' : '+')}{offset:hh\\:mm}{(f.Zone.SupportsDaylightSavingTime ? ", cu oră de vară" : "")}");
            Head("Verificările aplicației");
            foreach (var c in f.Checks) Row(c.Name, c.Ok ? "în regulă" : "NU a reușit" + (c.Failure.Length > 0 ? $" ({SupportLog.TypeOf(c.Failure)})" : ""));
            Row("Fișierele programului", f.Files switch
            {
                null => "neverificate", { Compared: 0 } => "nu s-au putut compara cu lista pachetului", { Same: true } i => $"toate cele {RoText.Count(i.Compared, "fișier", "fișiere")} din pachet sunt neschimbate",
                { } i => $"{RoText.Count(i.Compared, "fișier", "fișiere")} în lista pachetului; diferențe: {RoText.Number(i.Differences)}",
            });
            Row("Jurnalul de audit", f.Audit switch { ChainStatus.Valid => "verificat, în regulă", ChainStatus.Legacy => "are și înregistrări în format vechi, neverificabile", ChainStatus.Broken => "NU se verifică", _ => "nu a putut fi citit" });
            return t.ToString();
        }

        /// <summary>A version, a date or the code of a language; anything else is not what the field is for and is left out.</summary>
        private static string Plain(string value) => Regex.IsMatch(value, @"\A(?:[0-9][0-9A-Za-z.\-]{0,31}|[a-z]{2,3}(?:-[A-Z][A-Za-z]{1,3}){0,2})\z", RegexOptions.CultureInvariant) ? value : "necunoscută";
    }

    /// <summary>
    /// The application's own log without anything personal. It is not cleaned of what is known to be personal: only what the program itself is stays (the time, the steps it writes,
    /// the types of the errors and the methods they passed through). Messages of errors, paths, values and any other line are left out, and it is said how many.
    /// </summary>
    internal static class SupportLog
    {
        /// <summary>How the lines written by the application begin (App.xaml.cs, SessionGuard, the investigation page); a test compares the list with the sources.</summary>
        internal static readonly IReadOnlyList<string> Steps =
        [
            "OnStartup starting...", "Startup warning:", "Message box hook not installed", "Dispatcher unhandled exception (ContinueWithMessage)", "Dispatcher unhandled exception (CloseApplication)",
            "Dispatcher unhandled exception", "Data folder not accepted; shutting down.", "Mode: AirGapped", "Mode: Network", "Mode:", "Connectivity:", "Station role:", "Building ServiceProvider...",
            "ServiceProvider built. Initializing Database...", "Working database unreadable and not replaced; shutting down.", "Database initialized.", "Showing SplashWindow...", "SplashWindow shown.",
            "First start recorded in the application audit chain.", "First start not recorded:", "Verifying license...", "License is not activated. Showing ActivationWindow...",
            "ActivationWindow ShowDialog returned:", "Shutdown called due to license failure.", "Licence activation not recorded in the auth audit; shutting down.", "Auth setup state:",
            "Auth audit seal not recorded:", "Anti-rollback witness folder moved aside:", "License expired", "Edition policy version not recorded in the auth audit:", "Edition policy version", "Clock memory unavailable:",
            "Clock memory:", "Sign-in cancelled; shutting down.", "Resolving MainWindow...", "Showing MainWindow...", "MainWindow first frame rendered.", "MainWindow shown. Closing SplashWindow...",
            "Startup complete.", "CRASH:", "Session guard, while closing:", "Session guard failed:", "Investigation run failed:",
        ];

        /// <summary>What may stay after a step that ends with „:”: the states of the program's own lists, one word.</summary>
        private static readonly HashSet<string> States =
        [
            .. Enum.GetNames<ConnectivityState>(), .. Enum.GetNames<StationRole>(), .. Enum.GetNames<AuthSetupState>(), .. Enum.GetNames<ClockMemoryState>(), bool.TrueString, bool.FalseString,
        ];

        internal const int MaxLines = 1500;
        private const int MaxBytes = 2 << 20;
        private const RegexOptions Plain = RegexOptions.CultureInvariant;
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
        private const string Roots = @"(?:System|Microsoft|MS|LogAnalyzer|CommunityToolkit|QuestPDF|SQLitePCL|Windows)";
        private static readonly Regex When = new(@"^(?:\s*(?<ms>\d{1,12}) ms  |(?<at>\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)\S{0,20}  )", Plain, Limit);
        private static readonly Regex Error = new($@"(?<![\w.]){Roots}(?:\.[A-Za-z_]\w*)*\.\w*Exception\b(?: \(0x[0-9A-Fa-f]{{8}}\))?", Plain, Limit);
        private static readonly Regex Frame = new($@"^\s*at (?<method>{Roots}\.[\w.+`<>|$\[\],]+)\(.*?(?::line (?<line>\d+))?\s*$", Plain, Limit);
        private static readonly Regex State = new(@"^ (?<word>[A-Za-z]{2,20})(?=\s|$)", Plain, Limit);
        private static readonly Regex End = new(@"^\s*--- End of (?:inner exception stack trace|stack trace from previous location) ---\s*$", Plain, Limit);

        /// <summary>The log as it goes into the package; a log that is not there or cannot be read is said.</summary>
        public static string Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return "Aplicația nu a scris acest jurnal." + Environment.NewLine;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var cut = stream.Length > MaxBytes;
                if (cut) stream.Seek(-MaxBytes, SeekOrigin.End);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var text = reader.ReadToEnd();
                return $"Scris ultima dată la {File.GetLastWriteTimeUtc(path).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC."
                    + (cut ? " Jurnalul este mai lung; mai jos este numai sfârșitul lui." : "") + Environment.NewLine + Reduce(text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Jurnalul nu a putut fi citit ({TypeOf(ex.GetType().FullName ?? "")})." + Environment.NewLine; }
        }

        internal static string Reduce(string text)
        {
            var kept = new List<string>();
            int left = 0;
            foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string? own;
                try { own = Own(line); }
                catch (RegexMatchTimeoutException) { own = null; }
                if (own is null) left++; else kept.Add(own);
            }
            var shown = kept.Count <= MaxLines ? kept : kept[^MaxLines..];
            return string.Join(Environment.NewLine, shown) + Environment.NewLine
                + (kept.Count > shown.Count ? $"Rânduri mai vechi, neincluse: {kept.Count - shown.Count}." + Environment.NewLine : "")
                + (left > 0 ? $"Rânduri scoase, pentru că puteau conține date personale: {left}." + Environment.NewLine : "");
        }

        /// <summary>What of the line is the program's own; null = nothing.</summary>
        private static string? Own(string line)
        {
            if (End.IsMatch(line)) return "   ---";
            if (Frame.Match(line) is { Success: true } f) return "   at " + f.Groups["method"].Value + (f.Groups["line"].Success ? ", linia " + f.Groups["line"].Value : "");
            var when = When.Match(line);
            var rest = line[when.Length..];
            var step = Steps.FirstOrDefault(s => rest.StartsWith(s, StringComparison.Ordinal));
            var types = Error.Matches(rest).Select(m => m.Value).ToList();
            if (step is null && types.Count == 0) return null;
            if (step is not null && step.EndsWith(':') && State.Match(rest[step.Length..]) is { Success: true } s && States.Contains(s.Groups["word"].Value)) step += " " + s.Groups["word"].Value;
            var time = when.Groups["ms"].Success ? when.Groups["ms"].Value.PadLeft(7) + " ms  " : when.Groups["at"].Success ? when.Groups["at"].Value + "  " : "";
            return time + string.Join(" ", new[] { step ?? "" }.Concat(types).Where(p => p.Length > 0));
        }

        private static readonly Regex Type = new(@"\A(?:\w+\.)*\w*Exception(?=:|\z)", Plain, Limit);

        /// <summary>The type an error begins with, as the program writes it („IOException: …”); its message is never repeated.</summary>
        internal static string TypeOf(string error) => Type.Match(error) is { Success: true } m ? m.Value : "eroare";
    }
}
