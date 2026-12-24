using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Acquisition;

/// <summary>
/// The SRUM database (bytes sent and received per program, about one row an hour) and the ESE files beside it. Windows writes them all the time, so a copy of the database alone is
/// often a "dirty shutdown" database (JET -550), which can be read only with the transaction logs of the SAME moment. The whole set is therefore copied from ONE Volume Shadow Copy
/// made for this collection and deleted after it. Reading the logs directly is not enough: on a Windows 11 desktop SRU.log, SRUtmp.log and SRUDB.jfm are held without sharing, and the
/// source was lost (first run there, 2026-12-23). Without a shadow copy the older way remains: the database through esentutl /vss and the logs that can be read, which are of another
/// moment; the notes and the gap of the source say so. Needs elevation.
/// </summary>
public sealed class SrumCollector : ICollector
{
    public string Name => CollectedBy;
    public string Version => "1.1";
    public bool RequiresElevation => true;
    public CollectionProfile Profiles => CollectionProfile.StandardAndUp;

    public const string CollectedBy = "SrumCollector", SrumLogSourceType = "srum_log";

    internal const string OneMomentNote = "baza SRUM și jurnalele ei ESE sunt din aceeași copie de umbră",
                          MixedMomentNote = "baza SRUM a fost copiată cu esentutl, iar jurnalele ei ESE au fost citite direct, în alt moment";

    private const string DatabaseName = "SRUDB.dat";
    internal const long MaxLogBytes = 64L * 1024 * 1024;
    internal const int MaxLogs = 100;

    private readonly WindowsSearchIndexCollector.ISnapshot _snapshot;
    private readonly string _dir;

    public SrumCollector() : this(new WmiShadowCopy()) { }
    /// <summary>Tests: another snapshot provider and another folder.</summary>
    internal SrumCollector(WindowsSearchIndexCollector.ISnapshot snapshot, string? dir = null)
    {
        _snapshot = snapshot;
        _dir = dir ?? Path.Combine(Environment.SystemDirectory, "sru");
    }

    /// <summary>True for a database that this collector took together with its logs from one shadow copy. Only its own record counts: the notes of a brought file are text somebody wrote.</summary>
    internal static bool FromOneMoment(EvidenceItem database) =>
        database.Collector == CollectedBy && database.AcquisitionMethod == "acquired" && (database.Notes ?? "").Contains(OneMomentNote, StringComparison.Ordinal);

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        var database = Path.Combine(_dir, DatabaseName);
        if (!ctx.IsElevated) return CollectorOutcome.NotAvailable("SRUM: necesită drepturi de administrator", database);
        // the attributes, not File.Exists: a file that may not be read is not a file that is not there
        try { _ = File.GetAttributes(database); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return CollectorOutcome.NotAvailable($"SRUM: baza {DatabaseName} nu există pe această stație", database, SourceAbsence.Undetermined);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }       // the copy below tells why

        var o = new CollectorOutcome { Source = database };
        if ((Link(_dir) ?? Link(database)) is { } link)
        {
            o.Errors.Add($"SRUM: {link} {ShadowCopyFiles.LinkRefused}");
            o.Status = EvidenceStatus.Failed;
            return o;
        }
        var folder = Folder(ctx.Case);
        try
        {
            if (!FromShadowCopy(ctx.Case, folder, o, ct)) Directly(ctx.Case, folder, o, ct);
        }
        catch (OperationCanceledException)
        {
            // what was copied and not registered (a registered file is read-only) is not evidence and does not stay in the case
            try { foreach (var f in Directory.GetFiles(folder)) if (!File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly)) File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        o.Status = o.Evidence.Count == 0 ? EvidenceStatus.Failed : o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success;
        return o;
    }

    /// <summary>The path when it is a link. What cannot be asked is told by the copy.</summary>
    private static string? Link(string path)
    {
        try { return ShadowCopyFiles.IsLink(path) ? path : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The logs are looked for beside the database, so a second collection in the same case has a folder of its own.</summary>
    private static string Folder(CaseWorkspace ws)
    {
        var raw = ws.RawDir("SRUM");
        return Directory.EnumerateFileSystemEntries(raw).Any() ? Directory.CreateDirectory(Path.Combine(raw, Guid.NewGuid().ToString("N")[..8])).FullName : raw;
    }

    /// <summary>The set of one moment. False when the database could not be copied this way (the reason is in the errors): nothing of it stays in the case.</summary>
    private bool FromShadowCopy(CaseWorkspace ws, string folder, CollectorOutcome o, CancellationToken ct)
    {
        var volume = Path.GetPathRoot(_dir)!;
        string id, device;
        try { (id, device) = ShadowCopyFiles.Create(_snapshot, volume, Name, ws, o); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            o.Errors.Add($"copia de umbră pentru baza SRUM și jurnalele ei nu a putut fi creată ({ErrorText.Of(ex).TrimEnd('.')})");
            return false;
        }
        var copied = new List<string>();
        bool whole;
        try
        {
            var there = device.TrimEnd('\\') + _dir[(volume.Length - 1)..];             // "C:\" keeps the separator before the rest
            var why = Link(there) is null ? ShadowCopyFiles.CopyCapped(Path.Combine(there, DatabaseName), Path.Combine(folder, DatabaseName), WindowsSearchIndexCollector.MaxFileBytes, ct)
                                          : "folderul ei " + ShadowCopyFiles.LinkRefused;
            if (why is not null)
            {
                o.Errors.Add($"{DatabaseName}: {why}");
                return false;
            }
            copied.Add(DatabaseName);
            int before = o.Errors.Count;
            foreach (var log in Logs(there, o))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(log);
                if (ShadowCopyFiles.CopyCapped(log, Path.Combine(folder, name), MaxLogBytes, ct) is { } no) o.Errors.Add($"jurnalul SRUM {name}: {no}");
                else copied.Add(name);
            }
            whole = o.Errors.Count == before;
        }
        finally { ShadowCopyFiles.Delete(_snapshot, id, Name, ws, o); }
        o.Tool = "Win32_ShadowCopy + copy";
        foreach (var name in copied)
            Register(ws, folder, name, $"Copiat din copia de umbră {id}, făcută pentru această colectare; {(whole ? OneMomentNote : "nu toate jurnalele ESE ale bazei au putut fi copiate din ea")}.", o);
        return true;
    }

    /// <summary>Without a shadow copy of the set: the database through esentutl, which makes a copy of its own, and the logs that Windows lets be read.</summary>
    private void Directly(CaseWorkspace ws, string folder, CollectorOutcome o, CancellationToken ct)
    {
        var tool = ToolRunner.System32("esentutl.exe");
        var target = Path.Combine(folder, DatabaseName);
        o.Tool = "esentutl.exe";
        o.ToolVersion = ToolRunner.FileVersion(tool);
        var run = ToolRunner.Run(tool, ["/y", Path.Combine(_dir, DatabaseName), "/vss", "/d", target], Path.Combine(ws.Root, "Logs", "tools"), "esentutl_srum", TimeSpan.FromMinutes(10), ct);
        o.ExitCode = run.ExitCode;
        o.Commands.Add(run.CommandLine);
        if (run.ExitCode != 0 || !File.Exists(target)) { o.Errors.Add($"{DatabaseName}: esentutl exit {run.ExitCode}"); return; }
        string note = $"Fără o copie de umbră a întregului set: {MixedMomentNote}.";
        Register(ws, folder, DatabaseName, note, o);
        foreach (var log in Logs(_dir, o))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(log);
            try
            {
                if (ShadowCopyFiles.IsLink(log)) { o.Errors.Add($"jurnalul SRUM {name}: {ShadowCopyFiles.LinkRefused}"); continue; }
                using (var from = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var to = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    from.CopyTo(to);
                Register(ws, folder, name, note, o);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                o.Errors.Add($"jurnalul SRUM {name} nu a putut fi copiat: {ErrorText.Of(ex).TrimEnd('.')} (o bază „murdară” nu mai poate fi recuperată complet)");
            }
        }
    }

    private void Register(CaseWorkspace ws, string folder, string name, string note, CollectorOutcome o) =>
        o.Evidence.Add(ws.RegisterStored(Path.Combine(folder, name), Path.Combine(_dir, name), "SRUM", name == DatabaseName ? "srum" : SrumLogSourceType, TemporalType.Historical, Name, Version, notes: note));

    /// <summary>The files to take beside the database from <paramref name="dir"/>. A folder that cannot be listed and logs over the limit are told.</summary>
    private static List<string> Logs(string dir, CollectorOutcome o)
    {
        try
        {
            var all = SrumAuxiliaryFiles(dir);
            if (all.Count > MaxLogs) o.Errors.Add($"lângă baza SRUM sunt {RoText.Count(all.Count, "fișier", "fișiere")}; s-au copiat cele mai noi {MaxLogs}");
            return all.Count <= MaxLogs ? [.. all] : [.. all.OrderByDescending(File.GetLastWriteTimeUtc).Take(MaxLogs)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            o.Errors.Add($"jurnalele SRUM nu au putut fi căutate: {ErrorText.Of(ex).TrimEnd('.')}");
            return [];
        }
    }

    /// <summary>The ESE files beside SRUDB.dat that a recovery needs: SRU.chk, SRU*.log, SRU*.jrs (reserve logs) and SRUDB.jfm.</summary>
    internal static IReadOnlyList<string> SrumAuxiliaryFiles(string sruDir)
    {
        if (!Directory.Exists(sruDir)) return [];
        return Directory.EnumerateFiles(sruDir).Where(f =>
        {
            var n = Path.GetFileName(f);
            return n.Equals("SRU.chk", StringComparison.OrdinalIgnoreCase) || n.Equals("SRUDB.jfm", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SRU", StringComparison.OrdinalIgnoreCase) && (n.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".jrs", StringComparison.OrdinalIgnoreCase));
        }).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
