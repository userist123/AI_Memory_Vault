using System.Runtime.CompilerServices;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Parsers;

namespace LogAnalyzer.Dfir.Windows.Acquisition;

/// <summary>
/// CapabilityAccessManager.db of Windows 11 (which programs used the camera, the microphone and the location, about 30 days) with the -wal beside it, copied by the rules
/// <see cref="UserHistoryCollector"/> has for the database of a browser. A collector of its own, so that a file only an administrator may read does not mark the browser history as incomplete.
/// Windows keeps the file for SYSTEM and for its service, so an administrator is refused too (seen on Windows Server 2025, 2026-12-24): it is then read with the right to make backup copies.
/// </summary>
public sealed class CapabilityHistoryCollector : ICollector
{
    public string Name => "CapabilityHistoryCollector";
    public string Version => "1.0";
    /// <summary>Tried without elevation too: what Windows refuses is said.</summary>
    public bool RequiresElevation => false;
    public CollectionProfile Profiles => CollectionProfile.StandardAndUp;
    /// <summary>The first Windows with this file: Windows 11 22H2.</summary>
    internal const int FirstBuild = 22621;

    private readonly string _database;
    private readonly int _build;
    private readonly UserHistoryCollector _copier;

    public CapabilityHistoryCollector() : this(null) { }

    /// <summary>For tests: another path, another Windows build, another copy of a file in use, another way to open the file and to open it when it is refused.</summary>
    internal CapabilityHistoryCollector(string? database, int? build = null, Func<string, string, string, string, CancellationToken, VssCopyResult>? vssCopy = null, Func<IReadOnlySet<string>?>? shadowIds = null,
        Func<string, Stream>? open = null, Func<string, Stream>? openRefused = null)
    {
        _database = database ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "CapabilityAccessManager", CapabilityHistoryParser.DatabaseFileName);
        _build = build ?? Environment.OSVersion.Version.Build;
        _copier = new UserHistoryCollector(() => [], vssCopy, shadowIds, "", CapabilityHistoryParser.MaxFileBytes)
            { Name = Name, OpenShared = open ?? UserHistoryCollector.OpenForReading, OpenRefused = openRefused ?? WindowsDataRootSystem.OpenForBackup };
    }

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct) => _copier.CollectCapabilities(ctx, _database, _build >= FirstBuild, ct);

    /// <summary>
    /// A database chosen by the operator goes into the case with the -wal beside it, in one folder, so the parser finds both; without one, the parser says it.
    /// </summary>
    internal static List<EvidenceItem> Import(LogAnalyzer.Dfir.Case.CaseWorkspace ws, string database)
    {
        var dir = Directory.CreateDirectory(Path.Combine(ws.RawDir("Import:" + CapabilityHistoryParser.SourceTypeName), Guid.NewGuid().ToString("N"))).FullName;
        EvidenceItem Take(string from, string name, string type, string note)
        {
            var dest = Path.Combine(dir, name);
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                src.CopyTo(dst);
            File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(from));
            return ws.RegisterStored(dest, from, "Import:" + CapabilityHistoryParser.SourceTypeName, type, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion, action: "imported", notes: note);
        }
        var origin = LogAnalyzer.Dfir.Analysis.EvidenceOrigin.Label(database);
        var note = (origin.Length > 0 ? $"Sursă istorică ({origin}). " : "") + "Importat de operator din: ";
        var items = new List<EvidenceItem> { Take(database, CapabilityHistoryParser.DatabaseFileName, CapabilityHistoryParser.SourceTypeName, note + database) };
        if (File.Exists(database + "-wal"))
            items.Add(Take(database + "-wal", CapabilityHistoryParser.DatabaseFileName + "-wal", CapabilityHistoryParser.WalSourceType, note + database + "-wal"));
        return items;
    }

    /// <summary>A -wal chosen beside its database is taken with it, not a second time.</summary>
    internal static bool TakenWithDatabase(string file, IReadOnlyCollection<string> all) =>
        Path.GetFileName(file).Equals(CapabilityHistoryParser.DatabaseFileName + "-wal", StringComparison.OrdinalIgnoreCase)
        && all.Any(x => x.Equals(file[..^4], StringComparison.OrdinalIgnoreCase) && Investigation.InvestigationPipeline.ImportType(x) == CapabilityHistoryParser.SourceTypeName);
}

public sealed partial class UserHistoryCollector
{
    /// <summary>The -wal first, the database after it, each by the rules of this collector (no link followed, a limit, a shadow copy only for a file in use).</summary>
    internal CollectorOutcome CollectCapabilities(CollectorContext ctx, string database, bool expected, CancellationToken ct)
    {
        const string label = "istoricul camerei și al microfonului", name = CapabilityHistoryParser.DatabaseFileName, wal = name + "-wal";
        var o = new CollectorOutcome { Source = database, Tool = "copiere directă (acces partajat sau cu dreptul de copie de rezervă al administratorului); esentutl.exe /vss doar pentru un fișier blocat", ToolVersion = ToolRunner.FileVersion(ToolRunner.System32("esentutl.exe")) };
        var folder = Path.GetDirectoryName(database)!;
        if (!Present(o, label, database, name, folder))
        {
            if (o.Errors.Count > 0) { o.Status = EvidenceStatus.Failed; return o; }
            o.Commands.Add($"{database}: fișierul nu există (Windows îl ține de la Windows 11 22H2)");
            if (!expected) { o.Status = EvidenceStatus.Empty; return o; }
            o.Errors.Add($"{name} (istoricul folosirii camerei și a microfonului) lipsește; Windows îl ține de la Windows 11 22H2");
            o.Status = EvidenceStatus.NotAvailable;
            o.Absence = SourceAbsence.Undetermined;
            return o;
        }
        var before = _shadowIds();
        var vssUsed = new StrongBox<bool>(false);
        var logDir = Path.Combine(ctx.Case.Root, "Logs", "tools");
        try
        {
            var dbDest = NewDest(Path.Combine(ctx.Case.RawDir("UserHistory"), "Capabilities"), name);
            string walDest = dbDest + "-wal", walHow = "";
            bool walThere = Present(o, label, database + "-wal", wal, folder);
            bool walEmpty = walThere && new FileInfo(database + "-wal").Length == 0;
            bool withWal = walThere && CopyOne(o, $"{label}: {wal}", database + "-wal", walDest, _maxBrowserBytes, vssUsed, logDir, "esentutl_capabilities_wal", ct, out walHow);
            if (!CopyOne(o, $"{label}: {name}", database, dbDest, _maxBrowserBytes, vssUsed, logDir, "esentutl_capabilities", ct, out var how))
            {
                TryDelete(walDest);
                if (o.Errors.Count == 0) o.Errors.Add($"{label}: {name} este gol");
            }
            else
            {
                if (withWal)
                    o.Evidence.Add(ctx.Case.RegisterStored(walDest, database + "-wal", "CapabilityAccess", CapabilityHistoryParser.WalSourceType, TemporalType.Historical, Name, Version,
                        notes: $"Fișier însoțitor al {name} ({walHow}); parserul îl pune lângă copia de lucru a bazei sau, dacă nu îl poate folosi, o spune ca gol."));
                o.Evidence.Add(ctx.Case.RegisterStored(dbDest, database, "CapabilityAccess", CapabilityHistoryParser.SourceTypeName, TemporalType.Historical, Name, Version,
                    notes: $"Istoricul folosirii camerei, microfonului și locației ({how}); SHA-256 calculat la colectare. Parserul lucrează pe o copie de lucru. "
                         + (withWal ? $"Copiat împreună cu {wal} (fișiere copiate pe rând, pot fi din momente diferite)." : !walThere && o.Errors.Count == 0 || walEmpty ? CapabilityHistoryParser.NoWalNote : $"{wal} nu a putut fi copiat.")));
            }
        }
        finally
        {
            if (vssUsed.Value) CheckLeftoverShadows(ctx, o, before);
        }
        // the copy rules speak of a browser that keeps its file open; here the file is kept by Windows
        for (int i = 0; i < o.Errors.Count; i++) o.Errors[i] = o.Errors[i].Replace("închide browserul sau rulează", "rulează", StringComparison.Ordinal);
        o.Status = o.Evidence.Count == 0 ? EvidenceStatus.Failed : o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success;
        return o;
    }
}
