using System.Text;
using LogAnalyzer.Dfir.Analysis;

namespace LogAnalyzer.Dfir.Detection;

public enum ProtectionAct { SwitchOff, ExclusionAdded, ExclusionRemoved, ServiceStopped, FirewallOff }

/// <param name="Parameter">The full name of the Defender parameter; "" for a service or the firewall.</param>
public sealed record ProtectionChange(ProtectionAct Act, string Parameter, IReadOnlyList<string> Values);

/// <summary>
/// What one command asks of the protection of the station (Microsoft Defender, the Windows firewall). The only judge of it: the session rules and the
/// investigation both ask here, so the same command gives the same statement in both.
/// </summary>
public static class ProtectionCommands
{
    private const int MaxNesting = 3;
    /// <summary>How much of one text is read for commands: the text is written by whoever runs it. What is longer is told by <see cref="IsCut"/>.</summary>
    public const int MaxRead = 200_000;
    public static bool IsCut(string text) => text.Length > MaxRead;
    /// <summary>Programs whose arguments only name a command: what follows them in the same statement is not run.</summary>
    private static readonly string[] Mentions = ["echo", "write-host", "write-output", "findstr", "find", "select-string", "help", "man", "get-help"];
    private static readonly string[] Commands = ["set-mppreference", "add-mppreference", "remove-mppreference", "sc", "net", "net1", "stop-service", "set-service", "netsh", "set-netfirewallprofile"];
    private static readonly string[] Shells = ["cmd", "powershell", "pwsh"];

    /// <summary>The name of a command as it is looked up: without folder, extension or the signs that open a block.</summary>
    public static string Name(string word)
    {
        var w = word.Trim().TrimStart('(', '{', '&', '.', '@', '"', '\'').TrimEnd(')', '}', '"', '\'');
        w = w[(w.LastIndexOfAny(['\\', '/']) + 1)..];
        if (w.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) w = w[..^4];
        return w.ToLowerInvariant();
    }

    /// <param name="command">A name as <see cref="Name"/> gives it.</param>
    /// <param name="args">The words after it.</param>
    public static IReadOnlyList<ProtectionChange> Read(string command, IReadOnlyList<string> args)
    {
        var words = args.Select(a => a.Trim('"', '\'')).ToList();
        bool Has(params string[] any) => words.Any(a => any.Contains(a, StringComparer.OrdinalIgnoreCase));
        // the services of Microsoft Defender are the ones the investigation engine knows (security_agents.json)
        bool Defender() => words.SelectMany(a => a.Split(',')).Any(n => Wp11Data.Default.Agents.ByService(n.Trim('"', '\'', ' ', ')', '}'))?.Id == "defender");
        static IReadOnlyList<ProtectionChange> One(ProtectionAct act) => [new ProtectionChange(act, "", [])];

        switch (command)
        {
            case "set-mppreference" or "add-mppreference":
                return DefenderPreferences.Read(args).Select(w => new ProtectionChange(w.IsExclusion ? ProtectionAct.ExclusionAdded : ProtectionAct.SwitchOff, w.Parameter, w.Values)).ToList();
            case "remove-mppreference":
                return DefenderPreferences.Read(args).Where(w => w.IsExclusion).Select(w => new ProtectionChange(ProtectionAct.ExclusionRemoved, w.Parameter, w.Values)).ToList();
            case "sc":
                return (Has("stop", "delete") || Has("config") && Has("disabled", "start=disabled")) && Defender() ? One(ProtectionAct.ServiceStopped) : [];
            case "net" or "net1":
                return Has("stop") && Defender() ? One(ProtectionAct.ServiceStopped) : [];
            case "stop-service":
                return Defender() ? One(ProtectionAct.ServiceStopped) : [];
            case "set-service":
                return Defender() && words.Any(a => a.TrimEnd(')', '}').EndsWith("Disabled", StringComparison.OrdinalIgnoreCase)) ? One(ProtectionAct.ServiceStopped) : [];
            case "netsh" or "set-netfirewallprofile":
                return FirewallOff(command, words.Select(w => w.ToLowerInvariant()).ToList()) ? One(ProtectionAct.FirewallOff) : [];
            default:
                return [];
        }
    }

    private static bool FirewallOff(string command, List<string> words)
    {
        if (command == "netsh")
        {
            int set = words.IndexOf("set");
            if (set < 1) return false;
            var rest = words.Skip(set + 1).ToList();
            return words[set - 1] == "advfirewall" && rest.Count >= 3 && rest[0] is ("allprofiles" or "currentprofile" or "domainprofile" or "privateprofile" or "publicprofile") && rest[1] == "state" && rest[2] == "off"
                   || words[set - 1] == "firewall" && rest.FirstOrDefault() == "opmode" && rest.Skip(1).Any(w => w is "disable" or "mode=disable");
        }
        for (int i = 0; i < words.Count; i++)
        {
            if (words[i].Length < 3 || words[i][0] is not ('-' or '\u2013' or '\u2014' or '\u2015')) continue;
            int colon = words[i].IndexOf(':');
            var name = colon < 0 ? words[i][1..] : words[i][1..colon];
            // PowerShell takes any unambiguous start of a name: „-En” is „-Enabled”
            if (name.Length < 2 || !"enabled".StartsWith(name, StringComparison.Ordinal)) continue;
            var value = colon >= 0 && colon + 1 < words[i].Length ? words[i][(colon + 1)..] : i + 1 < words.Count ? words[i + 1] : "";
            if (DefenderPreferences.Literal(value) is "false" or "$false" or "0") return true;
        }
        return false;
    }

    /// <summary>Every change asked anywhere in a command line or a script block, statement by statement.</summary>
    public static IReadOnlyList<ProtectionChange> InText(string text)
    {
        var found = new List<ProtectionChange>();
        Scan(Cut(text), 0, found);
        return found;
    }

    private static void Scan(string text, int depth, List<ProtectionChange> found)
    {
        var tried = new HashSet<string>(StringComparer.Ordinal);
        foreach (var words in Statements(text))
        {
            bool shell = false, start = true;
            tried.Clear();
            for (int i = 0; i < words.Count; i++)
            {
                var name = Name(words[i]);
                if (start && Mentions.Contains(name))
                {
                    // „Write-Host (Stop-Service x)” runs what stands in the brackets
                    while (i + 1 < words.Count && !words[i + 1].StartsWith('(') && !words[i + 1].StartsWith("$(", StringComparison.Ordinal)) i++;
                    start = false;
                    continue;
                }
                // the next word is still where a program is named: after „cmd /c”, „powershell -Command”, „{”
                start = Shells.Contains(name) || start && words[i].Length > 0 && words[i][0] is '-' or '/' || words[i][^1] is '{' or '(';
                if (Commands.Contains(name))
                {
                    // a later word with the same name has only a part of these arguments, so it cannot ask for more: each name is read once
                    if (!tried.Add(name)) continue;
                    var changes = Read(name, new ArraySegment<string>(words.Array!, i + 1, words.Count - i - 1));
                    found.AddRange(changes);
                    if (changes.Count > 0) break;
                }
                else if (Shells.Contains(name)) shell = true;
                // the command a shell is given in quotation marks
                else if (shell && depth < MaxNesting && words[i].Length > 2 && words[i][0] is '"' or '\'' && words[i].Contains(' '))
                    Scan(words[i][1..^(words[i][^1] == words[i][0] ? 1 : 0)].Replace("\\\"", "\""), depth + 1, found);
            }
        }
    }

    /// <summary>The text without its comments, one statement on a line and without those that only mention a command: what a wider pattern may be applied to.</summary>
    public static string Acting(string text)
    {
        var acting = new StringBuilder();
        foreach (var words in Statements(Cut(text)))
        {
            bool start = true, mention = false;
            foreach (var w in words)
            {
                var name = Name(w);
                if (mention = start && Mentions.Contains(name)) break;
                start = Shells.Contains(name) || start && w[0] is '-' or '/';
                if (!start) break;
            }
            if (!mention) acting.AppendJoin(' ', (IEnumerable<string>)words).Append('\n');
        }
        return acting.ToString();
    }

    private static string Cut(string text) => IsCut(text) ? text[..MaxRead] : text;

    /// <summary>
    /// The words of each statement: split at new lines, ";", "|" and "&amp;" outside quotation marks; a word keeps its quotation marks. Comments are left out:
    /// „# …” and „&lt;# … #&gt;” of PowerShell (not on a line that starts cmd, where „#” is an ordinary sign), „rem …” and „:: …” of cmd.
    /// </summary>
    private static IEnumerable<ArraySegment<string>> Statements(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        char quote = '\0';
        bool cmd = false, noBlockEnd = false;
        void End()
        {
            if (word.Length == 0) return;
            var done = word.ToString();
            words.Add(done);
            word.Clear();
            cmd = cmd || Name(done) == "cmd";
        }
        var t = text.Replace("`\r\n", " ").Replace("`\n", " ");
        for (int i = 0; i < t.Length; i++)
        {
            var c = t[i];
            // a quotation mark that is never closed ends with its line
            if (quote != '\0' && c != '\n')
            {
                word.Append(c);
                if (c == quote) quote = '\0';
                continue;
            }
            if (word.Length == 0 && !cmd && c == '<' && !noBlockEnd && i + 1 < t.Length && t[i + 1] == '#')
            {
                int close = t.IndexOf("#>", i + 2, StringComparison.Ordinal);
                if (close >= 0) { i = close + 1; continue; }
                noBlockEnd = true;   // never closed: not a comment, and not searched again
            }
            bool first = words.Count == 0;
            bool comment = word.Length == 0 && (c == '#' && !cmd
                || first && c == ':' && i + 1 < t.Length && t[i + 1] == ':'
                || first && c is 'r' or 'R' or '@' && IsRem(t, i));
            if (comment)
            {
                while (i + 1 < t.Length && t[i + 1] is not ('\n' or '\r')) i++;
                continue;
            }
            if (c is '"' or '\'') { quote = c; word.Append(c); }
            else if (c is '\n' or '\r' or ';' or '|' or '&')
            {
                quote = '\0';
                End();
                if (c is '\n' or '\r') cmd = false;
                if (words.Count > 0) { yield return words.ToArray(); words.Clear(); }
            }
            else if (char.IsWhiteSpace(c)) End();
            else word.Append(c);
        }
        End();
        if (words.Count > 0) yield return words.ToArray();
    }

    private static bool IsRem(string t, int i)
    {
        if (t[i] == '@') i++;
        return i + 3 <= t.Length && t.AsSpan(i, 3).Equals("rem", StringComparison.OrdinalIgnoreCase) && (i + 3 == t.Length || char.IsWhiteSpace(t[i + 3]));
    }
}
