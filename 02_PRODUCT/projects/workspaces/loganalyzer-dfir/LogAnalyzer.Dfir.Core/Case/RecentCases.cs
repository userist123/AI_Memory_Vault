using System.Text.Json;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Case;

/// <summary>How an existing case was found when it was opened (WP5). Anything other than <see cref="Active"/> is shown read-only.</summary>
public enum CaseLifecycle { Active, Sealed, Archived, Invalidated, IntegrityFailed }

public static class CaseLifecycleNames
{
    public static string Spec(CaseLifecycle l) => l switch
    {
        CaseLifecycle.Active => "ACTIVE", CaseLifecycle.Sealed => "SEALED", CaseLifecycle.Archived => "ARCHIVED",
        CaseLifecycle.Invalidated => "INVALIDATED", _ => "INTEGRITY_FAILED",
    };

    public static string Label(CaseLifecycle l) => l switch
    {
        CaseLifecycle.Active => "activ", CaseLifecycle.Sealed => "sigilat (închis)", CaseLifecycle.Archived => "arhivat",
        CaseLifecycle.Invalidated => "invalidat", _ => "integritate eșuată",
    };

    /// <summary>Romanian label of a stored spec name (ACTIVE -> activ); an unknown value is shown lower-cased, never dropped.</summary>
    public static string LabelFromSpec(string? spec) =>
        string.IsNullOrEmpty(spec) ? "necunoscut" :
        Enum.GetValues<CaseLifecycle>().Where(l => Spec(l) == spec).Select(l => (CaseLifecycle?)l).FirstOrDefault() is { } life ? Label(life) : spec.ToLowerInvariant();
}

/// <summary>One remembered case. <see cref="State"/> is the last known lifecycle (spec name), not a live reading.</summary>
public sealed record RecentCase(string Path, string Title, DateTimeOffset LastOpenedUtc, string State)
{
    /// <summary>The station the evidence names, as last seen when the case was shown; "" when it names none or the case was not shown since the list keeps it.</summary>
    public string Station { get; init; } = "";
}

/// <summary>A remembered case with what the folder looks like now. A folder that no longer exists is shown as missing, never dropped silently.</summary>
public sealed record RecentCaseView(RecentCase Entry, bool Exists)
{
    public string StateText => Exists ? Entry.State : "LIPSĂ (folderul nu mai există)";

    /// <summary>Display only: the state in Romanian words (the stored spec name is unchanged).</summary>
    public string DisplayState => Exists ? CaseLifecycleNames.LabelFromSpec(Entry.State) : StateText;

    /// <summary>Display only: the last-opened time on the clock of the tables, dd.MM.yyyy HH:mm.</summary>
    public string LastOpenedLocalText => "deschis ultima dată " + Language.StationClock.Shown(Entry.LastOpenedUtc, "dd.MM.yyyy HH:mm");

    /// <summary>
    /// Display only: „stația X”, and „(analizată pe Y)” when the evidence was brought to another computer: the case file holds only that computer (T10-15). Empty when the case file is missing or
    /// cannot be read. Two cases with the same default name are told apart by it (T8-18).
    /// </summary>
    public string StationText
    {
        get
        {
            try
            {
                var file = System.IO.Path.Combine(Entry.Path, "case.json");
                if (!System.IO.File.Exists(file) || IO.Json.Read<Model.CaseInfo>(file) is not { Host.Length: > 0 } info) return "";
                if (string.IsNullOrEmpty(Entry.Station)) return "analizat pe " + info.Host;
                return "stația " + Entry.Station + (Entry.Station.Equals(info.Host, StringComparison.OrdinalIgnoreCase) ? "" : $" (analizată pe {info.Host})");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { return ""; }
        }
    }

    /// <summary>Display only: the end of the path, where two folders differ (the beginning is the same profile folder).</summary>
    public string PathTail
    {
        get
        {
            var parts = Entry.Path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length <= 2 ? Entry.Path : "…\\" + parts[^2] + "\\" + parts[^1];
        }
    }

    /// <summary>Name announced by a screen reader for the list row (evaluation 2026-11-05: the record text with the full profile path was announced).</summary>
    public override string ToString() => $"{Entry.Title}, {DisplayState}, {LastOpenedLocalText}";
}

/// <summary>
/// The list of recently opened cases, stored per user (default: %LOCALAPPDATA%\LogAnalyzer\recent_cases.json). It only remembers paths; it
/// grants nothing, and a case is always opened through <see cref="CaseWorkspace.Open"/> with its integrity re-check. Entries leave the list only
/// through <see cref="Forget"/>, which the operator calls explicitly.
/// </summary>
public sealed class RecentCases(string file)
{
    public const int MaxEntries = 20;
    private readonly object _gate = new();

    public string File { get; } = file;

    public static string DefaultFile() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer", "recent_cases.json");

    public IReadOnlyList<RecentCaseView> Load()
    {
        lock (_gate) return ReadEntries().Select(e => new RecentCaseView(e, Directory.Exists(e.Path))).ToList();
    }

    /// <summary>Remembers (or moves to the top) a case that was just opened. A list that cannot be written is not an error for the operator: the case is open anyway.</summary>
    /// <param name="station">The station of the evidence, "" when it names none; null = not known here: what the list already holds stays.</param>
    public void Record(string path, string title, CaseLifecycle state, DateTimeOffset? at = null, string? station = null)
    {
        var full = System.IO.Path.GetFullPath(path);
        lock (_gate)
        {
            var all = ReadEntries();
            var list = all.Where(e => !SamePath(e.Path, full)).ToList();
            list.Insert(0, new RecentCase(full, title, at ?? DateTimeOffset.UtcNow, CaseLifecycleNames.Spec(state)) { Station = station ?? all.FirstOrDefault(e => SamePath(e.Path, full))?.Station ?? "" });
            Write(list.Take(MaxEntries).ToList());
        }
    }

    /// <summary>The station of a case already in the list, told once its evidence is shown; its place, its time and its state stay.</summary>
    public void NoteStation(string path, string station)
    {
        var full = System.IO.Path.GetFullPath(path);
        lock (_gate)
        {
            var list = ReadEntries();
            var at = list.FindIndex(e => SamePath(e.Path, full));
            if (at < 0 || list[at].Station == station) return;
            list[at] = list[at] with { Station = station };
            Write(list);
        }
    }

    public void Forget(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        lock (_gate) Write(ReadEntries().Where(e => !SamePath(e.Path, full)).ToList());
    }

    private static bool SamePath(string a, string b) => string.Equals(a.TrimEnd('/', '\\'), b.TrimEnd('/', '\\'), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private List<RecentCase> ReadEntries()
    {
        try
        {
            if (!System.IO.File.Exists(File)) return [];
            return JsonSerializer.Deserialize<List<RecentCase>>(System.IO.File.ReadAllText(File), Json.Options) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    private void Write(List<RecentCase> list)
    {
        try { Json.Write(File, list); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the list is a convenience */ }
    }
}
