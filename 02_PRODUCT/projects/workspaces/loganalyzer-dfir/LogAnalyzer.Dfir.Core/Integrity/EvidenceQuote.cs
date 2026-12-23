using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Integrity;

/// <summary>
/// Planner #11 A1: what a piece of evidence QUOTES from the original (the key fields of the row, or the raw line), where the time of the row comes from, and its channel,
/// so the owner can put the report next to the original on paper. Built only from the timeline row the reference points to; nothing is invented.
/// A password in it is hidden (<see cref="SecretMask"/>): the quote is read by people and written in every output, the row itself keeps the original.
/// </summary>
public static class EvidenceQuote
{
    public const int MaxQuoteLength = 400;
    public const string UnknownTimeSource = "Necunoscut";
    public const string EvtxTime = "EVTX TimeCreated";
    public const string PrefetchEarlierTime = "Prefetch: o rulare anterioară";
    public const string RegistryLastWrite = "Registry LastWrite (cheie)";
    public const string PrefetchTime = "Prefetch: ultima rulare";
    public const string SnapshotTime = "Instantaneu la colectare";
    public const string TextLineTime = "Linie de jurnal text";

    /// <summary>Most relevant first: who, from where, how, what ran, what object (EVTX EventData), then what a registry value says.</summary>
    private static readonly string[] Priority =
    [
        "TargetUserName", "SubjectUserName", "TargetDomainName", "SubjectDomainName", "IpAddress", "WorkstationName", "LogonType",
        "ProcessName", "NewProcessName", "ParentProcessName", "Image", "CommandLine", "ServiceName", "ImagePath", "TaskName", "ObjectName",
        "ValueName", "Name", "Command", "Data", "Value", "Key", "updateTitle",
    ];
    /// <summary>The program whose arguments a task, a shortcut or a jump list keeps in the field „Arguments”.</summary>
    private static readonly string[] ProgramFields = ["Command", "LnkTarget", "Target", "EnvTarget"];
    private static readonly string[] NameFields = ["ValueName", "ObjectValueName", "TargetObject", "Name"], ContentFields = ["Data", "Value", "NewValue", "OldValue", "Details"];
    private const int MaxFields = 10;
    private static readonly Regex TextLine = new(@"(^|:)line=\d+$", RegexOptions.Compiled);
    private static readonly Regex Control = new(@"[\r\n\t\0]+", RegexOptions.Compiled);

    /// <summary>The quote, time source and channel of one row.</summary>
    public static (string Quote, string TimeSource, string Channel) From(TimelineEvent row, Func<string, string>? hide = null)
    {
        // planner #12 B3: the stored snapshots of the audit policy and the local accounts quote their raw line (CSV line / JSON object) and are a collection-time snapshot
        if (row.Source is "auditpol" or "Conturi locale" or "BitLocker") return (Truncate(RawLine(row), MaxQuoteLength), SnapshotTime, row.Source);
        bool evtx = row.Source.StartsWith("EventLog:", StringComparison.Ordinal);
        bool text = !evtx && (TextLine.IsMatch(row.Locator) || row.Source.StartsWith("Artifact:", StringComparison.Ordinal) || row.Source == "PowerShellTranscript");
        string quote = text ? Truncate(RawLine(row), MaxQuoteLength) : Truncate(FieldsQuote(row, hide), MaxQuoteLength);
        string channel = evtx ? row.Source["EventLog:".Length..] : row.Source;
        return (quote, TimeSourceOf(row, evtx, text), channel);
    }

    private static string TimeSourceOf(TimelineEvent row, bool evtx, bool text)
    {
        if (row.Source == "live system") return SnapshotTime;
        // a source that keeps no time says why, when the parser said it (MountedDevices keeps the identity, not when)
        if (row.Time.Utc is null)
            return LogAnalyzer.Dfir.Language.TimeSources.Ro(row.TimeSemantics) is var why && why.StartsWith("fără oră", StringComparison.Ordinal) ? Truncate("Din sursă: " + why, 160) : UnknownTimeSource;
        // rows of an exported log (JSON) are events too, but their time was not read from an EVTX file
        if (evtx && (row.ParserId.Length == 0 || row.ParserId.StartsWith("Evtx", StringComparison.OrdinalIgnoreCase))) return EvtxTime;
        if (row.Source == "Prefetch") return row.TimeSemantics.StartsWith("previous", StringComparison.OrdinalIgnoreCase) ? PrefetchEarlierTime : PrefetchTime;
        if (text) return TextLineTime;
        var sem = row.TimeSemantics.Trim();
        if (sem.Contains("key last written", StringComparison.OrdinalIgnoreCase) || sem.Contains("last write of the key", StringComparison.OrdinalIgnoreCase)) return RegistryLastWrite;
        if (sem.Length == 0 || sem is "t" or "recorded") return UnknownTimeSource;
        return Truncate("Din sursă: " + LogAnalyzer.Dfir.Language.TimeSources.Ro(sem), 160);
    }

    private static string RawLine(TimelineEvent row)
    {
        foreach (var k in new[] { "RawLine", "Raw", "Text" })
            if (row.Fields.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return Clean(SecretMask.Apply(v));
        return SummaryQuote(row);
    }

    /// <summary>Main-session review 2026-11-19: the parser's summary is NOT the original text; it is labelled so nobody compares it word for word with the source.</summary>
    public const string SummaryLabel = "Rezumat (nu textul original): ";
    private static string SummaryQuote(TimelineEvent row) => string.IsNullOrWhiteSpace(row.Summary) ? "" : SummaryLabel + Clean(SecretMask.Apply(row.Summary));

    private static string FieldsQuote(TimelineEvent row, Func<string, string>? hide)
    {
        var shown = new List<string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // the event that writes a registry value tells its name and its content in two fields (Security 4657, Sysmon 13)
        bool secret = NameFields.Any(k => row.Fields.TryGetValue(k, out var name) && SecretMask.IsSecretName(name));
        string Program() => ProgramFields.Select(k => row.Fields.GetValueOrDefault(k, "")).Append(row.Path).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "";
        void Add(string key)
        {
            if (shown.Count >= MaxFields || !used.Add(key) || !row.Fields.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v)) return;
            // masked before the lines are joined and before the quote is cut; what an argument means is told by its program, which is another field
            if (hide is not null) v = hide(v);
            shown.Add($"{key}={(secret && ContentFields.Contains(key, StringComparer.OrdinalIgnoreCase) ? SecretMask.Hidden : Clean(key.Equals("Arguments", StringComparison.OrdinalIgnoreCase) ? SecretMask.Arguments(Program(), v) : SecretMask.Apply(v)))}");
        }
        foreach (var k in Priority) Add(k);
        foreach (var k in row.Fields.Keys.Where(k => !k.StartsWith('_')).OrderBy(k => k, StringComparer.Ordinal)) Add(k);
        return shown.Count > 0 ? string.Join("; ", shown) : SummaryQuote(row);
    }

    private static string Clean(string s) => Control.Replace(s ?? "", " ").Trim();

    /// <summary>At most <paramref name="max"/> characters including the closing "…", cut on a character boundary (a surrogate pair is never split).</summary>
    public static string Truncate(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
        int cut = max - 1;
        if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
        return s[..cut] + "…";
    }

    /// <summary>
    /// Fills Quote / TimeSource / Channel of the references from their timeline rows (same pass as the source hash). A reference whose row is not found keeps what it
    /// carries (live snapshot references are filled where they are built); when it carries nothing the quote stays empty and the time source "Necunoscut".
    /// </summary>
    public static void Bind(IList<EvidenceRef> refs, IReadOnlyDictionary<(string EvidenceId, string Locator), TimelineEvent> rows, Func<string, string>? hide = null)
    {
        for (int i = 0; i < refs.Count; i++)
        {
            var r = refs[i] = SecretMask.Of(refs[i]);
            if (!rows.TryGetValue((r.EvidenceId, r.Locator), out var row)) continue;
            var (quote, ts, channel) = From(row, hide);
            refs[i] = r with { Quote = quote, TimeSource = ts, Channel = channel };
        }
    }

    public static Dictionary<(string EvidenceId, string Locator), TimelineEvent> Index(IEnumerable<TimelineEvent> timeline)
    {
        var d = new Dictionary<(string, string), TimelineEvent>();
        foreach (var e in timeline) d.TryAdd((e.EvidenceId, e.Locator), e);
        return d;
    }
}
