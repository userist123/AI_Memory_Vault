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
    /// <summary>The statements of a bracket of cmd whose output goes together through a pipe or into a file.</summary>
    public List<Statement>? Group;
    public int To => Words.Count == 0 ? 0 : Words[^1].To;
    public string Text => Words.Count == 0 ? "" : Source[Words[0].From..To];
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
        var now = new Statement(t);
        Statement? before = null;
        var groups = new Stack<int>();
        List<Statement>? closed = null;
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
            if (closed is not null && now.Words.Count == 0) now.Group = closed;
            closed = null;
            if (now.Words.Count == 0 && now.Group is null) return;
            now.Before = before;
            before = null;
            done.Add(now);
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
                if (c == '(') { if (now.Words.Count == 0) groups.Push(done.Count); }
                else if (groups.Count > 0)
                {
                    End(i);
                    int start = groups.Pop();
                    if (start < done.Count) closed = done.GetRange(start, done.Count - start);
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
                    b.Now!.Targets.Add(b.Now.Words[^1].Value);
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

    private static bool Glues(StringBuilder word)
    {
        for (int i = 0; i < word.Length; i++)
            if (word[i] is '.' or ':' or '$' or '@' or ']' or ')' or ',' or '!') return true;
        return false;
    }

    /// <summary>„$x =”, „[string]$x=”, „$x +=” at the start of a statement, or „key =” in a table.</summary>
    private static bool Assigns(Block b, string t)
    {
        bool Left(string word) => b.Table || word.StartsWith('$') || word.StartsWith('[');
        if (b.Now is null || b.Now.Words.Count == 0) return b.From >= 0 && Left(b.Value.ToString());
        return (b.From < 0 || b.Value.Length <= 2 && b.Value[^1] is '+' or '-' or '*' or '/' or '%' or '?') && b.Now.Words.Count <= 2 && Left(b.Now.Words[0].Value) && (b.Now.Words.Count == 1 || b.Now.Words[1].Value.StartsWith('$'));
    }
}
