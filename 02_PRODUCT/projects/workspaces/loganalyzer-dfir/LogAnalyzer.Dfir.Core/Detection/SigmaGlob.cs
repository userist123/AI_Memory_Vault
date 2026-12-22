namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// The string values of the Sigma specification: <c>*</c> = any sequence (also empty), <c>?</c> = exactly one character (one UTF-16 unit),
/// <c>\*</c> and <c>\?</c> = the literal characters, <c>\\</c> = one backslash, a backslash before any other character stays a backslash.
/// Matching is ordinal, case-insensitive, without regular expressions: the text between stars is searched leftmost and never revisited.
/// </summary>
internal sealed class SigmaGlob
{
    /// <summary>One run between two stars: literals and runs of "?", of a fixed total length.</summary>
    private sealed record Segment(IReadOnlyList<(int At, string Text)> Literals, int Length)
    {
        public bool IsAt(string value, int i)
        {
            foreach (var (at, text) in Literals)
                if (!value.AsSpan(i + at, text.Length).Equals(text, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
    }

    private readonly Segment[] _segments;   // one more than the number of (collapsed) stars

    private SigmaGlob(Segment[] segments) => _segments = segments;

    /// <param name="pattern">The value as written in the rule (after YAML).</param>
    /// <param name="starBefore">A star before the text (contains, endswith).</param>
    /// <param name="starAfter">A star after the text (contains, startswith).</param>
    /// <param name="literal">The text, unescaped, when the value itself has no wildcard; otherwise null.</param>
    /// <returns>The matcher when the value has a wildcard, otherwise null.</returns>
    public static SigmaGlob? Parse(string pattern, bool starBefore, bool starAfter, out string? literal)
    {
        var segments = new List<Segment>();
        var literals = new List<(int, string)>();
        var run = new System.Text.StringBuilder();
        var whole = new System.Text.StringBuilder();
        int length = 0;
        bool wildcard = false;
        void EndRun()
        {
            if (run.Length == 0) return;
            literals.Add((length, run.ToString()));
            length += run.Length;
            run.Clear();
        }
        void Star()
        {
            EndRun();
            // consecutive stars are one star: an empty segment is kept only at the start
            if (length > 0 || segments.Count == 0) segments.Add(new Segment(literals.ToArray(), length));
            literals.Clear();
            length = 0;
        }
        if (starBefore) Star();
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '*') { wildcard = true; Star(); continue; }
            if (c == '?') { wildcard = true; EndRun(); length++; continue; }
            if (c == '\\' && i + 1 < pattern.Length && pattern[i + 1] is '*' or '?' or '\\') c = pattern[++i];
            run.Append(c);
            whole.Append(c);
        }
        if (starAfter) Star();
        EndRun();
        segments.Add(new Segment(literals.ToArray(), length));
        literal = wildcard ? null : whole.ToString();
        return wildcard ? new SigmaGlob(segments.ToArray()) : null;
    }

    public bool IsMatch(string value)
    {
        var first = _segments[0];
        if (_segments.Length == 1) return value.Length == first.Length && first.IsAt(value, 0);
        var last = _segments[^1];
        int limit = value.Length - last.Length;                       // where the last segment starts
        if (limit < first.Length || !first.IsAt(value, 0) || !last.IsAt(value, limit)) return false;
        int pos = first.Length;
        for (int s = 1; s < _segments.Length - 1; s++)
        {
            var seg = _segments[s];
            int found = Find(value, seg, pos, limit);
            if (found < 0) return false;
            pos = found + seg.Length;
        }
        return true;
    }

    /// <summary>Leftmost start in [from, limit - length] where the segment matches, or -1.</summary>
    private static int Find(string value, Segment seg, int from, int limit)
    {
        int lastStart = limit - seg.Length;
        if (lastStart < from) return -1;
        if (seg.Literals.Count == 0) return from;                     // only "?"
        var (at, text) = seg.Literals[0];
        for (int start = from; start <= lastStart;)
        {
            int j = value.AsSpan(start + at, lastStart - start + text.Length).IndexOf(text, StringComparison.OrdinalIgnoreCase);
            if (j < 0) return -1;
            start += j;
            if (seg.IsAt(value, start)) return start;
            start++;
        }
        return -1;
    }
}
