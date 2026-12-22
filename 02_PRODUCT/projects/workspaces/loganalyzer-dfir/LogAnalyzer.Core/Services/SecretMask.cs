using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// Hides the passwords in a command line or a script before it is shown, and nothing else: addresses, paths and switches stay readable.
    /// The forms of a script are regular expressions with bounded or non-overlapping repetitions; the options of a command line are read word by word, so that
    /// what a word means is decided by the program of its command. Both take a time proportional to the text, which is written by whoever ran the command.
    /// </summary>
    internal static class SecretMask
    {
        private const string Hidden = "•••";
        private const string Quoted = @"(?:'[^']*'|""[^""]*"")";

        private static Regex Make(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // what is kept is group 1; what follows it is hidden
        private static readonly Regex[] Forms =
        {
            Make(@"(://[^/\s:@]+:)[^/\s]+(?=@)"),                                                          // https://name:password@…
            Make(@"(;[ \t]{0,8}(?:password|pwd)[ \t]{0,8}=[ \t]{0,8})(?![$(\s""'•])[^;""'\r\n]+"),          // a connection string: the value can have spaces
            Make(@"((?<![$\w-])(?:password|passwd|pwd|parola)[ \t]{0,8}=[ \t]{0,8})(?:" + Quoted + @"|(?![$(\s""'•]|Read-Host|Get-Credential)[^\s;&|""']+)"),
            Make(@"(\$[\w.:]{0,60}?(?:password|passwd|pwd|parola)\w{0,30}\s{0,8}=\s{0,8})" + Quoted),      // $password = '…', $c.Password = "…"
            Make(@"(\.(?:password|pwd)\s{0,8}=\s{0,8})" + Quoted),
            Make(@"(ConvertTo-SecureString\s+(?:-(?:AsPlainText|Force|String)\s+)*)" + Quoted),
            Make(@"(ConvertTo-SecureString\s{1,8}(?:-(?:AsPlainText|Force|String)\s{1,8}){0,4})(?![-$(\s'""•])[^\s;|&)'""]+"),
            Make(@"()(?:'[^'\r\n]*'|""[^""\r\n]*"")(?=\s*\|\s*ConvertTo-SecureString\b)"),
        };

        // „$p = '…'” is a password only next to something that takes one
        private static readonly Regex CredentialNearby = Make(@"SecureString|Credential|-Password\b|\bnet1?(?:\.exe)?\s{1,8}use\b");
        private static readonly Regex UsedAsSecret = Make(@"(?:ConvertTo-SecureString\s{1,8}(?:-\w{1,20}\s{1,8}){0,4}|(?:PSCredential|NetworkCredential)[^\r\n$]{0,40}\$\w{1,40}\s{0,8},\s{0,8})\$(\w{1,40})");
        private static readonly Regex Assigned = Make(@"(\$(\w{1,40})\s{0,8}=\s{0,8})" + Quoted);
        private static readonly string[] SecretVariables = ["p", "pw", "pass", "secret", "sec", "pp", "cred"];

        public static string Apply(string text) => Apply(text, 0);

        private static string Apply(string text, int depth)
        {
            foreach (var form in Forms) text = form.Replace(text, "$1" + Hidden);
            if (CredentialNearby.IsMatch(text))
            {
                var names = new HashSet<string>(SecretVariables, StringComparer.OrdinalIgnoreCase);
                foreach (Match used in UsedAsSecret.Matches(text)) names.Add(used.Groups[1].Value);
                text = Assigned.Replace(text, m => names.Contains(m.Groups[2].Value) ? m.Groups[1].Value + Hidden : m.Value);
            }
            var hide = new List<(int Start, int End)>();
            Scan(text, 0, text.Length, depth, hide);
            if (hide.Count == 0) return text;
            var shown = new System.Text.StringBuilder(text.Length);
            int at = 0;
            foreach (var (start, end) in hide.OrderBy(h => h.Start))
            {
                if (start < at) continue;
                shown.Append(text, at, start - at).Append(Hidden);
                at = end;
            }
            return shown.Append(text, at, text.Length - at).ToString();
        }

        // ---------------------------------------------------------------- command lines, word by word

        private readonly record struct Word(int Start, int End, bool NewLine);

        /// <summary>A space ends a word outside quotation marks; a quotation never goes past the end of its line. An apostrophe opens one only at the start of a word.</summary>
        private static List<Word> Words(string text, int from, int to)
        {
            var words = new List<Word>();
            bool newLine = true;
            for (int i = from; i < to;)
            {
                if (char.IsWhiteSpace(text[i])) { newLine |= text[i] is '\r' or '\n'; i++; continue; }
                int start = i;
                char quote = '\0';
                for (; i < to; i++)
                {
                    char c = text[i];
                    if (c is '\r' or '\n') break;
                    if (quote != '\0') { if (c == quote) quote = '\0'; }
                    else if (c == '"' || c == '\'' && (i == start || text[i - 1] is '=' or ':')) quote = c;
                    else if (char.IsWhiteSpace(c)) break;
                }
                words.Add(new Word(start, i, newLine));
                newLine = false;
            }
            return words;
        }

        private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
        {
            "net", "net1", "mysql", "mysqldump", "mysqladmin", "mariadb", "mariadb-dump", "sshpass", "7z", "7za", "7zr", "rar", "unrar", "curl", "wget",
            "psexec", "psexec64", "plink", "pscp", "sqlcmd", "ssh", "scp", "sftp", "nc", "ncat", "nmap", "docker", "netstat", "forfiles", "mkdir", "msiexec", "msbuild", "dotnet",
        };

        /// <summary>Programs whose „-p” is a password written without a space.</summary>
        private static readonly string[] Attached = ["mysql", "mysqldump", "mysqladmin", "mariadb", "mariadb-dump", "sshpass", "7z", "7za", "7zr", "rar", "unrar"];
        /// <summary>Programs whose „-p” is never a password.</summary>
        private static readonly string[] NeverSecret = ["forfiles", "mkdir", "msiexec", "msbuild", "dotnet"];
        /// <summary>Programs whose „-p” is a port or a protocol.</summary>
        private static readonly string[] PortPrograms = ["ssh", "scp", "sftp", "nc", "ncat", "nmap", "docker", "netstat"];

        private static readonly Regex NotAValue = Make(@"^(?:\d?[<>]|[|&;)}(])");
        private static readonly Regex PathOrAddress = Make(@"^[""']?(?:[a-z][a-z0-9+.-]{1,20}://|\\\\|[a-z]:\\|\.{1,2}\\|%\w{1,40}%)");
        private static readonly Regex Port = Make(@"^(?:\d[\d,:-]*(?:/(?:tcp|udp))?|tcp|udp)$");
        private static readonly Regex Device = Make(@"^(?:[a-z]:|\*|(?:lpt|com)\d:?)$");

        private static bool In(string[] list, string program) => list.Contains(program, StringComparer.OrdinalIgnoreCase);

        private static string ProgramName(string word)
        {
            var name = word.Trim('"', '\'', '&', '(', ')');
            name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
            foreach (var extension in new[] { ".exe", ".com", ".cmd", ".bat" })
                if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return name[..^extension.Length];
            return name;
        }

        private static bool IsSecretOption(string name) =>
            name.ToLowerInvariant() is "p" or "pw" or "pass" or "rp" or "parola"
            || name.EndsWith("password", StringComparison.OrdinalIgnoreCase) || name.EndsWith("passwd", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("pwd", StringComparison.OrdinalIgnoreCase) || name.EndsWith("passphrase", StringComparison.OrdinalIgnoreCase);

        private static void Scan(string text, int from, int to, int depth, List<(int, int)> hide)
        {
            var words = Words(text, from, to);
            string program = "", net = "";
            bool named = false, share = false;
            for (int i = 0; i < words.Count; i++)
            {
                var (start, end, newLine) = words[i];
                if (newLine) (program, net) = ("", "");
                var word = text[start..end];
                if (word is "&" or "&&" or "|" or "||" or ";") { (program, net) = ("", ""); continue; }

                // a command in quotation marks („cmd /c "net user …"”, „cmd /c ""C:\a b\x.exe" -p …"”) is also read on its own
                if (depth < 3 && word.IndexOfAny(['"', '\'']) is >= 0 and var quoted && word.AsSpan().ContainsAny(' ', '\t'))
                {
                    int inner = word[^1] is '"' or '\'' ? end - 1 : end;
                    int first = start + quoted;
                    while (first < inner && text[first] is '"' or '\'') first++;
                    Scan(text, first, inner, depth + 1, hide);
                }

                var candidate = ProgramName(word);
                if (Programs.Contains(candidate)) (program, net) = (candidate, "");
                else if (program.Equals("net", StringComparison.OrdinalIgnoreCase) || program.Equals("net1", StringComparison.OrdinalIgnoreCase))
                    NetWord(word, start, end);

                if (word.Length > 1 && word[0] is '-' or '/') Option(word, i);
                if (word.EndsWith(';')) (program, net) = ("", "");
            }

            // net user NAME PASSWORD;  net use [DEVICE] \\server\folder PASSWORD
            void NetWord(string word, int start, int end)
            {
                if (word[0] == '/') return;
                if (NotAValue.IsMatch(word) || word[0] == '-') { net = ""; return; }
                var plain = word.Trim('"', '\'');
                switch (net)
                {
                    case "":
                        net = plain.Equals("user", StringComparison.OrdinalIgnoreCase) ? "user" : plain.Equals("use", StringComparison.OrdinalIgnoreCase) ? "use" : "none";
                        named = share = false;
                        break;
                    case "user":
                        if (!named) named = true;
                        else { if (plain != "*") hide.Add((start, end)); net = "none"; }
                        break;
                    case "use":
                        if (plain.StartsWith(@"\\", StringComparison.Ordinal)) share = true;
                        else if (share && !Device.IsMatch(plain)) { hide.Add((start, end)); net = "none"; }
                        break;
                }
            }

            void Option(string word, int i)
            {
                int dashes = word.StartsWith("--", StringComparison.Ordinal) ? 2 : 1;
                int separator = word.AsSpan().IndexOfAny(':', '=');
                var name = separator < 0 ? word[dashes..] : separator > dashes ? word[dashes..separator] : "";
                var (start, end, _) = words[i];
                int valueStart = separator >= 0 && separator + 1 < word.Length ? start + separator + 1 : -1, valueEnd = end;
                bool inline = valueStart >= 0;
                if (!inline && i + 1 < words.Count && !words[i + 1].NewLine) (valueStart, valueEnd) = (words[i + 1].Start, words[i + 1].End);

                // -pPassword
                if (dashes == 1 && word.Length > 2 && word.StartsWith("-p", StringComparison.Ordinal) && In(Attached, program)) { hide.Add((start + 2, end)); return; }
                // -uNAME:PASSWORD
                if (dashes == 1 && word.Length > 2 && word.StartsWith("-u", StringComparison.Ordinal) && program.Equals("curl", StringComparison.OrdinalIgnoreCase)) { UserPassword(start + 2, end); return; }
                if (valueStart < 0) return;
                var value = text[valueStart..valueEnd];

                // -u NAME:PASSWORD; „-u -i:http://…” (regsvr32) has no user name after -u
                if (word[0] == '-' && name.ToLowerInvariant() is "u" or "user" or "proxy-user") { UserPassword(valueStart, valueEnd); return; }

                if (name.Length > 0 && (name.ToLowerInvariant() is "e" or "ec" || name.Length > 1 && "encodedcommand".StartsWith(name, StringComparison.OrdinalIgnoreCase)))
                {
                    // the Base64 itself gives the password away
                    if (depth == 0 && value.Trim('"', '\'') is { Length: >= 16 } encoded && EventRules.Decoded(encoded) is { } script && Apply(script, 1) != script) hide.Add((valueStart, valueEnd));
                    return;
                }

                if (!IsSecretOption(name)) return;
                if (!inline && (value[0] is '-' or '/' || NotAValue.IsMatch(value))) return;
                if (name.Equals("p", StringComparison.OrdinalIgnoreCase))
                {
                    if (PathOrAddress.IsMatch(value) || In(NeverSecret, program) || In(PortPrograms, program) && Port.IsMatch(value)) return;
                    if (name == "P" && program.StartsWith("mysql", StringComparison.OrdinalIgnoreCase)) return;   // the port
                }
                hide.Add((valueStart, valueEnd));
            }

            void UserPassword(int start, int end)
            {
                var value = text[start..end].Trim('"', '\'');
                int colon = value.IndexOf(':');
                if (colon <= 0 || value[0] is '-' or '/') return;
                var password = value.AsSpan(colon + 1);
                if (password.IsEmpty || password.StartsWith("//") || colon == 1 && password[0] == '\\') return;   // an address or a drive
                int at = text.IndexOf(':', start, end - start) + 1;
                hide.Add((at, text[end - 1] is '"' or '\'' ? end - 1 : end));
            }
        }
    }
}
