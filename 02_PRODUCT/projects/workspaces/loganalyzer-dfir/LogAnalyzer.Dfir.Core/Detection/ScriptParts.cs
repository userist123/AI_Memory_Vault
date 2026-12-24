using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// The parts of the long scripts among the recorded PowerShell blocks (event 4104). Windows cuts a long script anywhere and writes each part as an event of its own, so a comment opened in
/// one part can hold the start of the next. That is known only from the parts themselves, and only when every part before was recorded.
/// </summary>
public sealed class ScriptParts
{
    private readonly Dictionary<TimelineEvent, bool> _inComment = new(ReferenceEqualityComparer.Instance);

    public ScriptParts(IEnumerable<TimelineEvent> scripts)
    {
        static string F(TimelineEvent e, string name) => e.Fields.TryGetValue(name, out var value) ? value : "";
        foreach (var script in scripts.GroupBy(e => (e.Host, Id: F(e, "ScriptBlockId"))).Where(g => g.Key.Id.Length > 0))
        {
            ShellText.Open? open = ShellText.Open.Nothing;
            int next = 1;
            foreach (var part in script.GroupBy(e => int.TryParse(F(e, "MessageNumber"), out var n) ? n : 0).OrderBy(g => g.Key))
            {
                if (part.Key != next++ || open is not { } known) break;
                foreach (var e in part) _inComment[e] = known == ShellText.Open.Comment;
                // the same record can be in the evidence twice, from the station and from a copied log; two different texts for one part leave the rest unknown
                var texts = part.Select(e => F(e, "ScriptBlockText")).Distinct(StringComparer.Ordinal).Take(2).ToList();
                open = texts.Count == 1 ? ShellText.After(texts[0], known) : null;
            }
        }
    }

    /// <summary>Whether the text of this event begins inside a comment; null when a part before it is missing.</summary>
    public bool? InComment(TimelineEvent script) => _inComment.TryGetValue(script, out var known) ? known : null;
}
