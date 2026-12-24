using System.Globalization;
using System.Text.Json;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The programs of the public list LOLRMM that the curated catalogue of remote-access tools does not have, by file name (Data/remote_access_names.json, made by
/// eng/data/New-RemoteAccessNames.py, which leaves out common names and ordinary programs). As <see cref="KnownDrivers"/>, it is accepted only as the generator writes it.
/// </summary>
public sealed class RemoteAccessNames
{
    public const string FileName = "remote_access_names.json";
    internal const int MaxChars = 1024 * 1024, MaxFiles = 5_000, MaxName = 80;
    /// <summary>Names that say nothing about who made the program, and Windows' own: one of them in the list would accuse ordinary programs, so it refuses the list.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
        { "agent", "client", "service", "setup", "update", "updater", "helper", "launcher", "server", "host", "remote", "install", "installer", "support", "connect", "explorer", "svchost", "mstsc", "msedge", "chrome" };
    private static readonly Lazy<RemoteAccessNames> Shipped = new(() => Parse(ShippedData.Read(FileName)));

    private readonly Dictionary<string, string> _toolOf = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _fromAttacks = new(StringComparer.Ordinal);   // true: the list itself says so

    /// <summary>The list in use (the installed data pack, else the one shipped). Throws, each time, when it cannot be read.</summary>
    public static RemoteAccessNames Default => Shipped.Value;

    public required DateOnly Date { get; init; }
    /// <summary>„20 decembrie 2026”.</summary>
    public string DateText => Date.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("ro-RO"));
    public int Count => _toolOf.Count;

    /// <summary>The tool this file (a name or a whole path) belongs to by its name, or null.</summary>
    public string? ToolOf(string path) => path.Length == 0 ? null : _toolOf.GetValueOrDefault(WinPath.GetFileName(path.Trim().Trim('"')));

    /// <summary>True for a tool that is no honest product, or is known mainly from attacks. Whether its own entry in the list says it: <see cref="ListSaysSo"/>.</summary>
    public bool KnownFromAttacks(string tool) => _fromAttacks.ContainsKey(tool);

    /// <summary>True for a tool that its own entry in the list describes as known from attacks. A few trojans have there one line that says nothing of it (review R34-2).</summary>
    public bool ListSaysSo(string tool) => _fromAttacks.GetValueOrDefault(tool);

    /// <summary>What to say when the list in use cannot be read; null when it can.</summary>
    public static EvidenceGap? Gap(Func<RemoteAccessNames>? read = null)
    {
        try { _ = read is null ? Default : read(); return null; }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new EvidenceGap("Lista uneltelor de acces de la distanță (LOLRMM)", EvidenceStatus.Failed, $"lista din program nu a putut fi citită: {ErrorText.Of(ex)}",
                "Programele din caz nu au fost comparate cu lista publică a uneltelor de acces de la distanță; catalogul propriu al aplicației a fost folosit",
                "Reinstalați programul sau pachetul de date, apoi rulați din nou analiza", "Da");
        }
    }

    /// <exception cref="FormatException">The text is not a list the generator could have written.</exception>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public static RemoteAccessNames Parse(string json)
    {
        if (json.Length > MaxChars) throw new FormatException("fișierul listei este prea mare");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        var root = doc.RootElement;
        string Text(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        if (Text("commit") is not { Length: 40 } commit || !commit.All(char.IsAsciiHexDigit)) throw new FormatException("versiunea listei lipsește sau este greșită");
        if (!DateOnly.TryParseExact(Text("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw new FormatException("data listei lipsește sau este greșită");
        if (!root.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Object) throw new FormatException("uneltele lipsesc din listă");
        var list = new RemoteAccessNames { Date = date };
        foreach (var tool in tools.EnumerateObject())
        {
            if (tool.Name.Length is 0 or > MaxName || MftParser.SafeText(tool.Name) != tool.Name) throw new FormatException("un nume din listă este prea lung sau conține caractere ascunse");
            if (tool.Value.ValueKind != JsonValueKind.Array) throw new FormatException("o unealtă din listă nu are fișiere");
            foreach (var file in tool.Value.EnumerateArray())
            {
                var name = file.ValueKind == JsonValueKind.String ? file.GetString()! : "";
                if (name.Length > MaxName || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && !" ._'+-".Contains(c)))
                    throw new FormatException("un fișier din listă nu are un nume simplu de program (.exe)");
                if (name[..^4].Count(char.IsAsciiLetter) < 5 || Common.Contains(name[..^4])) throw new FormatException("lista conține un nume de fișier prea scurt sau prea obișnuit");
                if (!list._toolOf.TryAdd(name, tool.Name)) throw new FormatException("același fișier apare de două ori în listă");
                if (list._toolOf.Count > MaxFiles) throw new FormatException("lista are prea multe intrări");
            }
        }
        foreach (var said in new[] { true, false })
        {
            if (!root.TryGetProperty(said ? "knownFromAttacks" : "knownFromAttacksNotInList", out var attacks) || attacks.ValueKind != JsonValueKind.Array) throw new FormatException("uneltele cunoscute din atacuri lipsesc din listă");
            foreach (var tool in attacks.EnumerateArray())
                if (tool.ValueKind != JsonValueKind.String || !list._toolOf.ContainsValue(tool.GetString()!) || !list._fromAttacks.TryAdd(tool.GetString()!, said))
                    throw new FormatException("o unealtă cunoscută din atacuri nu este între uneltele listei sau apare de două ori");
        }
        return list.Count > 0 ? list : throw new FormatException("lista nu conține nicio unealtă");
    }
}
