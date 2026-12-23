using System.Text.Json;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// What the custody of a case says about the files of its folder Analysis. Whoever can write in the folder can put a deletions.json there, so a file is the answer of the analysis only when the
/// custody registered it as an output and its content is still the registered one; any other is named in a note and is not read (2026-12-23).
/// </summary>
internal sealed class RegisteredAnalysisFiles
{
    private const string Folder = "Analysis/";
    private readonly string _root;
    private readonly Dictionary<string, string> _sha = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>> _written = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _asked = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _unknown = [], _changed = [];

    private RegisteredAnalysisFiles(string root) => _root = root;

    /// <summary>Read from the custody file alone: nothing is opened or written, so it can be asked before the case itself is opened.</summary>
    public static RegisteredAnalysisFiles Of(string caseRoot)
    {
        var r = new RegisteredAnalysisFiles(caseRoot);
        var custody = Path.Combine(caseRoot, "Logs", "chain_of_custody.jsonl");
        if (!File.Exists(custody)) return r;
        int n = 0;
        foreach (var line in SharedRead.Lines(custody))
        {
            n++;
            if (!line.Contains("\"output.", StringComparison.Ordinal)) continue;
            try
            {
                using var d = JsonDocument.Parse(line);
                string Text(string name) => d.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                if (d.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (Text("action") == "output.withdrawn") r._sha.Remove(Text("from"));
                else if (Text("action") == "output.written" && Text("to") is { Length: > 0 } to)
                {
                    r._sha[to] = Text("sha256");
                    if (!r._written.TryGetValue(to, out var at)) r._written[to] = at = [];
                    at.Add(n);
                }
            }
            catch (JsonException) { }   // the re-check reports a broken line
        }
        return r;
    }

    /// <summary>True when the file may be read as written by the analysis; also when there is none, which its reader says. False puts it in <see cref="Notes"/>.</summary>
    public bool IsOurs(string name)
    {
        if (_asked.TryGetValue(name, out var known)) return known;
        var path = Path.Combine(_root, "Analysis", name);
        bool ours = true;
        if (File.Exists(path))
        {
            if (!_sha.TryGetValue(Folder + name, out var sha)) { ours = false; _unknown.Add(Folder + name); }
            else
                try { if (!string.Equals(Hashing.Sha256File(path), sha, StringComparison.OrdinalIgnoreCase)) { ours = false; _changed.Add(Folder + name); } }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // its reader says that it cannot be read
        }
        return _asked[name] = ours;
    }

    /// <summary>True when the file is there and the custody does not have it.</summary>
    public bool IsUnknown(string name) => File.Exists(Path.Combine(_root, "Analysis", name)) && !_sha.ContainsKey(Folder + name);

    /// <summary>The files that were not read, by name.</summary>
    public IEnumerable<string> Notes()
    {
        static string Names(List<string> l) => string.Join(", ", l);
        if (_unknown.Count == 1) yield return $"{Names(_unknown)} există în dosar, dar custodia nu arată că este scris de analiza acestui caz: nu a fost citit.";
        else if (_unknown.Count > 1) yield return $"{Names(_unknown)} există în dosar, dar custodia nu arată că sunt scrise de analiza acestui caz: nu au fost citite.";
        if (_changed.Count == 1) yield return $"{Names(_changed)} s-a schimbat după ce a fost scris de analiză: nu a fost citit.";
        else if (_changed.Count > 1) yield return $"{Names(_changed)} s-au schimbat după ce au fost scrise de analiză: nu au fost citite.";
    }

    /// <summary>True when findings.json was last registered before the last analysis began, so what it holds is of the analysis before that one. The order of the custody entries says it, not the clock.</summary>
    /// <param name="onlyBegan">The last entry of run_state.json is the one written at the start; otherwise it is the one of the end and the start is before it.</param>
    public bool FindingsAreOlder(bool onlyBegan)
    {
        if (!_written.TryGetValue(Folder + "run_state.json", out var state) || !_written.TryGetValue(Folder + "findings.json", out var findings)) return false;
        int start = state.Count - (onlyBegan ? 1 : 2);
        return start >= 0 && findings[^1] < state[start];
    }
}
