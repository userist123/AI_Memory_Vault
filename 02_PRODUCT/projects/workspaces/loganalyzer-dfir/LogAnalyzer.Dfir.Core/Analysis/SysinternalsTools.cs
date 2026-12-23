using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>The trace that an account met a tool that deletes beyond recovery: the key with its licence.</summary>
/// <param name="Accepted">True when the licence was accepted, false when it was only shown, null when the key does not say.</param>
public sealed record EraserTrace(string Tool, string Account, bool? Accepted, DateTimeOffset? At)
{
    [JsonIgnore] public TimelineEvent? Event { get; init; }
}

/// <summary>
/// The tools of Sysinternals (Microsoft) whose licence was met by an account: <c>Software\Sysinternals\&lt;tool&gt;</c> of NTUSER.DAT, value <c>EulaAccepted</c>. A tool writes the key when it is
/// started for the first time and its licence is accepted, in its window or with -accepteula; a script can write it too. The key does not tell each run, nor what the tool did, and its only
/// time is its last write. Read as DLEAPP (windowsSysinternalsEula) and Velociraptor (Windows.Registry.Sysinternals.Eulacheck) read it. Names come from the evidence: their number is limited and they are cleaned.
/// </summary>
public static class SysinternalsTools
{
    public const string EventSource = "Sysinternals";
    public const string UserKey = @"Software\Sysinternals";
    public const string ToolField = "Tool", AccountField = "Account", AcceptedField = "EulaAccepted";
    /// <summary>Microsoft publishes under a hundred tools; the rest are reported as a gap.</summary>
    public const int MaxTools = 500;
    private const string Eraser = "SDelete";

    private static string What(string tool) => tool.ToUpperInvariant() switch
    {
        "SDELETE" => "care șterge fișiere fără posibilitate de recuperare",
        "PSEXEC" => "care rulează comenzi pe alte calculatoare sau cu drepturile Windows",
        "PROCDUMP" => "care salvează memoria unui program într-un fișier; în memorie pot fi și parole",
        _ => "",
    };

    /// <summary>One row for each tool. An account without the key never met one of these tools, or its key was deleted: that is ordinary and is not a gap.</summary>
    /// <param name="account">The profile of the hive, as the other rows of the hive name it.</param>
    public static void Read(RawRegistry reg, string hiveLabel, string account, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        if (reg.OpenKey(UserKey) is not { } root) return;
        if (account == MediaUsageRules.UnknownProfile) account = ServiceAccount(item.OriginalPath);
        var tools = reg.ChildOffsets(root);
        int damaged = 0;
        foreach (var offset in tools.Take(MaxTools))
        {
            ct.ThrowIfCancellationRequested();
            RawKey key;
            try { key = reg.ReadChild(root, offset); }
            catch (InvalidDataException) { damaged++; continue; }
            sink.Add(Event(hiveLabel, key, account, item));
            result.Records++;
        }
        if (damaged > 0)
        {
            result.MalformedRecords += damaged;
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.CountFem(damaged, "cheie", "chei")} din lista uneltelor Sysinternals nu {(damaged == 1 ? "a putut fi citită" : "au putut fi citite")} (date corupte)",
                "Pot lipsi unelte acceptate de acest cont", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (tools.Count > MaxTools)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.CountFem(tools.Count, "cheie", "chei")} în lista uneltelor Sysinternals, peste limita de {RoText.Number(MaxTools)}; restul nu au fost citite",
                "Uneltele de după limită lipsesc din cronologie", "Citirea cheii din registrul copiat, cu altă unealtă", "Posibil"));
    }

    private static string ServiceAccount(string originalPath) =>
        Regex.Match(originalPath ?? "", @"[\\/]ServiceProfiles[\\/]([^\\/]+)[\\/][^\\/]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexDefaults.RuleMatchTimeout) is { Success: true } m ? m.Groups[1].Value
        : Regex.IsMatch(originalPath ?? "", @"[\\/]config[\\/](?:systemprofile[\\/][^\\/]+|DEFAULT)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexDefaults.RuleMatchTimeout) ? "SYSTEM" : MediaUsageRules.UnknownProfile;

    private static TimelineEvent Event(string hiveLabel, RawKey key, string account, EvidenceItem item)
    {
        var tool = RemoteToolLogText.Sane(key.Path[(UserKey.Length + 1)..], 255) is { Length: > 0 } name ? name : "(nume necitibil)";
        var who = RemoteToolLogText.Sane(account, 255);
        var value = key.Value(AcceptedField);
        long? number = value is { Type: RawValue.RegDword, Data.Length: 4 } ? BinaryPrimitives.ReadUInt32LittleEndian(value.Data) : null;
        var what = What(tool);
        var said = value is null ? "are o cheie care nu spune dacă licența a fost acceptată"
            : number is null ? "are o cheie a cărei valoare EulaAccepted nu este de tipul cunoscut: nu se poate spune dacă licența a fost acceptată"
            : number == 0 ? "și-a afișat licența, care nu a fost acceptată" : "are licența acceptată";
        return new TimelineEvent
        {
            Time = Timestamp.FromUtc(key.LastWriteUtc, key.LastWriteUtc.ToString("o", CultureInfo.InvariantCulture), "registry key LastWriteTime"), TimeSemantics = "ultima scriere a cheii",
            Source = EventSource, EvidenceId = item.EvidenceId, User = who == MediaUsageRules.UnknownProfile ? "" : who,
            Summary = $"Unealta {tool} (Sysinternals){(what.Length > 0 ? $", {what}," : "")} {said} {Profile(who)}. Cheia apare când unealta este pornită prima dată, dar o poate scrie și un script; nu arată ce a făcut unealta.",
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium, Locator = $@"{hiveLabel}\{key.Path}",
            Fields = { [ToolField] = tool, [AccountField] = who, [AcceptedField] = number is { } n ? n.ToString(CultureInfo.InvariantCulture) : value is null ? "" : "alt tip", ["Hive"] = hiveLabel, ["Key"] = key.Path },
        };
    }

    private static string Profile(string account) => account is MediaUsageRules.UnknownProfile or "" ? "într-un profil al cărui cont nu este cunoscut" : $"în profilul „{account}”";

    private static string Field(TimelineEvent e, string key) => e.Fields.GetValueOrDefault(key) ?? "";

    // ---- where such tools are judged ----

    /// <summary>The keys of the tool that deletes beyond recovery.</summary>
    internal static List<EraserTrace> Erasers(IReadOnlyList<TimelineEvent> timeline) =>
        [.. Of(timeline, Eraser).Select(e => new EraserTrace(Eraser, Field(e, AccountField), Field(e, AcceptedField) switch { "" or "alt tip" => null, "0" => false, _ => true }, e.Time.Utc) { Event = e })
            .DistinctBy(t => (t.Account.ToUpperInvariant(), t.Accepted, t.At, t.Event!.Host.ToUpperInvariant())).Take(20)];

    private static IEnumerable<TimelineEvent> Of(IReadOnlyList<TimelineEvent> timeline, string tool) => timeline.Where(e => e.Source == EventSource && Field(e, ToolField).Equals(tool, StringComparison.OrdinalIgnoreCase));

    /// <summary>„În profilul „user” a fost acceptată licența uneltei SDelete …”, one sentence for each account, for the answer to „ce s-a șters și de cine?”.</summary>
    internal static List<string> Lines(IReadOnlyList<EraserTrace> erasers, TimeZoneInfo? zone, bool brief) =>
        [.. erasers.OrderByDescending(t => t.Accepted == true).Take(brief ? 1 : 4).Select(t =>
            $"{RoText.Capitalize(Profile(t.Account))} {(t.Accepted switch { true => "a fost acceptată licența", false => "a fost afișată, dar nu acceptată, licența", _ => "este o cheie a" })} uneltei {t.Tool}, {What(t.Tool)}; ultima scriere a cheii: {CaseClock.At(t.At, zone)}"
            + $"{(brief || t.Event is not { EvidenceId.Length: > 0 } e ? "" : $" (Sysinternals, {e.EvidenceId})")}. Cheia apare când unealta este pornită prima dată, dar o poate scrie și un script; nu arată ce s-a șters.")];

    /// <summary>
    /// For each command: the key of the tool in the profile of the account that gave it, on the same computer, in a sentence for the finding, and the key as evidence when it was written together with the
    /// command. For a record without an account, as the installation of a service, only a key written together with it. The timeline is read once, however many commands there are.
    /// </summary>
    internal static Func<string, StationName, IReadOnlyList<DateTimeOffset>, (string Said, List<TimelineEvent> Evidence)> Beside(IReadOnlyList<TimelineEvent> timeline, string tool)
    {
        var accepted = Of(timeline, tool).Where(e => Field(e, AcceptedField) is not ("" or "0" or "alt tip")).ToList();
        if (accepted.Count == 0) return (_, _, _) => ("", []);
        var stations = new RecordStations(timeline);
        return (account, host, times) => Beside(accepted.Where(e => stations.Same(RecordStations.Of(e), host)), tool, account, times);
    }

    private static (string Said, List<TimelineEvent> Evidence) Beside(IEnumerable<TimelineEvent> accepted, string tool, string account, IReadOnlyList<DateTimeOffset> times)
    {
        var name = PlainPhrases.ShortAccount(account);
        bool Together(TimelineEvent k) => k.Time.Utc is { } at && times.Any(t => (t - at).Duration() <= TimeSpan.FromMinutes(2));
        // when the record does not say the account, a profile is named only for a key written together with it: a key of another day can be of somebody who has nothing to do with it (R30-2)
        var keys = accepted.Where(e => name.Length == 0 ? Together(e) : Field(e, AccountField).Equals(name, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
        if (keys.Count == 0) return ("", []);
        var said = $"Licența uneltei {tool} (Sysinternals) este acceptată {string.Join(" și ", keys.Select(k => $"{Profile(Field(k, AccountField))}, ultima scriere a cheii: {CaseClock.At(k.Time.Utc)} ({k.EvidenceId})"))}";
        return (name.Length > 0 ? $"{said}. Cheia apare când unealta este pornită prima dată din acel cont, dar o poate scrie și un script. "
            : $"{said}, la cel mult două minute de {(tool == Eraser ? "comandă" : "instalarea serviciului")}. Cheia arată că unealta a fost pornită din acel profil sau că un script a scris-o; nu arată cine a "
                + (tool == Eraser ? "dat comanda. " : "intrat pe calculator de la distanță. "), [.. keys.Where(Together)]);
    }
}
