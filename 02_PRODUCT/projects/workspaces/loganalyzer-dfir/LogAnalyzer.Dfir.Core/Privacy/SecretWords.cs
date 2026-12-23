using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// Reads the commands of a text word by word and finds the passwords among them (<see cref="SecretMask"/>). Outside quotation marks <c>&amp; | ; { } ( )</c> end the word and start a
/// new command, glued or not; <c>@</c> only in front of one („@net user …”), because „P@ssw0rd” is one word. A text in quotation marks is one word and is also read on its own,
/// because it can be a command („cmd /c "net user …"”). Every reading moves forward and <see cref="SearchedText"/> counts what is read, so the time is proportional to the text.
/// </summary>
internal sealed class SecretWords(SearchedText searched, int depth)
{
    private const int MaxDepth = 6;
    private string text => searched.Text;
    private List<(int Start, int End)> hide => searched.Hide;

    // ---------------------------------------------------------------- the programs that are known

    /// <summary>Where a program takes a password: glued to the option („-pSecret”) or as the next word („-p Secret”). What is not listed for a known program is not a password.</summary>
    private sealed record Takes(string[] Glued, string[] Apart);

    private static readonly Dictionary<string, Takes> Programs = Table(
        (["net", "net1", "ssh", "scp", "sftp", "nc", "ncat", "netcat", "nmap", "docker", "podman", "netstat", "forfiles", "mkdir", "msiexec", "msbuild", "dotnet", "xcopy", "robocopy",
          "curl", "wget", "plink", "pscp", "psftp", "putty", "kitty", "reg", "setx", "set-itemproperty", "new-itemproperty", "netdom", "werfault", "werfaultsecure"], [], []),
        (["mysql", "mysqldump", "mysqladmin", "mysqlimport", "mysqlshow", "mariadb", "mariadb-dump", "7z", "7za", "7zr", "7zg"], ["p"], []),   // „-p” alone asks for the password
        (["rar", "unrar", "winrar"], ["hp", "p"], []),
        (["sshpass", "psexec", "psexec64", "paexec", "pskill", "pslist", "psservice", "psloggedon", "psinfo", "pspasswd"], ["p"], ["p"]),
        (["sqlcmd", "osql", "isql", "bcp"], ["P"], ["P"]),                                                                                     // „-p” prints the statistics
        (["schtasks", "tasklist", "taskkill", "systeminfo", "driverquery", "gpresult", "getmac", "openfiles", "eventcreate", "waitfor", "wevtutil", "winrs", "winrm", "signtool", "certutil",
          "certreq", "crackmapexec", "netexec", "evil-winrm", "hydra", "xfreerdp", "wfreerdp", "mongo", "mongosh", "mongodump", "mongorestore"], [], ["p", "P"]));

    private static Dictionary<string, Takes> Table(params (string[] Names, string[] Glued, string[] Apart)[] rows)
    {
        var table = new Dictionary<string, Takes>(StringComparer.OrdinalIgnoreCase);
        foreach (var (names, glued, apart) in rows)
            foreach (var name in names) table[name] = new(glued, apart);
        return table;
    }

    /// <summary>Commands whose „-p” is never a password and whose name is also an ordinary word: they count only where a command starts.</summary>
    private static readonly HashSet<string> OnlyFirst = new(StringComparer.OrdinalIgnoreCase)
        { "md", "route", "copy", "del", "erase", "dir", "more", "find", "findstr", "ping", "tar", "cp", "ls", "install", "git", "grep", "sed", "shutdown", "type", "unzip", "zip", "format", "chkdsk", "cipher", "powercfg" };
    private static readonly Takes Nothing = new([], []), Unzip = new(["P"], ["P"]);   // „unzip -p” writes to the screen, „-P” takes the password
    /// <summary>What only starts another command: the word after it still stands where a command starts.</summary>
    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase) { "cmd", "%comspec%", "start", "call", "powershell", "pwsh", "sudo", "bash", "sh", "nohup" };
    /// <summary>What starts a program and takes the words of its command line as one text or as a list: Start-Process net -ArgumentList 'user ana …'.</summary>
    private static readonly HashSet<string> Starters = new(StringComparer.OrdinalIgnoreCase) { "start-process", "saps", "start" };
    /// <summary>Names that are recognised as a command right after an operator glued to a password („…Secret&amp;whoami”).</summary>
    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "whoami", "hostname", "ipconfig", "ifconfig", "sc", "wmic", "bitsadmin", "rundll32", "regsvr32", "mshta", "cscript", "wscript", "netsh", "echo", "move", "ren", "cd", "chdir", "exit", "set", "if", "for", "rem",
        "nslookup", "arp", "query", "quser", "qwinsta", "logoff", "vssadmin", "wbadmin", "bcdedit", "fsutil", "icacls", "cacls", "takeown", "attrib", "sort", "timeout", "sleep", "iex", "iwr", "irm", "gc", "calc", "notepad",
        "explorer", "mstsc", "runas", "at", "tree", "nltest", "dsquery", "dsadd", "dsmod", "klist", "gpupdate", "auditpol", "dism", "java", "python", "python3", "py", "node", "perl", "wsl", "ftp", "tftp", "telnet", "null",
        "nul", "clip", "tee", "pause", "cls", "ver", "vol", "popd", "pushd", "rd", "rmdir", "wusa", "esentutl", "makecab", "expand", "hh", "mmc", "psql", "pg_dump", "pg_restore", "sqlplus", "foreach", "while", "return",
        "try", "catch", "else", "select", "where", "kill", "ps", "cat", "rm", "mv", "cmdkey", "ssh-keygen", "openssl", "tar", "mimikatz", "procdump", "adfind",
    };

    private static readonly Regex LikeCommand = SecretMask.Make(@"^(?:\$\w{1,60}[=.:(\[]|%\w{1,60}%|[a-z]:[\\/]|[a-z][a-z0-9+.-]{1,20}://|[\w.-]{1,60}=|[a-z]{2,20}-[a-z]{3,40}$)|\\|\.[a-z][a-z0-9]{0,4}$");
    private static readonly Regex Port = SecretMask.Make(@"^(?:\d{1,5}(?:[:,-]\d{1,5})*(?:/(?:tcp|udp))?|(?:tcp|udp|icmp|ip)(?:v6)?)$");
    private static readonly Regex Property = SecretMask.Make(@"^[\w.]{1,60}=");
    /// <summary>After „-p” of a program that is not known: a file with one of the usual endings („conf.xml”, „evil.dll,Run”) is what the program works with.</summary>
    private static readonly Regex NamesFile = SecretMask.Make(@"^[\w()+~-][\w.()+~-]{0,120}\.(?:xml|json|ya?ml|ini|cfg|conf|config|toml|properties|txt|log|csv|ps1|psm1|psd1|bat|cmd|vbs|vbe|js|jse|wsf|hta|sct|py|pl|rb|sh|jar|dll|exe|sys|scr|cpl|ocx|msi|msp|inf|reg|pcap|pcapng|evtx|etl|dmp|db|sqlite|sql|zip|7z|rar|cab|iso|img|vhdx?|docx?|xlsx?|pptx?|pdf|rtf|html?|png|jpe?g|csproj|vcxproj|sln|props|targets|cer|crt)(?:,[#@\w]{1,64})?$");
    /// <summary>„net user ana la 12:33”: the sentence says when it was run.</summary>
    private static readonly Regex SaysWhen = SecretMask.Make(@"\G(?:la|pe|din|în)\s{1,3}(?:data\s(?:de\s)?)?\d{1,4}[:.-]\d");
    private static readonly Regex Variable = SecretMask.Make(@"^\w{1,40}%$");
    private static readonly Regex Device = SecretMask.Make(@"^(?:[a-z]:|\*|(?:lpt|com)\d:?)$");
    private static readonly Regex NotAPassword = SecretMask.Make(@"^(?:no|ask|prompt|require|use|change|reset|save|show|keep|clear|allow|disable|enable)[-_]?(?:for[-_]?)?pass");
    /// <summary>domain/name:password@host, as the tools that work from a distance take it.</summary>
    private static readonly Regex AtHost = SecretMask.Make(@"^(?<d>[\w.$-]{1,64}[/\\])?(?<u>[\w.$-]{1,64}):(?![\\/])(?<v>.{1,256})@(?!sha\d{1,3}:)(?:\d{1,3}(?:\.\d{1,3}){3}|[a-z][\w-]{0,62}(?:\.[\w-]{1,63}){0,8})(?::\d{1,5})?(?:[:/]|$)");
    /// <summary>„cont:ana@firma.local” is a label and an account, not a name and a password.</summary>
    private static readonly HashSet<string> Labels = new(StringComparer.OrdinalIgnoreCase)
        { "mailto", "smtp", "sip", "user", "username", "utilizator", "cont", "contul", "account", "login", "from", "to", "cc", "bcc", "mail", "email", "e-mail", "upn", "sender", "recipient", "owner" };

    // ---------------------------------------------------------------- characters

    internal static bool IsQuote(char c) => Closing(c) != '\0';
    private static char Closing(char c) => c switch { '"' => '"', '\'' => '\'', '“' or '„' or '”' => '”', '‘' or '’' => '’', '«' => '»', _ => '\0' };
    private static bool IsOperator(char c) => c is '&' or '|' or ';' or '<' or '>' or '(' or ')' or '{' or '}';
    private static bool IsDash(char c) => c is '-' or '–' or '—' or '―';   // PowerShell takes them all
    private static bool IsLineEnd(char c) => c is '\r' or '\n';
    private bool EscapedOperator(int i, int to) => text[i] == '^' && i + 1 < to && IsOperator(text[i + 1]);

    // ---------------------------------------------------------------- the command that is being read

    private string _program = "", _step = "";
    private Takes? _takes;
    private bool _first = true, _named, _share, _secretName, _starts;
    private (int Start, int End)? _data;   // the /d of a „reg add” whose /v has not come yet
    private int? _list;                    // the -ArgumentList of a Start-Process whose program has not come yet
    private int _open;

    private void NewCommand()
    {
        (_program, _step, _takes, _first) = ("", "", null, true);
        (_named, _share, _secretName, _data, _starts, _list) = (false, false, false, null, false, null);
    }

    /// <summary>Reads the arguments of a program that stands somewhere else.</summary>
    public void ReadAfter(string program, int from, int to)
    {
        var name = ProgramName(program.Trim());
        if (!Begins(name)) _first = Launchers.Contains(name);
        Read(from, to);
    }

    public void Read(int i, int to)
    {
        while (i < to)
        {
            char c = text[i];
            if (IsLineEnd(c)) { NewCommand(); i++; }
            else if (char.IsWhiteSpace(c)) i++;
            else if (c is '^' or '`' && i + 1 < to && IsLineEnd(text[i + 1])) i += i + 2 < to && text[i + 1] == '\r' && text[i + 2] == '\n' ? 3 : 2;   // the command goes on on the next line
            else if (IsOperator(c)) i = Operator(i, to);
            else if (EscapedOperator(i, to)) i = Operator(i + 1, to);
            else i = ReadWord(i, to);
        }
    }

    private int Operator(int i, int to)
    {
        char c = text[i++];
        if (c is '<' or '>')
        {
            // a file or a stream; the command goes on after it
            while (i < to && text[i] is '<' or '>') i++;
            if (i < to && text[i] == '&') { i++; while (i < to && char.IsAsciiDigit(text[i])) i++; return i; }
            while (i < to && text[i] is ' ' or '\t') i++;
            return i < to && !IsLineEnd(text[i]) && !IsOperator(text[i]) ? Math.Max(i + 1, WordEnd(i, to)) : i;
        }
        if (c is '(' or '{') _open++;
        else if (c is ')' or '}' && _open > 0) _open--;
        NewCommand();
        return i;
    }

    /// <summary>The end of a word: a space or an operator outside quotation marks. A quotation never goes past its line; an apostrophe opens one only at the start of a value.</summary>
    private int WordEnd(int i, int to)
    {
        int start = i;
        for (; i < to; i++)
        {
            char c = text[i];
            if (IsLineEnd(c)) break;
            if (c == '^' && i + 1 < to && !IsLineEnd(text[i + 1])) { if (IsOperator(text[i + 1])) break; i++; continue; }
            if (c is '"' or '“' or '„' or '«' || c is '\'' or '‘' && (i == start || text[i - 1] is '=' or ':' or ','))
            {
                i = searched.Closing(i + 1, to, Closing(c));
                if (i >= to || text[i] != Closing(c)) break;        // never closed: up to the end of the line
            }
            else if (char.IsWhiteSpace(c) || IsOperator(c)) break;
        }
        i = Math.Min(i, to);
        searched.Count(i - start);
        return i;
    }

    private int ReadWord(int i, int to)
    {
        if (char.IsAsciiDigit(text[i]) && i + 1 < to && text[i + 1] is '<' or '>') return i + 1;   // 2>nul
        int content = i;
        while (content < to && (IsQuote(text[content]) || text[content] is '\\' or '`' && content + 1 < to && IsQuote(text[content + 1]))) content++;
        bool option = content < to && (IsDash(text[content]) || text[content] == '/');

        if (!option && content < to && ExpectsPassword(i, to)) { _step = "done"; _secretName = false; return HideValue(i, to); }

        // cmd /c ""C:\a b\x.exe" …": the outer quotation marks end with the last ones of the line
        if (i + 2 < to && text[i] == '"' && text[i + 1] == '"' && text[i + 2] != '"' && !char.IsWhiteSpace(text[i + 2]) && !IsOperator(text[i + 2]) && depth < MaxDepth)
        {
            int line = i; while (line < to && !IsLineEnd(text[line])) line++;
            searched.Count(line - i);
            int last = text.LastIndexOf('"', line - 1, line - i);
            if (last > i + 1) { new SecretWords(searched, depth + 1).Read(i + 1, last); return last + 1; }
        }

        int end = WordEnd(i, to);
        if (end == i) return i + 1;
        bool adopted = ReadInside(i, end);
        if (option) return Option(i, content, end, to);
        if (adopted) return end;

        var word = text[i..end];
        var name = ProgramName(word);
        // Start-Process net 'user ana …': the program comes first, its words after it
        if (_starts && _takes is not null && IsQuote(word[0]) && word.Any(char.IsWhiteSpace)) return Math.Max(end, ReadList(i, to));
        if (_first && Starters.Contains(name)) _starts = true;
        if (Begins(name)) { if (_list is { } list) { _list = null; ReadList(list, to); } }
        else
        {
            if (!Launchers.Contains(name) && !Starters.Contains(name)) _first = false;
            if (word[0] is '→' or '·' or '…' or '–' or '—') NewCommand();   // a sentence goes on around the command
            else Argument(word);
        }
        if (word.Contains('@') && word.Contains(':')) CredentialsAtHost(i, end, to);
        return end;
    }

    /// <summary>The word is a program that is known: from here on the command is its own.</summary>
    private bool Begins(string name)
    {
        var (starts, list) = (_starts, _list);
        if (Programs.TryGetValue(name, out var takes)) { NewCommand(); (_program, _takes, _first) = (name, takes, false); }
        else if (_first && OnlyFirst.Contains(name)) (_program, _takes, _first) = (name, name.EndsWith("zip", StringComparison.OrdinalIgnoreCase) ? Unzip : Nothing, false);
        else return false;
        (_starts, _list) = (starts, list);
        return true;
    }

    /// <summary>-ArgumentList 'user ana …' or 'user', 'ana', …: every text of the list goes on with the same command. Returns where the list ends.</summary>
    private int ReadList(int i, int to)
    {
        if (depth >= MaxDepth) return i;
        var inside = new SecretWords(searched, depth + 1) { _program = _program, _takes = _takes, _first = false };
        while (true)
        {
            while (i < to && (text[i] is '@' or '(' or ',' || char.IsWhiteSpace(text[i]) && !IsLineEnd(text[i]))) i++;
            if (i >= to || IsLineEnd(text[i]) || IsOperator(text[i])) return i;
            char close = Closing(text[i]);
            int end;
            if (close == '\0') { end = i; while (end < to && text[end] != ',' && !char.IsWhiteSpace(text[end]) && !IsOperator(text[end])) end++; inside.Read(i, end); }
            else
            {
                end = searched.Closing(i + 1, to, close);
                while (end + 1 < to && text[end] == close && text[end + 1] == close) end = searched.Closing(end + 2, to, close);   // '' is a mark inside the text
                inside.Read(i + 1, end);
                if (end < to && text[end] == close) end++;
            }
            i = end;
            while (end < to && text[end] is ' ' or '\t') end++;
            if (end >= to || text[end] != ',') return i;
            i = end;
        }
    }

    /// <summary>
    /// A text in quotation marks can be a command. When the word goes on after the marks („"powershell \"net user …\""”) the command does too, and its state is kept: true.
    /// </summary>
    private bool ReadInside(int i, int end)
    {
        if (depth >= MaxDepth) return false;
        int quote = i;
        while (quote < end && !(text[quote] is '"' or '\'' or '“' or '„' or '‘' or '«')) quote++;
        if (quote >= end) return false;
        bool worth = false;
        for (int k = quote + 1; k < end && !worth; k++) { searched.Count(1); worth = char.IsWhiteSpace(text[k]) || IsOperator(text[k]); }
        if (!worth) return false;
        bool closed = end - 1 > quote && text[end - 1] == Closing(text[quote]);
        int inner = closed ? end - 1 : end;
        if (closed && quote > i && text[quote - 1] is '\\' or '`' && text[inner - 1] == text[quote - 1]) inner--;
        var inside = new SecretWords(searched, depth + 1);
        inside.Read(quote + 1, inner);
        if (closed || inside._program.Length == 0) return false;
        (_program, _step, _takes, _first) = (inside._program, inside._step, inside._takes, false);
        (_named, _share, _secretName, _data) = (inside._named, inside._share, inside._secretName, inside._data);
        return true;
    }

    private static string Plain(string word) => word.AsSpan().IndexOfAny("\"'^`“”„‘’«»") < 0 ? word : string.Concat(word.Where(c => c is not ('^' or '`') && !IsQuote(c) && c != '»'));

    private static string ProgramName(string word)
    {
        var name = Plain(word).TrimStart('@');
        name = name[(name.LastIndexOfAny(['\\', '/', '=']) + 1)..];   // „CommandLine=net user …”, as a rule quotes what it matched
        foreach (var extension in new[] { ".exe", ".com", ".cmd", ".bat", ".py", ".ps1" })
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return name[..^extension.Length];
        return name;
    }

    private bool Is(string program) => _program.Equals(program, StringComparison.OrdinalIgnoreCase);
    private bool IsNet => Is("net") || Is("net1");
    private bool WritesValues => Is("setx") || Is("set-itemproperty") || Is("new-itemproperty");

    /// <summary>net user NAME PASSWORD;  net use [DEVICE] \\server\folder PASSWORD;  setx PGPASSWORD PASSWORD</summary>
    private bool ExpectsPassword(int i, int to)
    {
        if (WritesValues) return _secretName;
        if (!IsNet) return false;
        if (text[i] is '→' or '·' or '…' or '–' or '—') return false;   // a sentence goes on around the command
        if (_step == "user" && _named)
        {
            if (SaysWhen.Match(text, i, Math.Min(40, to - i)).Success) { _step = "done"; return false; }
            return text[i] != '*';
        }
        if (_step != "use" || !_share) return false;
        var plain = Plain(text[i..WordEnd(i, Math.Min(to, i + 300))]);          // enough for a device and for the start of an address
        return !Device.IsMatch(plain) && !IsShare(plain);
    }

    /// <summary>\\server\folder, or the https://… of a folder on the web.</summary>
    private static bool IsShare(string word) => word.StartsWith(@"\\", StringComparison.Ordinal) || word.StartsWith("http", StringComparison.OrdinalIgnoreCase) && word.Contains("://", StringComparison.Ordinal);

    private void Argument(string word)
    {
        var plain = Plain(word);
        if (IsNet)
        {
            if (_step == "") _step = plain.ToLowerInvariant() switch { "user" or "users" => "user", "use" => "use", _ => "done" };
            else if (_step == "user") _named = true;
            else if (_step == "use" && IsShare(plain)) _share = true;
        }
        else if (WritesValues) _secretName = IsSecretName(plain);
        else if ((Is("docker") || Is("podman")) && plain.Equals("login", StringComparison.OrdinalIgnoreCase)) _takes = new([], ["p"]);
    }

    // ---------------------------------------------------------------- options

    internal static bool IsSecretName(string name)
    {
        bool Ends(string s) => name.EndsWith(s, StringComparison.OrdinalIgnoreCase);
        return (Ends("password") || Ends("passwd") || Ends("pwd") || Ends("passphrase") || Ends("parola") || Ends("pass") && !Ends("bypass")
            || name.ToLowerInvariant() is "pw" or "rp" or "passin" or "passout") && !NotAPassword.IsMatch(name);
    }

    private int Option(int i, int content, int end, int to)
    {
        int at = content;
        while (at < end && at - content < 2 && IsDash(text[at])) at++;
        int dashes = at - content;
        if (dashes == 0) at++;                                       // „/”
        int nameEnd = at;
        while (nameEnd < end && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] is '-' or '_' or '.' or '^' or '`')) nameEnd++;
        var raw = text[at..nameEnd];
        var name = raw.Replace("^", "").Replace("`", "");
        // „"-pmy password"”: the value goes up to the closing quotation mark
        int limit = content > i && end - 1 > content && IsQuote(text[end - 1]) ? end - 1 : 0;

        if (dashes == 1 && Is("curl") && raw.Length > 1 && Cluster(at, nameEnd) is var user and > 0) return user < end ? NamePassword(user, to, limit) : NextWord(end, to) is var w and >= 0 ? NamePassword(w, to, 0) : end;
        if (dashes == 1 && _takes is { Glued.Length: > 0 } takes)
            foreach (var glued in takes.Glued)
                if (raw.StartsWith(glued, StringComparison.Ordinal) && at + glued.Length < end - (limit > 0 ? 1 : 0))
                {
                    int value = at + glued.Length;
                    if (text[value] == '-' && value + 1 == end) return end;   // rar „-p-”: do not ask
                    if (limit == 0) return HideValue(value, to);
                    searched.HideText(value, limit);
                    return end;
                }

        bool inline = nameEnd < end && text[nameEnd] is ':' or '=' && nameEnd + 1 < end;
        int start = inline ? nameEnd + 1 : nameEnd < end && limit == 0 ? -1 : NextWord(end, to);
        if (!inline) limit = 0;
        if (start < 0 || !inline && (IsDash(text[start]) || text[start] == '/')) return end;
        var low = name.ToLowerInvariant();
        if (_starts && dashes == 1 && low.Length > 1 && (low == "args" || "argumentlist".StartsWith(low, StringComparison.Ordinal)))
        {
            if (_takes is null) { _list = start; return end; }
            return Math.Max(end, ReadList(start, to));
        }
        // looked at up to a space, or up to the closing mark when it is in quotation marks; how it starts answers every question below but two
        int valueEnd = limit > 0 ? limit : ValueEnd(start, to);
        var shown = Plain(text[start..Math.Min(valueEnd, start + 400)]);
        string Whole() { searched.Count(valueEnd - start); return Plain(text[start..valueEnd]); }

        if (dashes > 0 && low is "u" or "user" or "proxy-user") return NamePassword(start, to, limit) is var after && after > start ? after : end;
        if (low is "e" or "ec" || low.Length > 1 && "encodedcommand".StartsWith(low, StringComparison.Ordinal))
        {
            // the Base64 itself gives the password away
            if (depth <= MaxDepth && shown.Length >= 16 && SecretMask.Decoded(Whole()) is { } script && SecretMask.Find(script, depth + 1).Count > 0) { hide.Add((start, valueEnd)); return valueEnd; }
            return end;
        }
        if (Is("reg") || WritesValues)
        {
            if (low is "v" or "name")
            {
                _secretName = IsSecretName(Whole());
                if (_secretName && _data is { } waiting && !SecretMask.IsFlag(Plain(text[waiting.Start..waiting.End]))) { hide.Add(waiting); _data = null; }
                return Math.Max(valueEnd, end);
            }
            if (low is "d" or "value")
            {
                if (_secretName && !SecretMask.IsFlag(shown)) { _secretName = false; return HideValue(start, to, limit); }
                _data = (start, valueEnd);
                return Math.Max(valueEnd, end);
            }
        }
        if (low == "p")
        {
            if (_takes is not null && !IsNet ? !_takes.Apart.Contains(name) : Port.IsMatch(shown)) return end;   // net has no „-p”: what follows it belongs to something else
            if (Property.IsMatch(shown)) return end;                 // /p:Configuration=Release
            if (_takes is null && NamesFile.IsMatch(shown)) return end;
        }
        else if (!IsSecretName(name) && !(Is("netdom") && low is "pd" or "po" or "pt" or "passwordd" or "passwordo" or "passwordt")) return end;
        if (shown == "*") return end;                                // asks for it
        if (low == "pass" && shown.Length == 1 && char.IsAsciiDigit(shown[0])) return end;        // ffmpeg -pass 1
        if (low == "set-password" && shown.StartsWith('_')) return end;                           // AnyDesk: which profile; the password comes through „|”
        if (SecretMask.IsPathOrAddress(text[start..Math.Min(valueEnd, start + 400)])) return end;
        return HideValue(start, to, limit);
    }

    /// <summary>The end of one value: without quotation marks up to a space, with them up to the closing one and what is glued to it.</summary>
    private int ValueEnd(int start, int to)
    {
        int open = start < to - 1 && text[start] is '\\' or '`' ? start + 1 : start;
        char close = Closing(text[open]);
        if (close == '\0') return BareEnd(text, start, to);
        int end = searched.Closing(open + 1, to, close);
        if (end >= to || text[end] != close) return end;
        while (end < to && text[end] == close) end++;               // „""” and „"""” are marks too
        return end < to && !IsQuote(text[end]) ? Math.Max(end, BareEnd(text, end, to)) : end;
    }

    /// <summary>curl takes several letters after one dash („-sku name:password”): where the value of -u or -U starts (the end of the word when it is the next one); 0 = there is none.</summary>
    private int Cluster(int at, int nameEnd)
    {
        for (; at < nameEnd; at++)
        {
            if (text[at] is 'u' or 'U') return at + 1;
            if (!"#01246aBfgGiIjJklLMnNOpqRsSvVZ".Contains(text[at])) return 0;   // a letter that takes a value itself
        }
        return 0;
    }

    private int NextWord(int i, int to)
    {
        while (i < to && text[i] is ' ' or '\t') i++;
        return i < to && !IsLineEnd(text[i]) && !IsOperator(text[i]) && !char.IsWhiteSpace(text[i]) && !EscapedOperator(i, to) ? i : -1;
    }

    // ---------------------------------------------------------------- values

    private int NamePassword(int at, int to, int limit)
    {
        int from = at;
        while (from < to && (IsQuote(text[from]) || text[from] is '\\' or '`' && from + 1 < to && IsQuote(text[from + 1]))) from++;
        int end = limit > 0 ? limit : from > at ? QuoteEnd(from, to, Closing(text[from - 1])) : BareEnd(text, from, to);
        int colon = end > from ? text.IndexOf(':', from, end - from) : -1;
        // smbclient -U LAB/ana%Parola; „%USERNAME%” is a variable
        if (colon < 0 && end > from && text.IndexOf('%', from, end - from) is var percent && percent > from && percent + 1 < end && !Variable.IsMatch(text[(percent + 1)..end])) colon = percent;
        if (colon <= from || colon + 1 >= end || IsDash(text[from]) || text[from] == '/') return at;
        if (text[colon + 1] == '/' && colon + 2 < end && text[colon + 2] == '/' || colon == from + 1 && text[colon + 1] == '\\') return at;    // an address or a drive
        if (!Is("curl") && text.AsSpan(from, end - from).IndexOfAnyExcept("0123456789:") < 0) return at;                                         // -u 1000:1000
        searched.HideText(colon + 1, end);
        return from > at || limit > 0 ? end : Rest(searched, end, to, _open > 0);
    }

    private int QuoteEnd(int from, int to, char close)
    {
        int k = searched.Closing(from, to, close);
        if (k > from && k < to && text[k - 1] is '\\' or '`') k--;
        return k;
    }

    private void CredentialsAtHost(int i, int end, int to)
    {
        while (i < end && IsQuote(text[i])) i++;
        while (end > i && IsQuote(text[end - 1])) end--;
        var m = AtHost.Match(text[i..end]);
        if (!m.Success || !m.Groups["d"].Success && Labels.Contains(m.Groups["u"].Value)) return;
        var v = m.Groups["v"];
        hide.Add((i + v.Index, i + v.Index + v.Length));
    }

    /// <summary>
    /// Hides the value that starts here and returns where reading goes on. A quoted value ends at its first closing mark, whatever stands before it: cmd does not know „\"”, so what follows
    /// („"x\" &amp; evil.exe”) can be a second command, and it must not disappear behind the mask.
    /// </summary>
    private int HideValue(int at, int to, int limit = 0)
    {
        if (limit > 0) { searched.HideText(at, limit); return limit; }
        int open = at < to - 1 && text[at] is '\\' or '`' ? at + 1 : at;
        char close = Closing(text[open]);
        if (close == '\0')
        {
            int bare = BareEnd(text, at, to);
            if (bare == at) return Math.Max(at + 1, WordEnd(at, to));
            // hidden before (a text passes here again in the outputs): what was left readable after it stays so
            if (text.AsSpan(at, bare - at).StartsWith(SecretMask.Hidden)) return at + SecretMask.Hidden.Length;
            hide.Add((at, bare));
            return Rest(searched, bare, to, _open > 0);
        }
        bool twice = open + 2 < to && text[open + 1] == text[open] && text[open + 2] != text[open] && !char.IsWhiteSpace(text[open + 2]) && !IsOperator(text[open + 2]);
        int from = open + (twice ? 2 : 1), end = searched.Closing(from, to, close);
        if (end >= to || text[end] != close) return HidePieces(searched, at, end);
        if (end == from) return end + 1;                             // an empty password hides nothing, and says something: \\srv\ipc$ ""
        end += twice && end + 1 < to && text[end + 1] == close ? 2 : 1;
        // cmd knows only „"” as a quotation mark, and „""” opens nothing there: between others, what reads as a command after an operator can be one
        if ((close != '"' || twice) && HidePieces(searched, at, end) is var stop && stop < end) return stop;
        int tail = end < to && !IsQuote(text[end]) ? BareEnd(text, end, to) : end;
        if (tail > end && tail < to && text[tail] == close) tail++;
        if (close == '"' && !twice) searched.HideText(at, Math.Max(end, tail));
        else if (tail > end) hide.Add((end, tail));
        return Rest(searched, Math.Max(end, tail), to, _open > 0);
    }

    /// <summary>
    /// Hides a value that can hold operators: a quotation that is never closed (the text was cut, or it is so on purpose), a password in an address. What reads as a command after an
    /// operator is not hidden; returns where it starts, else the end.
    /// </summary>
    internal static int HidePieces(SearchedText searched, int at, int end)
    {
        var text = searched.Text;
        char mark = text[at] is '\\' or '`' && at + 1 < end ? text[at + 1] : text[at];
        bool literal = mark is '\'' or '‘';                          // PowerShell runs nothing between apostrophes
        for (int from = at; ;)
        {
            int k = from;
            while (k < end && !(text[k] is '&' or '|' or ';')) k++;
            int stop = k;
            while (stop > from && char.IsWhiteSpace(text[stop - 1])) stop--;
            if (stop > from) { if (literal) searched.Hide.Add((from, stop)); else searched.HideText(from, stop); }
            if (k >= end) return end;
            if (searched.CommandEnd(k, k + 1) == k) return k;
            for (from = k; from < end && (text[from] is '&' or '|' or ';' || char.IsWhiteSpace(text[from]));) from++;
            if (from >= end || ReadsAsCommand(text[from..Math.Max(from, BareEnd(text, from, end))])) return k;
        }
    }

    /// <summary>The end of a value without quotation marks; the marks that close a quotation around it are not a part of it.</summary>
    private static int BareEnd(string text, int at, int to)
    {
        int end = at;
        while (end < to && !char.IsWhiteSpace(text[end]) && !IsOperator(text[end]) && !(text[end] == '^' && end + 1 < to && IsOperator(text[end + 1])) && text[end] is not ('”' or '»')) end++;
        while (end > at && (IsQuote(text[end - 1]) || text[end - 1] is '\\' or '`' && end < to && IsQuote(text[end]))) end--;
        return end;
    }

    /// <summary>
    /// What is glued to a password after an operator is the next command, or the rest of the password (PowerShell passes „Par&amp;ola” on without its quotation marks). What reads as a
    /// command stays readable; anything else is hidden too, and the operator between the two masks shows that there was something more.
    /// </summary>
    internal static int Rest(SearchedText searched, int at, int to, bool inBlock)
    {
        var (text, hide) = (searched.Text, searched.Hide);
        while (at < to && (IsOperator(text[at]) || text[at] == '^'))
        {
            if (searched.CommandEnd(at, at + 1) == at) return at;    // cmd runs what follows, whatever it is
            if (inBlock && text[at] is ')' or '}') return at;        // it closes the block the command stands in
            int next = at;
            while (next < to && (IsOperator(text[next]) || text[next] == '^')) next++;
            if (next == to || char.IsWhiteSpace(text[next])) return at;
            if (next - at > 1 && text[next - 1] is '&' or '|' && (text[next - 2] == text[next - 1] || text[next - 2] == '>')) return at;   // &&, ||, >&1
            int end = BareEnd(text, next, to);
            if (end == next || ReadsAsCommand(text[next..end])) return at;
            hide.Add((next, end));
            at = end;
        }
        return at;
    }

    /// <summary>What starts here reads as a command, also after the call sign of PowerShell and a quotation mark: „&amp; "C:\x\evil.exe"”.</summary>
    internal static bool StartsCommand(string text, int at, int to)
    {
        while (at < to && (char.IsWhiteSpace(text[at]) || text[at] == '&' || IsQuote(text[at]))) at++;
        int end = BareEnd(text, at, to);
        return end > at && ReadsAsCommand(text[at..end]);
    }

    private static bool ReadsAsCommand(string piece)
    {
        piece = Plain(piece).TrimStart('@');
        if (piece.Length == 0 || LikeCommand.IsMatch(piece)) return true;
        return Programs.ContainsKey(piece) || Commands.Contains(piece) || OnlyFirst.Contains(piece) || Launchers.Contains(piece);
    }
}
