using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// One text while its passwords are looked for: where they stand, where cmd itself ends a command in it, where a quotation closes, and how much may still be read. Shared by every reader of
/// the text (<see cref="SecretWords"/>), also by those that read what stands between quotation marks.
/// </summary>
internal sealed class SearchedText(string text)
{
    public string Text { get; } = text;
    public List<(int Start, int End)> Hide { get; } = [];

    // ---------------------------------------------------------------- the time

    // reading once costs about ten steps for a character; a text written to be read again and again from the same place stops here, whatever its trick is
    private long _left = 64L * text.Length + 100_000;

    /// <summary>The same limit on every machine: the time does not decide what is shown. Above it the text counts as not checked.</summary>
    public void Count(int characters)
    {
        if ((_left -= characters) < 0) throw new RegexMatchTimeoutException();
    }

    private readonly Dictionary<char, (int From, int At)> _closing = [];

    /// <summary>The first closing mark from here on, else the place where the line (for cmd, the command) ends without one. Remembered: a quotation that is never closed is searched once.</summary>
    public int Closing(int from, int to, char close)
    {
        if (!_closing.TryGetValue(close, out var known) || from < known.From || from > known.At)
        {
            int stop = CommandEnd(from, Text.Length) is >= 0 and var end ? end : Text.Length, at = from;
            while (at < stop && Text[at] != close && Text[at] is not ('\r' or '\n')) at++;
            Count(at - from + 1);
            _closing[close] = known = (from, at);
        }
        return Math.Min(known.At, to);
    }

    // ---------------------------------------------------------------- PowerShell

    private readonly HashSet<(int, int)> _known = [];
    /// <summary>What „$(…)” runs inside a password: read after everything else, because it can hold a password too.</summary>
    public List<(int Start, int End)> Runs { get; } = [];

    /// <summary>
    /// Hides a text in quotation marks. PowerShell runs what „$(…)” holds inside „"”: „"x$(evil.exe)"” is a password and a second command, and the second one stays readable. When it is not
    /// closed here (a mark inside it ended the quotation, or the text was cut), what reads as a command stays readable; anything else is hidden, and „$(” shows that there was something more.
    /// </summary>
    public void HideText(int from, int end)
    {
        const string marks = "\"'`\\“”„";
        bool ran = false;
        int at = from;
        while (at < end)
        {
            int run = Text.IndexOf("$(", at, end - at, StringComparison.Ordinal);
            if (run < 0) break;
            int open = 1, close = run + 2;
            for (; close < end && open > 0; close++) open += Text[close] == '(' ? 1 : Text[close] == ')' ? -1 : 0;
            Count(close - run);
            at = close;
            if (open == 0 && close - run < 4 || run > 0 && Text[run - 1] == '`') continue;       // „$()”, „`$(”: nothing runs
            if (Text.AsSpan(from, run - from).IndexOfAnyExcept(marks) >= 0) Hide.Add((from, run));
            (from, ran) = (close, true);
            if (open > 0 && !SecretWords.StartsCommand(Text, run + 2, end)) { from = run + 2; break; }
            var inside = (run + 2, open == 0 ? close - 1 : close);
            if (_known.Add(inside)) Runs.Add(inside);
        }
        if (end > from && (!ran || Text.AsSpan(from, end - from).IndexOfAnyExcept(marks) >= 0)) Hide.Add((from, end));
    }

    // ---------------------------------------------------------------- cmd

    private static readonly Regex RunByCmd = SecretMask.Make(@"^\s{0,20}(?:""[^""\r\n]{0,260}\\cmd(?:\.exe)?""|[^\s""]{0,260}(?<![^\\/\s])cmd(?:\.exe)?|""?%comspec%""?)\s{0,20}(?:/[^ckr\s/](?::\w{1,10})?\s{0,20}){0,8}/[ckr]\s{0,20}");
    private readonly List<int> _ends = CommandEnds(text);

    /// <summary>The first „&amp;” or „|” of the range where cmd ends a command, -1 when there is none or the text is not a line of cmd.</summary>
    public int CommandEnd(int from, int to)
    {
        int i = _ends.BinarySearch(from);
        if (i < 0) i = ~i;
        return i < _ends.Count && _ends[i] < to ? _ends[i] : -1;
    }

    /// <summary>
    /// When cmd runs the whole text: the operators that it takes as such. Its only quotation mark is „"”, so what follows one of these is a second command whatever other marks stand around
    /// it, and it must stay readable.
    /// </summary>
    private static List<int> CommandEnds(string text)
    {
        var ends = new List<int>();
        if (text.AsSpan().IndexOfAny('&', '|') < 0 || RunByCmd.Match(text) is not { Success: true } start) return ends;
        int i = start.Length, line = text.AsSpan(i).IndexOfAny('\r', '\n') is >= 0 and var n ? i + n : text.Length, last = -1;
        // it takes off the first „"” and the last one, unless there are only two and nothing special between them
        if (i < line && text[i] == '"' && text.LastIndexOf('"', line - 1, line - i) is var end && end > i
            && (text.IndexOf('"', i + 1) != end || text.AsSpan(i, end - i).IndexOfAny("&<>()@^|") >= 0)) (last, i) = (end, i + 1);
        bool quoted = false;
        for (; i < line; i++)
        {
            char c = text[i];
            if (c == '"') { if (i != last) quoted = !quoted; }
            else if (quoted) continue;
            else if (c == '^') i++;
            else if (c is '&' or '|' && text[i - 1] is not ('>' or '<')) ends.Add(i);   // „2>&1” is no second command
        }
        return ends;
    }
}
