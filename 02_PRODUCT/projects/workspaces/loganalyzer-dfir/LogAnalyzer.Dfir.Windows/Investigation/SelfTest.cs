using LogAnalyzer.Dfir.Model;
using System.Reflection;
using System.Text;
using LogAnalyzer.Dfir.Windows.Acquisition;
using Microsoft.Data.Sqlite;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// `--self-test`: proves a published (self-contained, single-file) executable runs on a bare machine - no .NET installed, no
/// network, no AI. It loads every LogAnalyzer assembly shipped with the application, opens an encrypted database,
/// renders a PDF with the bundled QuestPDF natives and runs the deterministic investigation pipeline on a tiny built-in
/// corpus twice, requiring identical findings. Each line of the report is "OK name detail" or "FAIL name detail"; "NOTE motor detail"
/// = the engine that reads logs is not used here (see <see cref="MotorSelfTest"/>), which the application can do without. A check that
/// needs the engine to work (the package jobs) asks for the line "OK   motor …".
/// </summary>
public static class SelfTest
{
    public const string Switch = "--self-test";

    public sealed record Step(string Name, bool Ok, string Detail, long Ms = 0)
    {
        /// <summary>The step found nothing wrong, but did not do its work either; the detail says why.</summary>
        public bool Note { get; init; }
    }

    public static bool IsRequested(IEnumerable<string> args) => args.Any(a => a.Equals(Switch, StringComparison.OrdinalIgnoreCase));

    /// <summary>Optional `--self-test-out=&lt;file&gt;`: the report is also written there (a WinExe has no console).</summary>
    public static string? OutputPath(IEnumerable<string> args) =>
        args.FirstOrDefault(a => a.StartsWith("--self-test-out=", StringComparison.OrdinalIgnoreCase))?["--self-test-out=".Length..];

    public static IReadOnlyList<Step> Run(string baseDirectory)
    {
        var steps = new List<Step>();
        void Do(string name, Func<string> body)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { var detail = body(); steps.Add(new Step(name, true, detail, sw.ElapsedMilliseconds)); }
            catch (Exception ex) { steps.Add(new Step(name, false, ErrorText.Of(ex), sw.ElapsedMilliseconds)); }
        }

        Do("assemblies", () =>
        {
            var loaded = 0;
            foreach (var f in Directory.EnumerateFiles(baseDirectory, "LogAnalyzer*.dll"))
            {
                var asm = Assembly.LoadFrom(f);
                _ = asm.GetTypes();
                loaded++;
            }
            // Single-file: the assemblies are bundled, so also touch the ones this code already references.
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("LogAnalyzer", StringComparison.Ordinal) == true))
            { _ = asm.GetTypes(); loaded++; }
            if (loaded == 0) throw new InvalidOperationException("no LogAnalyzer assembly could be loaded");
            return $"{loaded} assemblies loaded";
        });

        Do("sqlcipher", () =>
        {
            SQLitePCL.Batteries_V2.Init();
            var path = Path.Combine(Path.GetTempPath(), "la_selftest_" + Guid.NewGuid().ToString("N") + ".db");
            // No pooling: a pooled connection keeps the file open after Dispose, and Windows then refuses the header read and the delete.
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
            try
            {
                using (var c = new SqliteConnection(cs))
                {
                    c.Open();
                    using var k = c.CreateCommand(); k.CommandText = "PRAGMA cipher = 'sqlcipher'; PRAGMA legacy = 4; PRAGMA key = 'self-test-key'"; k.ExecuteNonQuery();
                    using var v = c.CreateCommand(); v.CommandText = "SELECT sqlite3mc_version()";
                    var version = v.ExecuteScalar() as string;
                    if (string.IsNullOrEmpty(version)) throw new InvalidOperationException("the bundled SQLite does not encrypt (sqlite3mc_version is empty)");
                    using var t = c.CreateCommand(); t.CommandText = "CREATE TABLE t(x TEXT); INSERT INTO t VALUES('ok')"; t.ExecuteNonQuery();
                }
                var head = new byte[16];
                using (var fs = File.OpenRead(path)) fs.ReadExactly(head);
                if (Encoding.ASCII.GetString(head).StartsWith("SQLite format 3", StringComparison.Ordinal)) throw new InvalidOperationException("database is not encrypted");
                using var c2 = new SqliteConnection(cs);
                c2.Open();
                using var k2 = c2.CreateCommand(); k2.CommandText = "PRAGMA cipher = 'sqlcipher'; PRAGMA legacy = 4; PRAGMA key = 'self-test-key'"; k2.ExecuteNonQuery();
                using var r = c2.CreateCommand(); r.CommandText = "SELECT x FROM t";
                if ((string?)r.ExecuteScalar() != "ok") throw new InvalidOperationException("encrypted round trip failed");
                return "encrypted database created and read back";
            }
            finally { try { File.Delete(path); } catch (IOException) { } }
        });

        Do("pdf", () =>
        {
            QuestPDF.Settings.License = LicenseType.Community;
            var bytes = Document.Create(d => d.Page(p => p.Content().Text("LogAnalyzer self-test"))).GeneratePdf();
            if (bytes.Length < 100 || Encoding.ASCII.GetString(bytes, 0, 4) != "%PDF") throw new InvalidOperationException("no PDF produced");
            return $"{bytes.Length} bytes";
        });

        Do("pipeline", () =>
        {
            var a = RunPipelineOnce();
            var b = RunPipelineOnce();
            if (a.Timeline == 0) throw new InvalidOperationException("the built-in corpus produced an empty timeline");
            if (a.Signature != b.Signature) throw new InvalidOperationException("two runs over the same corpus gave different findings");
            return $"{a.Timeline} timeline events, {a.Findings} findings, identical on the second run";
        });

        bool read = false;
        Do("motor", () =>
        {
            (read, var detail) = MotorSelfTest.Run();
            return detail;
        });
        if (steps[^1].Ok && !read) steps[^1] = steps[^1] with { Note = true };

        return steps;
    }

    /// <summary>The step lines (with their duration) and the verdict. <paramref name="refusal"/> is why the run fails although the steps may pass: then the verdict is FAILED.</summary>
    public static string Format(IEnumerable<Step> steps, string? refusal = null)
    {
        var failed = steps.Where(s => !s.Ok).Select(s => s.Name).ToList();
        var reason = refusal ?? (failed.Count > 0 ? "failed steps: " + string.Join(", ", failed) : null);
        return string.Join(Environment.NewLine, steps.Select(s => $"{(!s.Ok ? "FAIL" : s.Note ? "NOTE" : "OK  ")} {s.Name} {s.Detail} ({s.Ms} ms)")) + Environment.NewLine +
            (reason is null ? "SELF-TEST PASSED" : $"REASON {reason.ReplaceLineEndings(" ")}{Environment.NewLine}SELF-TEST FAILED") + Environment.NewLine;
    }

    public static int Execute(IReadOnlyList<string> args, string baseDirectory, IReadOnlyList<string>? startupLines = null, int startupExit = 0)
    {
        var steps = Run(baseDirectory);
        var head = startupLines is { Count: > 0 } ? string.Join(Environment.NewLine, startupLines) + Environment.NewLine : "";
        // The last line of the report and the exit code must say the same thing.
        var refusal = startupExit == 0 ? null
            : $"the start-up was refused (exit {startupExit})" + (startupLines?.FirstOrDefault(l => l.Contains("REFUSED", StringComparison.Ordinal)) is { } why ? ": " + why : "");
        var text = head + Format(steps, refusal);
        var writeProblem = OutputPath(args) is { Length: > 0 } p ? WriteReport(p, text) : null;
        if (writeProblem is not null)
        {
            text = head + Format(steps, refusal ?? writeProblem);   // nothing was written: the console must not say PASSED
            try { Console.Error.WriteLine(writeProblem); } catch (IOException) { }
        }
        try { Console.Out.Write(text); } catch (IOException) { }
        // Nothing is written next to the executable: the installer compares that folder with the verified package, and a file left there stopped every later update.
        return startupExit != 0 ? startupExit : writeProblem is not null ? OutputRefusedExitCode : steps.All(s => s.Ok) ? 0 : 1;
    }

    /// <summary>The first line of a report file: the only thing that lets a later run overwrite it.</summary>
    public const string ReportMarker = "LogAnalyzer self-test report";
    public const int OutputRefusedExitCode = 3;
    private const int MaxReportBytes = 1 << 20;

    /// <summary>
    /// Writes the report to the file named on the command line. The process is elevated, so it never destroys a file: the file is created new, or
    /// overwritten only when its content (read through the same open handle that writes) is an earlier report of this application; a link or other
    /// reparse point is refused. Returns null or the reason; never throws.
    /// </summary>
    public static string? WriteReport(string path, string text)
    {
        var refused = $"Raportul self-test NU a fost scris în {path}: ";
        try
        {
            var bytes = new UTF8Encoding(false).GetBytes(ReportMarker + Environment.NewLine + text);
            var file = new FileInfo(path);
            if (file.LinkTarget is not null || (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                || file.Directory is { Exists: true } d && d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return refused + "calea este o legătură (reparse point).";
            using var s = new FileStream(path, file.Exists ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            if (s.Length > 0)
            {
                if (s.Length > MaxReportBytes || !IsReport(s)) return refused + "fișierul există și nu este un raport self-test al aplicației. Alegeți alt nume.";
                s.SetLength(0);
                s.Position = 0;
            }
            s.Write(bytes);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return refused + ErrorText.Of(ex);
        }
    }

    private static bool IsReport(Stream s)
    {
        using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        var lines = reader.ReadToEnd().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        return lines[0] == ReportMarker && lines[^1] is "SELF-TEST PASSED" or "SELF-TEST FAILED";
    }

    /// <summary>The findings of one run, reduced to a stable signature (ids and times differ between runs; rule, severity and text must not).</summary>
    public static (int Timeline, int Findings, string Signature) RunPipelineOnce(IEnumerable<string>? extraFiles = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "la_selftest_case_" + Guid.NewGuid().ToString("N"));
        try
        {
            var corpus = Path.Combine(root, "corpus");
            Directory.CreateDirectory(corpus);
            var task = Path.Combine(corpus, "orchestratormaintain");
            File.WriteAllBytes(task, BuiltInTask());
            var ws = InvestigationPipeline.NewCase(Path.Combine(root, "cases"), "self-test", new CaseScope
            {
                Purpose = "self-test (sintetic)", PeriodFromUtc = DateTimeOffset.UtcNow, PeriodToUtc = DateTimeOffset.UtcNow.AddHours(1),
                SystemsInScope = [Environment.MachineName], Approver = "self-test", LegalBasis = LegalBasis.Control,
                Network = NetworkCategory.StandalonePc, Classification = ClassificationLevel.Unclassified,
            });
            InvestigationPipeline.Import(ws, new[] { task }.Concat(extraFiles ?? []));
            // An empty library: the self-test must never read (or depend on) the fingerprint sets of the station.
            var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false, hashSets: new LogAnalyzer.Dfir.HashSets.HashSetLibrary(Path.Combine(root, "hashsets-empty")));
            var sig = string.Join("\n", r.Findings.Select(f => $"{f.RuleId}|{f.Severity}|{f.Title}|{f.Description}").OrderBy(x => x, StringComparer.Ordinal));
            return (r.Timeline.Count, r.Findings.Count, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sig))));
        }
        finally { RemoveTestCase(root); }
    }

    /// <summary>The files of a case are read-only, and Windows does not delete such a file: without this every self-test and every support package left a case in the temporary folder.</summary>
    internal static void RemoveTestCase(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // A scheduled task that runs a hidden executable from a user-writable location at logon (UTF-16 LE with BOM, like System32\Tasks).
    private static byte[] BuiltInTask()
    {
        var xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
            "<Task version=\"1.4\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
            "  <RegistrationInfo><Date>2026-09-19T17:58:12.5+03:00</Date><Author>SYNTH-PC\\u</Author><URI>\\orchestratormaintain</URI></RegistrationInfo>\n" +
            "  <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>\n" +
            "  <Principals><Principal id=\"Author\"><UserId>S-1-5-21-1-2-3-1001</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n" +
            "  <Settings><Hidden>true</Hidden><Enabled>true</Enabled></Settings>\n" +
            "  <Actions Context=\"Author\"><Exec><Command>C:\\Users\\u\\AppData\\Local\\Synth\\updater_core.exe</Command><Arguments>-run silent</Arguments></Exec></Actions>\n" +
            "</Task>";
        return [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml)];
    }
}
