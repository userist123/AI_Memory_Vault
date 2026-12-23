using System.Text;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>What the command does with the files: puts them in an archive, copies them, moves them; deletes them, or deletes them so that they cannot be recovered (<see cref="CopyCommands.ReadDeletions"/>).</summary>
public enum CopyKind { Pack, Copy, Move, Delete, Wipe }

/// <summary>One command that copies, packs or moves files, as it was written: <see cref="Program"/> is the command word, the paths are not resolved (a variable stays a variable).</summary>
public sealed record CopyCommand(CopyKind Kind, string Program, string Source, string Destination)
{
    /// <summary>Drive letter of the destination ("E"), "" when the text does not say it (a variable, a relative path, a network folder).</summary>
    public string DestinationLetter => CopyCommands.Letter(Destination);
    public string SourceLetter => CopyCommands.Letter(Source);
}

/// <summary>
/// Reads the commands that put files somewhere (Compress-Archive, Copy-Item, copy, xcopy, robocopy, 7z, rar, tar, zip, makecab and the move commands) out of a command line, a line of a
/// PowerShell history or transcript, or a script. Only the word in command position counts, so „echo copy …” is no copy; a trial run (robocopy /L, -WhatIf) is none either.
/// <see cref="ReadDeletions"/> reads the commands that delete files the same way (Remove-Item and its short names, del, erase, rmdir, sdelete, cipher /w).
/// Pure text, one pass over at most <see cref="MaxText"/> characters: nothing is run and nothing is looked up on a disk.
/// </summary>
public static class CopyCommands
{
    public const int MaxText = 65_536;

    private readonly record struct Tok(string Text, bool Quoted);

    /// <summary>The words that must be in the text for a command to be there (a cheap test before the reading).</summary>
    private static readonly string[] Words = ["copy", "compress-archive", "move", "cp ", "cpi ", "mv ", "mi ", "7z", "rar", "zip", "tar", "makecab"];

    public static bool MayHold(string? text) => text is { Length: > 3 } && text.Contains(':') && Words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] DeleteWords = ["remove-item", "del ", "erase ", "rd ", "rmdir ", "rm ", "ri ", "sdelete", "cipher", "clear-recyclebin"];

    /// <summary>The same cheap test for a command that deletes; a path without a drive letter („del contract.docx”) counts too.</summary>
    public static bool MayDelete(string? text) => text is { Length: > 3 } && DeleteWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The target of Clear-RecycleBin, which names none.</summary>
    public const string RecycleBin = "Coșul de reciclare";

    public static IReadOnlyList<CopyCommand> Read(string? text) => MayHold(text) ? [.. Read(text, 0).Where(c => !Deletes(c))] : [];

    /// <summary>The commands that delete files: <see cref="CopyCommand.Source"/> is what they delete, there is no destination. A trial run (-WhatIf), a stream of a file (-Stream) and a registry key are none.</summary>
    public static IReadOnlyList<CopyCommand> ReadDeletions(string? text) => MayDelete(text) ? [.. Read(text, 0).Where(Deletes)] : [];

    private static bool Deletes(CopyCommand c) => c.Kind is CopyKind.Delete or CopyKind.Wipe;

    private static List<CopyCommand> Read(string? text, int depth)
    {
        var o = new List<CopyCommand>();
        if (depth > 2 || !MayHold(text) && !MayDelete(text)) return o;
        string listed = "";   // the folder that the last Get-ChildItem listed: what a „| Remove-Item” after it deletes
        foreach (var statement in Statements(text!.Length > MaxText ? text[..MaxText] : text))
        {
            if (Name(statement[0].Text) is "get-childitem" or "gci" or "dir" or "ls" or "get-item" or "gi") listed = Listed(statement);
            int before = o.Count;
            One(statement, depth, o);
            for (int i = before; i < o.Count; i++)
                if (Deletes(o[i]) && (o[i].Source.Length == 0 || o[i].Source.StartsWith("$_", StringComparison.Ordinal) || o[i].Source.StartsWith("$PSItem", StringComparison.OrdinalIgnoreCase))) o[i] = o[i] with { Source = listed };
        }
        o.RemoveAll(c => Deletes(c) && c.Source.Length == 0);   // what it deletes is not in the text
        return o;
    }

    private static string Listed(List<Tok> t)
    {
        for (int i = 1; i < t.Count; i++)
            if (!IsDash(t[i]) && !IsSlash(t[i])) return t[i].Text;
            else if (t[i].Text.ToLowerInvariant() is "-filter" or "-include" or "-exclude" or "-depth" or "-name" or "-erroraction") i++;
        return "";
    }

    /// <summary>"E:\x" / "\\?\E:\x" -> "E"; "" for anything that does not name a drive.</summary>
    internal static string Letter(string path)
    {
        var p = path.Trim().Trim('"', '\'');
        foreach (var prefix in new[] { "Microsoft.PowerShell.Core\\FileSystem::", "FileSystem::", @"\\?\", @"\\.\" })
            if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) p = p[prefix.Length..];
        return p.Length >= 2 && char.IsAsciiLetter(p[0]) && p[1] == ':' && (p.Length == 2 || p[2] is '\\' or '/' || char.IsLetterOrDigit(p[2]) || p[2] is '%' or '$' or '*' or '.' or '_') ? char.ToUpperInvariant(p[0]).ToString() : "";
    }

    /// <summary>The statements of the text (separated by a new line, ;, |, &amp; or braces outside quotes), each cut into words; comments, here-strings and redirections are left out.</summary>
    private static List<List<Tok>> Statements(string s)
    {
        var all = new List<List<Tok>>();
        var cur = new List<Tok>();
        var w = new StringBuilder();
        bool quoted = false, inWord = false, dropNext = false, joinNext = false;
        int braces = 0;
        void EndWord()
        {
            if (!inWord) return;
            if (joinNext && cur.Count > 0) { cur[^1] = new(cur[^1].Text + w, cur[^1].Quoted); joinNext = false; }
            else if (!dropNext) cur.Add(new(w.ToString(), quoted));
            dropNext = false;
            w.Clear(); quoted = false; inWord = false; braces = 0;
        }
        void EndStatement() { EndWord(); joinNext = false; dropNext = false; if (cur.Count > 0) all.Add(cur); cur = []; }
        int SkipLine(int i) { while (i < s.Length && s[i] != '\n') i++; return i - 1; }
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            char next = i + 1 < s.Length ? s[i + 1] : '\n';
            if (ch == '\r') continue;
            // a here-string is text for something else, never a command
            if (ch == '@' && next is '"' or '\'' && !inWord && (i + 2 >= s.Length || s[i + 2] is '\r' or '\n'))
            {
                int end = s.IndexOf("\n" + next + "@", i + 2, StringComparison.Ordinal);
                inWord = true; quoted = true;
                if (end < 0) break;
                i = end + 2; continue;
            }
            if (ch == '"' || (ch == '\'' && (!inWord || w.Length == 0 || w[^1] is ',' or ' ' or '=' or '(') && s.IndexOf('\'', i + 1) >= 0))
            {
                int end = i + 1;
                while (end < s.Length && s[end] != ch && s[end] != '\n') end++;
                if (!inWord) { inWord = true; quoted = true; }
                w.Append(s, i + 1, Math.Max(0, end - i - 1));
                i = end < s.Length && s[end] == '\n' ? end - 1 : end;
                continue;
            }
            if (ch is '`' or '^' && next is '\r' or '\n' && i + 1 < s.Length) { while (i + 1 < s.Length && s[i + 1] is '\r' or '\n') i++; EndWord(); continue; }
            if (ch is '`' or '^') { if (i + 1 < s.Length) { inWord = true; w.Append(next); i++; } continue; }
            if (ch == '<' && next == '#') { int end = s.IndexOf("#>", i + 2, StringComparison.Ordinal); if (end < 0) break; i = end + 1; continue; }
            if (ch == '#' && !inWord) { i = SkipLine(i); continue; }
            if (ch == '(' && (!inWord || w is { Length: 1 } && w[0] is '$' or '@'))
            {
                // a sub-expression is one word, whatever is in it
                int open = 0, end = i;
                for (; end < s.Length; end++) { if (s[end] == '(') open++; else if (s[end] == ')' && --open == 0) break; }
                inWord = true; w.Append(s, i, Math.Min(end + 1, s.Length) - i); i = end; continue;
            }
            if (ch == '{' && inWord && w.Length > 0 && (w[^1] is '$' or '@' or '\\' || braces > 0)) { braces++; w.Append(ch); continue; }
            if (ch == '}' && braces > 0) { braces--; w.Append(ch); continue; }
            if (ch is '\n' or ';' or '|' or '&' or '{' or '}') { EndStatement(); continue; }
            if (ch is '>' or '<')
            {
                if (inWord && w is { Length: 1 } && (char.IsAsciiDigit(w[0]) || w[0] == '*')) { w.Clear(); inWord = false; quoted = false; }
                EndWord();
                while (i + 1 < s.Length && s[i + 1] == '>') i++;
                if (i + 2 < s.Length && s[i + 1] == '&' && char.IsAsciiDigit(s[i + 2])) i += 2; else dropNext = true;
                continue;
            }
            if (ch == ',')
            {
                // a list is one word: „a.txt, b.txt”
                if (!inWord && cur.Count > 0) { cur[^1] = new(cur[^1].Text + ", ", cur[^1].Quoted); joinNext = true; }
                else if (inWord) { w.Append(", "); }
                while (i + 1 < s.Length && s[i + 1] is ' ' or '\t') i++;
                continue;
            }
            if (char.IsWhiteSpace(ch)) { EndWord(); continue; }
            if (!inWord && cur.Count == 0 && IsRemark(s, i)) { i = SkipLine(i); continue; }
            inWord = true; w.Append(ch);
        }
        EndStatement();
        return all;
    }

    private static bool IsRemark(string s, int i)
    {
        if (s[i] == '@') i++;
        if (i + 1 < s.Length && s[i] == ':' && s[i + 1] == ':') return true;
        return i + 3 < s.Length && string.Compare(s, i, "rem", 0, 3, StringComparison.OrdinalIgnoreCase) == 0 && char.IsWhiteSpace(s[i + 3]);
    }

    private static string Name(string word)
    {
        var n = word.Replace('/', '\\');
        n = n[(n.LastIndexOf('\\') + 1)..].TrimStart('@').ToLowerInvariant();
        foreach (var x in new[] { ".exe", ".com", ".cmd", ".bat" }) if (n.EndsWith(x, StringComparison.Ordinal)) return n[..^x.Length];
        return n;
    }

    /// <summary>A cmd switch: „/E”, „/-Y”, „/MT:16”, „/LOG:C:\x.txt”; never a path that begins with „/”.</summary>
    private static bool IsSlash(Tok t)
    {
        if (t.Quoted || t.Text.Length < 2 || t.Text[0] != '/') return false;
        int k = t.Text[1] is '-' or '+' ? 2 : 1;
        while (k < t.Text.Length && char.IsAsciiLetterOrDigit(t.Text[k])) k++;
        return k == t.Text.Length || t.Text[k] is ':' or '?';
    }
    private static bool IsDash(Tok t) => !t.Quoted && t.Text.Length >= 2 && t.Text[0] == '-' && (char.IsLetter(t.Text[1]) || t.Text[1] == '-');

    private static void One(List<Tok> t, int depth, List<CopyCommand> o)
    {
        int i = 0;
        // words that stand before the command itself
        for (int guard = 0; guard < 8 && i < t.Count; guard++)
        {
            var n = Name(t[i].Text);
            if (n is "call" or "." or "try" or "else" or "finally" or "return") i++;
            else if (t[i].Text.StartsWith('$') && i + 1 < t.Count && t[i + 1].Text == "=") i += 2;
            else if (n == "start") { i++; while (i < t.Count && (t[i].Text.Length == 0 || IsSlash(t[i]))) i++; }
            else if (n == "for" && t.FindIndex(i, x => x.Text.Equals("do", StringComparison.OrdinalIgnoreCase)) is var d and >= 0) i = d + 1;
            else if (n == "if" && i + 1 < t.Count && !t[i + 1].Text.StartsWith('('))
            {
                i++;
                while (i < t.Count && (IsSlash(t[i]) || t[i].Text.Equals("not", StringComparison.OrdinalIgnoreCase))) i++;
                i += i < t.Count && t[i].Text.ToLowerInvariant() is "exist" or "errorlevel" or "defined" ? 2 : 1;
            }
            else break;
        }
        if (i >= t.Count) return;
        var name = Name(t[i].Text);
        var a = t.Skip(i + 1).ToList();
        switch (name)
        {
            case "cmd":
            {
                int k = a.FindIndex(x => x.Text.Length >= 2 && x.Text[0] == '/' && char.ToLowerInvariant(x.Text[1]) is 'c' or 'k' or 'r');
                if (k >= 0) Inner(a[(k + 1)..], a[k].Text.Length > 2 ? a[k].Text[2..] : "", depth, o);
                return;
            }
            case "powershell" or "pwsh":
            {
                int k = a.FindIndex(x => IsDash(x) && "command".StartsWith(x.Text.TrimStart('-').ToLowerInvariant(), StringComparison.Ordinal));
                if (k >= 0) Inner(a[(k + 1)..], "", depth, o);
                else if (!a.Any(IsDash) && a.Count > 0) Inner(a, "", depth, o);
                return;
            }
            case "compress-archive":
                Named(CopyKind.Pack, name, a, ["path", "literalpath"], ["destinationpath"], ["compressionlevel"], o);
                return;
            case "copy-item" or "copy" or "cp" or "cpi":
                Named(CopyKind.Copy, name, a, ["path", "literalpath"], ["destination"], ["filter", "include", "exclude", "credential"], o);
                return;
            case "move-item" or "move" or "mv" or "mi":
                Named(CopyKind.Move, name, a, ["path", "literalpath"], ["destination"], ["filter", "include", "exclude", "credential"], o);
                return;
            case "xcopy" or "robocopy":
            {
                if (a.Any(x => !x.Quoted && x.Text.Equals("/L", StringComparison.OrdinalIgnoreCase))) return;   // it only lists what it would copy
                bool move = name == "robocopy" && a.Any(x => x.Text.ToUpperInvariant() is "/MOV" or "/MOVE");
                var p = a.Where(x => !IsSlash(x) && !IsDash(x)).Select(x => x.Text).ToList();
                if (p.Count >= 2) o.Add(new(move ? CopyKind.Move : CopyKind.Copy, name, p[0], p[1]));
                return;
            }
            case "makecab":
            {
                var p = new List<string>(); string folder = "";
                for (int k = 0; k < a.Count; k++)
                    if (IsSlash(a[k]) || IsDash(a[k])) { var f = char.ToLowerInvariant(a[k].Text[1]); if (f is 'd' or 'f') k++; else if (f == 'l' && k + 1 < a.Count) folder = a[++k].Text; }
                    else p.Add(a[k].Text);
                if (p.Count >= 1 && (p.Count >= 2 || folder.Length > 0)) o.Add(new(CopyKind.Pack, name, p[0], p.Count >= 2 && (folder.Length == 0 || Letter(p[1]).Length > 0) ? p[1] : folder));
                return;
            }
            case "7z" or "7za" or "7zr" or "7zg" or "rar" or "winrar":
            {
                var p = a.Where(x => !IsDash(x) && !IsSlash(x)).Select(x => x.Text).ToList();
                if (p.Count < 2 || p[0].ToLowerInvariant() is not ("a" or "u" or "m" or "mf" or "f")) return;
                o.Add(new(CopyKind.Pack, name, string.Join(", ", p.Skip(2).Take(4)), p[1]));
                return;
            }
            case "zip":
            {
                var p = new List<string>();
                for (int k = 0; k < a.Count; k++) if (IsDash(a[k])) { if (a[k].Text is "-P" or "-b" or "-t" or "-tt" or "-n" or "-x" or "-i") k++; } else p.Add(a[k].Text);
                if (p.Count >= 2) o.Add(new(CopyKind.Pack, name, string.Join(", ", p.Skip(1).Take(4)), p[0]));
                return;
            }
            case "tar" or "bsdtar":
                Tar(name, a, o);
                return;
            case "remove-item" or "ri" or "rm" or "del" or "erase" or "rd" or "rmdir":
                Delete(name, a, o);
                return;
            case "clear-recyclebin":
                if (!a.Any(IsTrial)) o.Add(new(CopyKind.Delete, name, RecycleBin, ""));
                return;
            case "sdelete" or "sdelete64":
            {
                var p = new List<string>();
                for (int k = 0; k < a.Count; k++) if (!IsDash(a[k]) && !IsSlash(a[k])) p.Add(a[k].Text); else if (a[k].Text.ToLowerInvariant() is "-p" or "/p") k++;
                if (p.Count > 0) o.Add(new(CopyKind.Wipe, name, string.Join(", ", p.Take(4)), ""));
                return;
            }
            case "cipher":
            {
                int k = a.FindIndex(x => x.Text.StartsWith("/w", StringComparison.OrdinalIgnoreCase));   // it overwrites what was deleted before, so that it cannot be recovered
                if (k < 0) return;
                var folder = a[k].Text.Length > 3 && a[k].Text[2] == ':' ? a[k].Text[3..] : k + 1 < a.Count ? a[k + 1].Text : "";
                if (folder.Length > 0) o.Add(new(CopyKind.Wipe, name, folder, ""));
                return;
            }
        }
    }

    /// <summary>The command given to cmd /c or powershell -Command: one quoted text, or the rest of the words.</summary>
    private static void Inner(List<Tok> rest, string glued, int depth, List<CopyCommand> o)
    {
        if (glued.Length > 0) rest = [new(glued, false), .. rest];
        if (rest.Count == 0) return;
        if (rest[0].Text.Contains(' ') && (MayHold(rest[0].Text) || MayDelete(rest[0].Text)) || rest[0].Quoted && rest.Count == 1) o.AddRange(Read(rest[0].Text, depth + 1));
        else One(rest, depth + 1, o);
    }

    /// <summary>The parameters every PowerShell command has that take a value of their own.</summary>
    private static readonly string[] CommonWithValue = ["erroraction", "warningaction", "informationaction", "errorvariable", "warningvariable", "informationvariable", "outvariable", "outbuffer", "pipelinevariable"];
    private static readonly string[] CommonAliases = ["ea", "wa", "infa", "ev", "wv", "iv", "ov", "ob", "pv"];

    /// <summary>The commands with a source and a destination, by position or by name (-Path, -Destination; a name may be shortened as PowerShell allows).</summary>
    private static void Named(CopyKind kind, string name, List<Tok> a, string[] sources, string[] destinations, string[] withValue, List<CopyCommand> o)
    {
        string source = "", destination = "";
        var p = new List<string>();
        for (int i = 0; i < a.Count; i++)
        {
            if (IsDash(a[i]))
            {
                var word = a[i].Text[1..];
                int colon = word.IndexOf(':');
                var key = (colon < 0 ? word : word[..colon]).ToLowerInvariant();
                if (key.StartsWith("wh", StringComparison.Ordinal) && "whatif".StartsWith(key, StringComparison.Ordinal) || key == "wi") return;   // a trial run copies nothing
                if (key.StartsWith("to", StringComparison.Ordinal) || key.StartsWith("from", StringComparison.Ordinal)) return;   // -ToSession / -FromSession: between two computers
                bool Is(string[] names) => names.Any(n => n.StartsWith(key, StringComparison.Ordinal));
                bool src = Is(sources), dst = Is(destinations);
                if (!src && !dst && !Is(withValue) && !(key.Length > 1 && (Is(CommonWithValue) || CommonAliases.Contains(key)))) continue;
                var value = colon >= 0 && colon + 1 < word.Length ? word[(colon + 1)..] : i + 1 < a.Count ? a[++i].Text : "";
                if (dst) destination = value; else if (src) source = value;
            }
            else if (!IsSlash(a[i]) && a[i].Text != "+") p.Add(a[i].Text);
        }
        if (destination.Length == 0 && p.Count >= (source.Length == 0 ? 2 : 1)) { destination = p[^1]; p.RemoveAt(p.Count - 1); }
        if (source.Length == 0) source = string.Join(", ", p.Take(4));
        if (destination.Length > 0) o.Add(new(kind, name, source, destination));
    }

    private static bool IsTrial(Tok t) => IsDash(t) && t.Text[1..].ToLowerInvariant() is var key && (key == "wi" || key.Length > 1 && "whatif".StartsWith(key, StringComparison.Ordinal));

    /// <summary>Remove-Item, by position or with -Path / -LiteralPath, and the old del and rmdir with their „/s /q”.</summary>
    private static void Delete(string name, List<Tok> a, List<CopyCommand> o)
    {
        var p = new List<string>();
        for (int i = 0; i < a.Count; i++)
        {
            if (IsTrial(a[i])) return;
            if (IsDash(a[i]))
            {
                var key = a[i].Text[1..].ToLowerInvariant();
                if (key.StartsWith("st", StringComparison.Ordinal) && "stream".StartsWith(key, StringComparison.Ordinal)) return;   // only a stream of the file („Zone.Identifier”) goes
                if (key.Length > 1 && ("filter".StartsWith(key, StringComparison.Ordinal) || "include".StartsWith(key, StringComparison.Ordinal) || "exclude".StartsWith(key, StringComparison.Ordinal) || "credential".StartsWith(key, StringComparison.Ordinal)
                                       || CommonWithValue.Any(n => n.StartsWith(key, StringComparison.Ordinal)) || CommonAliases.Contains(key))) i++;
            }
            else if (!IsSlash(a[i])) p.Add(a[i].Text.Trim());
        }
        o.Add(new(CopyKind.Delete, name, string.Join(", ", p.Take(4)), ""));
    }

    private static void Tar(string name, List<Tok> a, List<CopyCommand> o)
    {
        bool create = false; string archive = ""; var p = new List<string>();
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i].Text;
            if (x.StartsWith("--", StringComparison.Ordinal) && !a[i].Quoted)
            {
                if (x is "--create" or "--append" or "--update") create = true;
                else if (x.StartsWith("--file=", StringComparison.Ordinal)) archive = x[7..];
                else if (x == "--file" && i + 1 < a.Count) archive = a[++i].Text;
                else if (x is "--directory" or "--exclude" && i + 1 < a.Count) i++;
                continue;
            }
            bool letters = !a[i].Quoted && (x.Length > 1 && x[0] == '-' || i == 0 && x.Length > 0 && x.All(char.IsAsciiLetter));
            if (!letters) { p.Add(x); continue; }
            for (int k = x[0] == '-' ? 1 : 0; k < x.Length; k++)
            {
                if (x[k] is 'c' or 'r' or 'u') create = true;
                else if (x[k] == 'f') { if (k + 1 < x.Length && x[0] == '-') archive = x[(k + 1)..]; else if (i + 1 < a.Count) archive = a[++i].Text; break; }
                else if (x[k] is 'C' or 'T' or 'X' or 'b' or 's') { if (k + 1 == x.Length && i + 1 < a.Count) i++; break; }
            }
        }
        if (create && archive.Length > 0) o.Add(new(CopyKind.Pack, name, string.Join(", ", p.Take(4)), archive));
    }
}
