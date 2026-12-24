using System.Text;

namespace LogAnalyzer.Dfir.Detection;

internal enum Shell { Line, Cmd, PowerShell }

/// <summary>One word of a statement. <see cref="Value"/> is what the shell reads: without quotation marks and escapes, a bracket as „()” or „{}”.</summary>
internal sealed class Word
{
    public int From, To;
    public string Raw = "", Value = "";
    /// <summary>The whole word is one text in quotation marks.</summary>
    public bool Literal;
    /// <summary>Its parts in quotation marks, without the marks.</summary>
    public List<string>? Texts;
    /// <summary>The statements in its brackets.</summary>
    public List<Statement>? Inner;
}

internal sealed class Statement(string source, List<Word> words)
{
    public Statement(string source) : this(source, []) { }

    public readonly string Source = source;
    public readonly List<Word> Words = words;
    /// <summary>The variables, or the key of a table, that get its result.</summary>
    public readonly List<string> Targets = [];
    /// <summary>The file its output is written to.</summary>
    public string File = "";
    /// <summary>Started with a call operator (&amp; or .).</summary>
    public bool Called;
    /// <summary>The statement whose output it reads through a pipe.</summary>
    public Statement? Before;
    public Statement? Parent;
    /// <summary>The statements of a bracket of cmd whose output goes together through a pipe or into a file. Those of a bracket inside it are held by that one alone: each statement stands in one group.</summary>
    public List<Statement>? Group;
    public int To => Words.Count == 0 ? 0 : Words[^1].To;
    private string? _text;
    /// <summary>The statement as written; kept, because a text can ask for it once for each of its words.</summary>
    public string Text => _text ??= Words.Count == 0 ? "" : Source[Words[0].From..To];
}

/// <summary>„for … %x in (…) do …” of cmd.</summary>
/// <param name="Variable">The sign after the last %: „%a”, „%%a” and „%~a” are the same variable.</param>
/// <param name="Items">What the variable stands for, one value after another; empty when only the station knows it (the lines of a file, the output of a command).</param>
/// <param name="Command">The command whose output is read: „for /f %a in ('command') do …” runs it too.</param>
/// <param name="Body">What is run for each value.</param>
internal sealed record ForLoop(char Variable, IReadOnlyList<string> Items, string? Command, string Body)
{
    /// <summary>The body with the value written in place of the variable, as cmd does before it reads the line.</summary>
    public string With(string item)
    {
        var sb = new StringBuilder(Body.Length + item.Length);
        for (int i = 0; i < Body.Length; i++)
        {
            if (Body[i] == '%')
            {
                int at = i + 1;
                if (at < Body.Length && Body[at] == '%') at++;
                if (at < Body.Length && Body[at] == '~')
                    for (at++; at < Body.Length && Body[at] != Variable && "fdpnxsatzFDPNXSATZ".Contains(Body[at]);) at++;
                if (at < Body.Length && Body[at] == Variable) { sb.Append(item); i = at; continue; }
            }
            sb.Append(Body[i]);
        }
        return sb.ToString();
    }
}

/// <summary>
/// A text split into statements and words by the rules of its own shell, in one pass: the text is written by whoever runs it. „rem” and „::” begin a comment only in cmd,
/// „#” and „&lt;# #&gt;” only in PowerShell; the quotation marks and the escape sign („^”, „`”) are those of the shell.
/// </summary>
internal static class ShellText
{
    private const int MaxBrackets = 32;

    public static string FirstWord(string text)
    {
        var t = text.AsSpan().TrimStart();
        if (t.Length > 0 && t[0] == '"') return t[1..].IndexOf('"') is >= 0 and var close ? t.Slice(1, close).ToString() : t[1..].ToString();
        int end = t.IndexOfAny(" \t\r\n");
        return (end < 0 ? t : t[..end]).ToString();
    }

    /// <summary>The words of a command line as Windows gives them to a program: a blank inside quotation marks does not end a word, \" is a quotation mark. There are no comments and no operators.</summary>
    public static List<Word> Line(string t)
    {
        var words = new List<Word>();
        for (int i = 0; i < t.Length;)
        {
            if (char.IsWhiteSpace(t[i])) { i++; continue; }
            int from = i;
            bool quoted = false, any = false;
            var value = new StringBuilder();
            for (; i < t.Length && (quoted || !char.IsWhiteSpace(t[i])); i++)
            {
                if (t[i] == '\\' && i + 1 < t.Length && t[i + 1] == '"') { value.Append('"'); i++; }
                else if (t[i] == '"') { quoted = !quoted; any = true; }
                else value.Append(t[i]);
            }
            var v = value.ToString();
            words.Add(new Word { From = from, To = i, Raw = t[from..i], Value = v, Literal = any && t[from] == '"', Texts = any ? [v] : null });
        }
        return words;
    }

    /// <summary>A text cmd runs (after „cmd /c”, or a .bat): split at &amp;, | and new lines; ^ takes the meaning of the next sign away.</summary>
    public static List<Statement> Cmd(string text)
    {
        // cmd /c "a & b": the first and the last quotation mark are taken off
        var t = text.Trim();
        if (t.Length > 1 && t[0] == '"') t = t.LastIndexOf('"') is > 0 and var last ? t[1..last] + t[(last + 1)..] : t[1..];

        var done = new List<Statement>();
        // the statements that stand in no closed bracket yet; a bracket takes its own out, so that brackets in brackets hold each statement once and not once for each of them
        var loose = new List<Statement>();
        var now = new Statement(t);
        Statement? before = null;
        var groups = new Stack<int>();
        int closed = -1;
        var value = new StringBuilder();
        List<string>? texts = null;
        int from = -1, quote = -1;
        bool toFile = false;

        void EndWord(int at)
        {
            if (from < 0) return;
            var w = new Word { From = from, To = at, Raw = t[from..at], Value = value.ToString(), Texts = texts, Literal = texts is { Count: 1 } && t[from] == '"' && t[at - 1] == '"' && at - from == texts[0].Length + 2 };
            if (toFile) now.File = w.Value; else now.Words.Add(w);
            toFile = false;
            from = -1; texts = null;
            value.Clear();
        }
        void End(int at)
        {
            EndWord(at);
            if (closed >= 0 && now.Words.Count == 0)
            {
                now.Group = loose.GetRange(closed, loose.Count - closed);
                loose.RemoveRange(closed, loose.Count - closed);
            }
            closed = -1;
            if (now.Words.Count == 0 && now.Group is null) return;
            now.Before = before;
            before = null;
            done.Add(now);
            loose.Add(now);
            now = new Statement(t);
        }
        for (int i = 0; i < t.Length; i++)
        {
            char c = t[i];
            if (quote >= 0 && c is not ('\n' or '\r'))
            {
                if (c != '"') { value.Append(c); continue; }
                (texts ??= []).Add(t[(quote + 1)..i]);
                quote = -1;
                continue;
            }
            quote = -1;   // a quotation mark that is never closed ends with its line
            if (from < 0 && now.Words.Count == 0 && IsComment(t, i))
            {
                while (i + 1 < t.Length && t[i + 1] is not ('\n' or '\r')) i++;
                continue;
            }
            if (c == '^')
            {
                if (i + 1 < t.Length && t[i + 1] is '\r' or '\n') { i += t[i + 1] == '\r' && i + 2 < t.Length && t[i + 2] == '\n' ? 2 : 1; continue; }
                if (from < 0) from = i;
                if (i + 1 < t.Length) value.Append(t[++i]);
            }
            else if (c == '"') { if (from < 0) from = i; quote = i; }
            else if (c is '\n' or '\r') End(i);
            else if (c is '&' or '|')
            {
                if (c == '&' && i > 0 && t[i - 1] == '>') { i++; continue; }   // 2>&1
                End(i);
                bool twice = i + 1 < t.Length && t[i + 1] == c;
                if (twice) i++;
                before = c == '|' && !twice && done.Count > 0 ? done[^1] : null;
            }
            else if (c is '(' or ')')
            {
                EndWord(i);
                if (c == '(')
                {
                    if (OpensBlock(now.Words)) End(i);   // „if exist x (a) else (b)”: a and b are commands of their own
                    if (now.Words.Count == 0) groups.Push(loose.Count);
                    else if (now.Words[^1].Value.Equals("in", StringComparison.OrdinalIgnoreCase)) groups.Push(-1);   // the values of a „for” are no commands: their bracket ends nothing
                }
                else if (groups.Count > 0 && groups.Pop() is >= 0 and var start)
                {
                    End(i);
                    if (start < loose.Count) closed = start;
                }
            }
            else if (c is '>' or '<')
            {
                if (from >= 0 && i - from == 1 && char.IsAsciiDigit(t[from])) { from = -1; value.Clear(); }
                EndWord(i);
                if (c == '>' && i + 1 < t.Length && t[i + 1] == '>') i++;
                toFile = c == '>' && !(i + 1 < t.Length && t[i + 1] == '&');
            }
            else if (char.IsWhiteSpace(c)) EndWord(i);
            else { if (from < 0) from = i; value.Append(c); }
        }
        if (quote >= 0) (texts ??= []).Add(t[(quote + 1)..]);
        End(t.Length);
        return done;
    }

    /// <summary>A bracket after „if …”, „else” or „for … do” holds commands; the one after „in” holds the values of a „for”.</summary>
    private static bool OpensBlock(List<Word> words) =>
        words.Count > 0 && words[0].Value.TrimStart('@').ToLowerInvariant() is "if" or "else" or "for" && !words[^1].Value.Equals("in", StringComparison.OrdinalIgnoreCase);

    /// <summary>The longest line cmd takes.</summary>
    private const int MaxLine = 8_191;

    /// <summary>The loop whose word „for” ends at <paramref name="i"/>; null when the text is no loop.</summary>
    /// <param name="read">How many signs were read for it.</param>
    public static ForLoop? For(string t, int i, out int read)
    {
        int start = i;
        var loop = For(t, ref i);
        read = i - start;
        return loop;
    }

    private static ForLoop? For(string t, ref int i)
    {
        bool reads = false, back = false;
        char variable = '\0';
        for (int limit = i + MaxLine; ;)
        {
            while (i < t.Length && t[i] is ' ' or '\t') i++;
            int from = i;
            for (bool quoted = false; i < t.Length && (quoted || !char.IsWhiteSpace(t[i]) && t[i] is not ('(' or '&' or '|' or '<' or '>')); i++) if (t[i] == '"') quoted = !quoted;
            var word = t.AsSpan(from, i - from);
            if (word.Length == 0 || i >= t.Length || i > limit) return null;
            if (word.Equals("in", StringComparison.OrdinalIgnoreCase)) break;
            if (word[0] == '%') variable = word[^1];
            else if (word.Equals("/f", StringComparison.OrdinalIgnoreCase)) reads = true;
            else if (word.Contains("usebackq", StringComparison.OrdinalIgnoreCase)) back = true;
        }
        while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
        if (variable == '\0' || i >= t.Length || t[i] != '(') return null;
        int first = i + 1;
        i = Bracket(t, i, false);
        var set = t[first..i].Trim();
        for (i = Math.Min(i + 1, t.Length); i < t.Length && char.IsWhiteSpace(t[i]);) i++;
        if (i + 2 >= t.Length || !t.AsSpan(i, 2).Equals("do", StringComparison.OrdinalIgnoreCase) || char.IsLetterOrDigit(t[i + 2])) return null;
        for (i += 2; i < t.Length && (char.IsWhiteSpace(t[i]) || t[i] == '@');) i++;
        first = i;
        if (i < t.Length && t[i] == '(') { first++; i = Bracket(t, i, true); }
        else while (i < t.Length && (t[i] is not ('\n' or '\r') || t[i - 1] == '^' || t[i] == '\n' && t[i - 1] == '\r' && t[i - 2] == '^')) i++;
        var body = "@" + t[first..i];   // „@” only keeps the reader from taking the first and the last quotation mark off, as it does for „cmd /c "…"”

        if (!reads) return new ForLoop(variable, Items(set), null, body);
        char mark = back ? '`' : '\'';
        if (set.Length > 1 && set[0] == mark) return new ForLoop(variable, [], set.Trim(mark).Replace("^", ""), body);
        // a text in quotation marks: the variable is one of its words
        return set.Length > 1 && set[0] == (back ? '\'' : '"') ? new ForLoop(variable, Items(set.Trim('"', '\'')), null, body) : new ForLoop(variable, [], null, body);
    }

    /// <summary>Where the bracket that opens at <paramref name="i"/> closes, outside quotation marks; the end of the text when it does not.</summary>
    private static int Bracket(string t, int i, bool nested)
    {
        int depth = 0;
        for (bool quoted = false; i < t.Length; i++)
        {
            if (t[i] == '"') quoted = !quoted;
            else if (t[i] is '\n' or '\r') quoted = false;
            else if (quoted) continue;
            else if (t[i] == '^') i++;
            else if (t[i] == '(' && (nested || depth == 0)) depth++;
            else if (t[i] == ')' && --depth == 0) return i;
        }
        return t.Length;
    }

    /// <summary>The values of a „for”: split at blanks, „,”, „;” and „=”, a text in quotation marks is one.</summary>
    private static List<string> Items(string set)
    {
        var items = new List<string>();
        for (int i = 0; i < set.Length; i++)
        {
            int from = i;
            for (bool quoted = false; i < set.Length && (quoted || !char.IsWhiteSpace(set[i]) && set[i] is not (',' or ';' or '=')); i++) if (set[i] == '"') quoted = !quoted;
            if (i > from) items.Add(set[from..i].Trim('"'));
        }
        return items;
    }

    /// <summary>„rem text” (also „@rem”) and „:: text”, to the end of the line. „rem” right before an operator, „rem.” and „rem/” hide nothing: cmd goes on after them.</summary>
    private static bool IsComment(string t, int i)
    {
        if (t[i] == '@') i++;
        if (i + 1 < t.Length && t[i] == ':' && t[i + 1] == ':') return true;
        if (i + 4 > t.Length || !t.AsSpan(i, 3).Equals("rem", StringComparison.OrdinalIgnoreCase) || t[i + 3] is not (' ' or '\t')) return false;
        i += 3;
        while (i < t.Length && t[i] is ' ' or '\t') i++;
        return i < t.Length && t[i] is not ('&' or '|' or '<' or '>' or '\r' or '\n');
    }

    // ---------------------------------------------------------------- PowerShell

    /// <summary>What stands between two brackets while it is read, with the word and the quotation mark that were open when the bracket began.</summary>
    private sealed class Block(char close, bool table)
    {
        public readonly char Close = close;
        /// <summary>„@{ key = value }”.</summary>
        public readonly bool Table = table;
        public readonly List<Statement> Done = [];
        public Statement? Now, Before;
        public bool Called, ToFile, Here;
        public readonly StringBuilder Value = new();
        public int From = -1, TextFrom;
        public char Quote;
        public List<string>? Texts;
        public bool Glued;
        public List<Statement>? Inner;
    }

    /// <summary>A PowerShell text: split at new lines, ;, |, &amp; and brackets. The commands in brackets, also those of „"… $(…) …"”, are statements of their own, kept with the word they stand in.</summary>
    public static List<Statement> PowerShell(string text)
    {
        // PowerShell takes the typographic quotation marks as plain ones
        var t = text.AsSpan().ContainsAny("\u2018\u2019\u201a\u201b\u201c\u201d\u201e")
            ? text.Replace('\u2018', '\'').Replace('\u2019', '\'').Replace('\u201a', '\'').Replace('\u201b', '\'').Replace('\u201c', '"').Replace('\u201d', '"').Replace('\u201e', '"') : text;
        var open = new Stack<Block>();
        var b = new Block('\0', false);
        open.Push(b);
        bool noCommentEnd = false, noSingle = false, noDouble = false;

        void EndWord(int at)
        {
            if (b.From < 0) return;
            var w = new Word { From = b.From, To = at, Raw = t[b.From..at], Value = b.Value.ToString(), Texts = b.Texts, Inner = b.Inner, Literal = b.Texts is { Count: 1 } && !b.Glued && b.Inner is null };
            b.Now ??= new Statement(t);
            if (b.ToFile) b.Now.File = w.Value; else b.Now.Words.Add(w);
            (b.ToFile, b.From, b.Texts, b.Inner, b.Glued) = (false, -1, null, null, false);
            b.Value.Clear();
        }
        void End(int at)
        {
            EndWord(at);
            if (b.Now is null || b.Now.Words.Count == 0 && b.Now.Targets.Count == 0 && b.Now.File.Length == 0) return;
            b.Now.Before = b.Before;
            b.Now.Called |= b.Called;
            (b.Before, b.Called) = (null, false);
            b.Done.Add(b.Now);
            b.Now = null;
        }
        void Begin(int at) { if (b.From < 0) b.From = at; }
        void Open(int at, char bracket, bool table)
        {
            Begin(at);
            b.Value.Append(bracket);
            b = new Block(bracket == '(' ? ')' : '}', table);
            open.Push(b);
        }
        void Close(int at)
        {
            End(at);
            var inner = open.Pop();
            b = open.Peek();
            (b.Inner ??= []).AddRange(inner.Done);
            b.Value.Append(inner.Close);
        }

        for (int i = 0; i < t.Length; i++)
        {
            char c = t[i], next = i + 1 < t.Length ? t[i + 1] : '\0';
            if (b.Quote != '\0')
            {
                if (b.Quote == '"' && c == '$' && next == '(' && open.Count < MaxBrackets) { b.Glued = true; Open(++i, '(', false); continue; }
                if (b.Here ? c == b.Quote && next == '@' && t[i - 1] is '\n' or '\r' : c == b.Quote && next != b.Quote)
                {
                    (b.Texts ??= []).Add(b.Value.ToString(b.TextFrom, b.Value.Length - b.TextFrom));
                    if (b.Here) i++;
                    (b.Quote, b.Here) = ('\0', false);
                    continue;
                }
                if (!b.Here && (c == b.Quote || c == '`' && b.Quote == '"' && next != '\0')) c = t[++i];   // doubled, or escaped
                b.Value.Append(c);
                continue;
            }
            if (c == '`')
            {
                if (next is '\n' or '\r') { EndWord(i); i += next == '\r' && i + 2 < t.Length && t[i + 2] == '\n' ? 2 : 1; }
                else if (next != '\0') { Begin(i); b.Glued = true; b.Value.Append(t[++i]); }
                continue;
            }
            if (c == '<' && next == '#' && !noCommentEnd)
            {
                int close = t.IndexOf("#>", i + 2, StringComparison.Ordinal);
                if (close >= 0) { EndWord(i); i = close + 1; continue; }
                noCommentEnd = true;   // never closed: not a comment, and not searched again
            }
            if (c == '#' && (b.From < 0 || t[i - 1] is ')' or '}' or ','))
            {
                while (i + 1 < t.Length && t[i + 1] is not ('\n' or '\r')) i++;
                continue;
            }
            if (c is '"' or '\'')
            {
                bool here = i > 0 && t[i - 1] == '@' && b.From == i - 1 && next is '\n' or '\r';
                // a mark that is never closed is an ordinary sign (a text cut at its end), and is not searched again
                bool none = c == '"' ? noDouble : noSingle;
                if (!none && t.IndexOf(c, i + 1) < 0) { none = true; if (c == '"') noDouble = true; else noSingle = true; }
                Begin(i);
                if (none) { b.Glued = true; b.Value.Append(c); continue; }
                if (here) { b.Value.Clear(); b.Here = true; i += next == '\r' && i + 2 < t.Length && t[i + 2] == '\n' ? 2 : 1; b.Glued = false; }
                b.Quote = c;
                b.TextFrom = b.Value.Length;
                continue;
            }
            switch (c)
            {
                case '\n' or '\r':
                    // a line that ends in „,” goes on
                    if (b.From >= 0 && t[i - 1] == ',' || b.From < 0 && b.Now is { Words.Count: > 0 } n && n.Words[^1].Value.EndsWith(',')) EndWord(i);
                    else End(i);
                    break;
                case ';': End(i); b.Before = null; break;
                case '|':
                    End(i);
                    b.Before = next != '|' && b.Done.Count > 0 ? b.Done[^1] : null;
                    if (next == '|') i++;
                    break;
                case '&':
                    if (i > 0 && t[i - 1] == '>') { i++; b.ToFile = false; break; }   // 2>&1
                    var piped = b.Now is null && b.From < 0 ? b.Before : null;   // „… | & x”
                    End(i);
                    b.Before = piped;
                    if (next == '&') i++; else b.Called = true;
                    break;
                case '(' or '{':
                    if (open.Count >= MaxBrackets) { End(i); break; }
                    bool table = c == '{' && b.From >= 0 && b.Value is { Length: 1 } && b.Value[0] == '@';
                    // „try{”, „if(”, „Stop-Service(”: the word before the bracket stands for itself; „.Stop(”, „::Create(”, „$(”, „@(” and „-Name:(” belong to the bracket
                    if (b.From >= 0 && !table && b.Inner is null && b.Texts is null && !Glues(b.Value)) EndWord(i);
                    Open(i, c, table);
                    break;
                case ')' or '}':
                    if (open.Count > 1 && b.Close == c)
                    {
                        Close(i);
                        if (c == '}') EndWord(i + 1);   // „if ($x) { … } Stop-Service y”
                    }
                    else End(i);
                    break;
                case '>':
                    if (b.From >= 0 && i - b.From == 1 && t[b.From] is '*' or (>= '0' and <= '9')) { b.From = -1; b.Value.Clear(); }
                    EndWord(i);
                    if (next == '>') i++;
                    b.ToFile = true;
                    break;
                case '=' when Assigns(b, t):
                    if (b.Value.Length > 0 && b.Value[^1] is '+' or '-' or '*' or '/' or '%' or '?') b.Value.Length--;
                    if (b.From >= 0 && b.Value.Length > 0) EndWord(i); else { b.From = -1; b.Value.Clear(); }
                    if (b.Now is not { Words.Count: > 0 }) break;   // „@{+=1}”: nothing stands before the sign
                    b.Now.Targets.Add(b.Now.Words[^1].Value);
                    b.Now.Words.Clear();
                    break;
                default:
                    if (char.IsWhiteSpace(c)) EndWord(i);
                    else if (c == '.' && b.From < 0 && (char.IsWhiteSpace(next) || next is '{' or '"' or '\'' or '$' or '(') && b.Now is null) b.Called = true;   // „. script”, „.{ … }”
                    else { Begin(i); b.Glued = true; b.Value.Append(c); }
                    break;
            }
        }
        // a bracket or a quotation mark left open: the text was cut
        while (true)
        {
            if (b.Quote != '\0') (b.Texts ??= []).Add(b.Value.ToString(b.TextFrom, b.Value.Length - b.TextFrom));
            if (open.Count == 1) break;
            Close(t.Length);
        }
        End(t.Length);
        return b.Done;
    }

    /// <summary>What a PowerShell text leaves open at its end: Windows cuts a long script anywhere.</summary>
    internal enum Open { Nothing, Line, Comment, Single, Double, SingleHere, DoubleHere }

    /// <summary>What is open at the end of <paramref name="t"/>, when <paramref name="open"/> was open at its start; null when the cut goes through a sign of two characters („&lt;#”, „#&gt;”).</summary>
    public static Open? After(string t, Open open)
    {
        for (int i = 0; i < t.Length; i++)
        {
            char c = t[i], next = i + 1 < t.Length ? t[i + 1] : '\0';
            bool single = c is '\'' or '\u2018' or '\u2019' or '\u201a' or '\u201b', twice = c is '"' or '\u201c' or '\u201d' or '\u201e';
            switch (open)
            {
                case Open.Line: if (c is '\n' or '\r') open = Open.Nothing; break;
                case Open.Comment: if (c == '#' && next == '>') { open = Open.Nothing; i++; } break;
                case Open.Single: if (single) { if (next is '\'') i++; else open = Open.Nothing; } break;
                case Open.Double: if (c == '`') i++; else if (twice) { if (next is '"') i++; else open = Open.Nothing; } break;
                case Open.SingleHere or Open.DoubleHere:
                    if ((open == Open.SingleHere ? single : twice) && next == '@' && i > 0 && t[i - 1] is '\n' or '\r') { open = Open.Nothing; i++; }
                    break;
                default:
                    if (c == '`') i++;
                    else if (c == '<' && next == '#') { open = Open.Comment; i++; }
                    else if (c == '#' && (i == 0 || char.IsWhiteSpace(t[i - 1]) || t[i - 1] is ';' or '(' or ')' or '{' or '}' or ',' or '|' or '&')) open = Open.Line;
                    else if (single || twice)
                    {
                        bool here = i > 0 && t[i - 1] == '@' && next is '\n' or '\r';
                        open = single ? here ? Open.SingleHere : Open.Single : here ? Open.DoubleHere : Open.Double;
                    }
                    break;
            }
        }
        return t.Length > 0 && (open == Open.Comment && t[^1] == '#' || open == Open.Nothing && t[^1] is '<' or '@' or '`') ? null : open;
    }

    private static bool Glues(StringBuilder word)
    {
        for (int i = 0; i < word.Length; i++)
            if (word[i] is '.' or ':' or '$' or '@' or ']' or ')' or ',' or '!') return true;
        return false;
    }

    /// <summary>„$x =”, „[string]$x=”, „$x +=” at the start of a statement, or „key =” in a table.</summary>
    private static bool Assigns(Block b, string t)
    {
        // only the first sign is asked for: a word that is nothing but „=” would be written out again for each of them
        bool Left(char first) => b.Table || first is '$' or '[';
        if (b.Now is null || b.Now.Words.Count == 0) return b.From >= 0 && Left(b.Value.Length > 0 ? b.Value[0] : '\0');
        return (b.From < 0 || b.Value.Length is 1 or 2 && b.Value[^1] is '+' or '-' or '*' or '/' or '%' or '?') && b.Now.Words.Count <= 2 && Left(b.Now.Words[0].Value is { Length: > 0 } w ? w[0] : '\0') && (b.Now.Words.Count == 1 || b.Now.Words[1].Value.StartsWith('$'));
    }
}
