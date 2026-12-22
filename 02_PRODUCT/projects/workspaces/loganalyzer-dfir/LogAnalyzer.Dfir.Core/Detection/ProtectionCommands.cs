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
        Scan(text, 0, found);
        return found;
    }

    private static void Scan(string text, int depth, List<ProtectionChange> found)
    {
        foreach (var words in Statements(text))
        {
            bool shell = false;
            for (int i = 0; i < words.Count; i++)
            {
                var name = Name(words[i]);
                if (Commands.Contains(name))
                {
                    var changes = Read(name, words.Skip(i + 1).ToList());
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

    /// <summary>The words of each statement: split at new lines, ";", "|" and "&amp;" outside quotation marks; a word keeps its quotation marks.</summary>
    private static IEnumerable<List<string>> Statements(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        char quote = '\0';
        void End()
        {
            if (word.Length > 0) words.Add(word.ToString());
            word.Clear();
        }
        foreach (var c in text.Replace("`\r\n", " ").Replace("`\n", " "))
        {
            // a quotation mark that is never closed ends with its line
            if (quote != '\0' && c != '\n')
            {
                word.Append(c);
                if (c == quote) quote = '\0';
            }
            else if (c is '"' or '\'') { quote = c; word.Append(c); }
            else if (c is '\n' or '\r' or ';' or '|' or '&')
            {
                quote = '\0';
                End();
                if (words.Count > 0) { yield return words; words = new List<string>(); }
            }
            else if (char.IsWhiteSpace(c)) End();
            else word.Append(c);
        }
        End();
        if (words.Count > 0) yield return words;
    }
}
