using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The answer to „ce s-a șters și de cine?” as the analysis found it (Analysis/deletions.json, written by the pipeline, read by the case loader). timeline.csv keeps no fields, so a reopened case
/// could not find out again which account deleted which file. A row is tied to its record by the place in timeline.csv, checked against the record itself. Paths and commands are kept without passwords.
/// </summary>
public sealed class SavedDeletions
{
    public const string RelPath = "Analysis/deletions.json";
    public const string CurrentSchemaVersion = "1.0";
    public const long MaxFileBytes = 64L * 1024 * 1024;
    /// <summary>A longer answer is not kept; the reopened case then says that it no longer knows.</summary>
    public const int MaxRows = 50_000;

    [JsonPropertyName("schema_version")] public string SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<FileRow> Files { get; set; } = [];
    public List<FileRow> FromBin { get; set; } = [];
    public List<CommandRow> Commands { get; set; } = [];
    public int Other { get; set; }
    public int Unplaced { get; set; }
    public int Restored { get; set; }
    public int Lost { get; set; }
    public List<string> Read { get; set; } = [];
    public List<SourceRow> Missing { get; set; } = [];

    /// <param name="Row">The place of the record in the timeline, counted from 0.</param>
    /// <param name="Key">Source, evidence and locator of the record at that place.</param>
    public sealed record FileRow(int Row, string Key, string Path, DateTimeOffset? At, DeletionSource Source, string Account, string Program, bool Confirmed, bool ToBin);
    public sealed record CommandRow(int Row, string Key, CopyKind Kind, string Program, string Source, string Destination, bool Sure, string Account, DateTimeOffset? At, string Channel);
    public sealed record SourceRow(string Source, string Shows, bool Account);

    private static string KeyOf(TimelineEvent e) => $"{e.Source}|{e.EvidenceId}|{e.Locator}";

    /// <summary>Null when the answer has more than <see cref="MaxRows"/> rows.</summary>
    /// <param name="accountOfSid">The names of the accounts, from the records of the case: a reopened case can no longer find them.</param>
    public static SavedDeletions? From(DeletionReport d, IReadOnlyList<TimelineEvent> timeline, Func<string, string?> accountOfSid)
    {
        if (d.Files.Count + d.FromBin.Count + d.Commands.Count > MaxRows) return null;
        var place = new Dictionary<TimelineEvent, int>(ReferenceEqualityComparer.Instance);
        foreach (var e in d.Files.Concat(d.FromBin).Select(f => f.Event).Concat(d.Commands.Select(c => c.Event))) place[e] = -1;
        for (int i = 0; i < timeline.Count; i++) if (place.ContainsKey(timeline[i])) place[timeline[i]] = i;
        string Name(string account) => AccountResolver.IsSid(account) && accountOfSid(account) is { Length: > 0 } name ? name : account;
        FileRow File(DeletedFile f) => new(place[f.Event], KeyOf(f.Event), SecretMask.Apply(f.Path), f.At, f.Source, Name(f.Account), f.Program, f.Confirmed, f.ToBin);
        return new()
        {
            Files = [.. d.Files.Select(File)], FromBin = [.. d.FromBin.Select(File)],
            Commands = [.. d.Commands.Select(c => new CommandRow(place[c.Event], KeyOf(c.Event), c.Command.Kind, c.Command.Program, SecretMask.Apply(c.Command.Source),
                                                                 SecretMask.Apply(c.Command.Destination), c.Sure, Name(c.Account), c.At, c.Channel))],
            Other = d.Other, Unplaced = d.Unplaced, Restored = d.Restored, Lost = d.Lost, Read = [.. d.Read], Missing = [.. d.Missing.Select(m => new SourceRow(m.Source, m.Shows, m.Account))],
        };
    }

    public void Write(string path) => Json.Write(path, this);

    /// <summary>The kept answer, or null when the file does not exist. A file that cannot be read or is not complete throws: the loader says it, it is not read as „nothing was deleted”.</summary>
    public static SavedDeletions? ReadFile(string path)
    {
        if (!System.IO.File.Exists(path)) return null;
        var size = new FileInfo(path).Length;
        if (size > MaxFileBytes) throw new InvalidDataException($"deletions.json are {RoText.Count(size, "octet", "octeți")}, peste limita de {RoText.Number(MaxFileBytes)}; nu a fost citit");
        var s = JsonSerializer.Deserialize<SavedDeletions>(System.IO.File.ReadAllText(path), Json.Options) ?? throw new JsonException("deletions.json este gol");
        SchemaVersions.Accept(s.SchemaVersion, "deletions.json");
        static bool Whole(FileRow? f) => f is { Key: not null, Path: not null, Account: not null, Program: not null } && Enum.IsDefined(f.Source);
        bool whole = s is { Files: not null, FromBin: not null, Commands: not null, Read: not null, Missing: not null } && s.Files.All(Whole) && s.FromBin.All(Whole)
            && s.Commands.All(c => c is { Key: not null, Program: not null, Source: not null, Destination: not null, Account: not null, Channel: not null } && Enum.IsDefined(c.Kind))
            && s.Read.All(x => x is not null) && s.Missing.All(m => m is { Source: not null, Shows: not null })
            && s is { Other: >= 0, Unplaced: >= 0, Restored: >= 0, Lost: >= 0 };   // „-3 înregistrări” is not an answer
        return whole ? s : throw new InvalidDataException("deletions.json are o intrare incompletă");
    }

    /// <summary>The answer over the timeline read back from timeline.csv; null when a row does not name the record at its place: an answer is never put over another timeline.</summary>
    public DeletionReport? Over(IReadOnlyList<TimelineEvent> timeline)
    {
        bool There(int row, string key) => row >= 0 && row < timeline.Count && KeyOf(timeline[row]) == key;
        if (!Files.Concat(FromBin).All(f => There(f.Row, f.Key)) || !Commands.All(c => There(c.Row, c.Key))) return null;
        DeletedFile File(FileRow f) => new(f.Path, f.At, f.Source, f.Account, f.Program, f.Confirmed, timeline[f.Row]) { ToBin = f.ToBin };
        return new([.. Files.Select(File)], [.. Commands.Select(c => new DeletionCommand(new(c.Kind, c.Program, c.Source, c.Destination), c.Sure, c.Account, c.At, c.Channel, timeline[c.Row]))],
            Other, Unplaced, [.. FromBin.Select(File)], Restored, Lost, Read, [.. Missing.Select(m => (m.Source, m.Shows, m.Account))]);
    }
}
