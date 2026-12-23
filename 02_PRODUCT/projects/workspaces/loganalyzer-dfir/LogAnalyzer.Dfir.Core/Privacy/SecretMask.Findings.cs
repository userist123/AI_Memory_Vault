using System.Reflection;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Privacy;

public static partial class SecretMask
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public;
    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
    /// <summary>Every text of a finding, also one that is added to the model later; the identifiers are not texts.</summary>
    private static readonly PropertyInfo[] Texts = typeof(Finding).GetProperties(Instance)
        .Where(p => p.PropertyType == typeof(string) && p.SetMethod is not null && p.Name is not (nameof(Finding.FindingId) or nameof(Finding.RuleId))).ToArray();
    private static readonly PropertyInfo[] TextLists = typeof(Finding).GetProperties(Instance).Where(p => p.PropertyType == typeof(List<string>) && p.SetMethod is not null).ToArray();

    /// <summary>
    /// The finding as it is shown and written: no password in any of its texts. The same object when there was none, else a copy (the rules that ran before keep theirs). Applied once the
    /// rules have finished: a rule never reads masked text.
    /// </summary>
    public static Finding Of(Finding f)
    {
        Finding? copy = null;
        void Set(PropertyInfo p, object? value) => p.SetValue(copy ??= (Finding)Clone.Invoke(f, null)!, value);
        foreach (var p in Texts)
            if (p.GetValue(f) is string { Length: > 0 } text && Apply(text) is var shown && shown != text) Set(p, shown);
        foreach (var p in TextLists)
            if (p.GetValue(f) is List<string> { Count: > 0 } list && Masked(list, Apply) is { } shown) Set(p, shown);
        if (Masked(f.SupportingEvidence, Of) is { } evidence) Set(typeof(Finding).GetProperty(nameof(Finding.SupportingEvidence))!, evidence);
        if (Masked(f.AuditTrail, a => Apply(a.Detail) is var d && d != a.Detail ? a with { Detail = d } : a) is { } trail) Set(typeof(Finding).GetProperty(nameof(Finding.AuditTrail))!, trail);
        if (f.AirGap is { } gap && Of(gap) is var shownGap && !ReferenceEquals(gap, shownGap)) Set(typeof(Finding).GetProperty(nameof(Finding.AirGap))!, shownGap);
        if (f.Sequence is { } sequence && Masked(sequence.Steps, s => Apply(s.ObjectName) is var o && Apply(s.Note) is var n && (o != s.ObjectName || n != s.Note) ? s with { ObjectName = o, Note = n } : s) is { } steps)
            Set(typeof(Finding).GetProperty(nameof(Finding.Sequence))!, sequence with { Steps = steps });
        return copy ?? f;
    }

    /// <summary>What a reference shows of the evidence; its place in the evidence stays as it is.</summary>
    public static EvidenceRef Of(EvidenceRef r) => Apply(r.Quote) is var q && Apply(r.Description) is var d && (q != r.Quote || d != r.Description) ? r with { Quote = q, Description = d } : r;

    /// <summary>
    /// A row of the timeline as it is written in a file that a person gives away: no password in its summary. The same object when there was none, else a copy: the case keeps its own rows,
    /// which the rules and the filters read.
    /// </summary>
    public static TimelineEvent Of(TimelineEvent e)
    {
        var shown = Apply(e.Summary);
        if (shown == e.Summary) return e;
        var copy = (TimelineEvent)Clone.Invoke(e, null)!;
        typeof(TimelineEvent).GetProperty(nameof(TimelineEvent.Summary))!.SetValue(copy, shown);
        return copy;
    }

    private static AirGapDetail Of(AirGapDetail g)
    {
        var shown = g with { Observed = Apply(g.Observed), ObjectName = Apply(g.ObjectName), Destination = Apply(g.Destination), Evidence = Masked(g.Evidence, Apply) ?? g.Evidence };
        return shown == g ? g : shown;
    }

    /// <summary>Null when nothing changed.</summary>
    private static List<T>? Masked<T>(IReadOnlyList<T> list, Func<T, T> mask)
    {
        List<T>? shown = null;
        for (int i = 0; i < list.Count; i++)
        {
            var one = mask(list[i]);
            if (shown is null && !EqualityComparer<T>.Default.Equals(one, list[i])) shown = [.. list.Take(i)];
            shown?.Add(one);
        }
        return shown;
    }

    /// <summary>The registry value or the variable has the name of a password (DefaultPassword, PGPASSWORD): what it holds is one.</summary>
    public static bool IsSecretName(string? name) => !string.IsNullOrWhiteSpace(name) && SecretWords.IsSecretName(name.Trim()[(name.Trim().LastIndexOf('\\') + 1)..]);
}
