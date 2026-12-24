using System.Globalization;
using System.Text.Json;
using LogAnalyzer.Dfir.FileSystem;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>What a driver of the public list is. Legitimate: the driver of an honest program without a known fault, which attackers use too.</summary>
public enum KnownDriverKind { Vulnerable, Malicious, Legitimate }

/// <summary>
/// One driver file of the public list: the name the list gives it ("" = none), what it is, where the list files it (somewhere else than <see cref="Kind"/> for the few entries whose own description
/// says something else: the table CORRECTIONS of the generator), whether the project itself verified the entry, its fingerprints ("" = not given).
/// </summary>
public sealed record KnownDriver(string Name, KnownDriverKind Kind, KnownDriverKind ListedAs, bool Verified, string Sha1, string Sha256);

/// <summary>
/// The drivers of the public list LOLDrivers by fingerprint (Data/known_drivers.json, made by eng/data/New-KnownDrivers.py). The file can come from an installed data pack, so it is
/// accepted only as the generator writes it: a fingerprint that is not one, a hidden character, a file listed twice or the fingerprint of an empty file refuse the whole list,
/// with the reason. The caller then says that nothing was compared, never that nothing was found.
/// </summary>
public sealed class KnownDrivers
{
    public const string FileName = "known_drivers.json";
    internal const int MaxChars = 8 * 1024 * 1024, MaxDrivers = 50_000, MaxName = 80;
    private static readonly HashSet<string> EmptyFile = new(StringComparer.OrdinalIgnoreCase)
        { "da39a3ee5e6b4b0d3255bfef95601890afd80709", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" };
    private static readonly (string Name, KnownDriverKind Kind, KnownDriverKind ListedAs, bool Verified)[] Groups =
    [
        ("vulnerable", KnownDriverKind.Vulnerable, KnownDriverKind.Vulnerable, true), ("vulnerableUnverified", KnownDriverKind.Vulnerable, KnownDriverKind.Vulnerable, false),
        ("vulnerableDescribedMalicious", KnownDriverKind.Malicious, KnownDriverKind.Vulnerable, true), ("vulnerableDescribedLegitimate", KnownDriverKind.Legitimate, KnownDriverKind.Vulnerable, true),
        ("malicious", KnownDriverKind.Malicious, KnownDriverKind.Malicious, true), ("maliciousUnverified", KnownDriverKind.Malicious, KnownDriverKind.Malicious, false),
        ("maliciousDescribedVulnerable", KnownDriverKind.Vulnerable, KnownDriverKind.Malicious, true), ("maliciousDescribedLegitimate", KnownDriverKind.Legitimate, KnownDriverKind.Malicious, true),
    ];
    private static readonly Lazy<KnownDrivers> Shipped = new(() => Parse(ShippedData.Read(FileName)));

    private readonly Dictionary<string, KnownDriver> _byPrint = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The list in use (the installed data pack, else the one shipped). Throws, each time, when it cannot be read.</summary>
    public static KnownDrivers Default => Shipped.Value;

    public required string Commit { get; init; }
    /// <summary>The day of the last change the list contains; written beside every match, because an old list knows less.</summary>
    public required DateOnly Date { get; init; }
    public int Count { get; private set; }
    /// <summary>„18 decembrie 2026”.</summary>
    public string DateText => Date.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("ro-RO"));

    /// <summary>The driver with this SHA-1 or SHA-256 (hexadecimal, any case), or null.</summary>
    public KnownDriver? Find(string fingerprint) => fingerprint.Length is 40 or 64 ? _byPrint.GetValueOrDefault(fingerprint) : null;

    /// <exception cref="FormatException">The text is not a list the generator could have written.</exception>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public static KnownDrivers Parse(string json)
    {
        if (json.Length > MaxChars) throw new FormatException("fișierul listei este prea mare");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        var root = doc.RootElement;
        string Text(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        if (Text("commit") is not { Length: 40 } commit || !commit.All(char.IsAsciiHexDigit)) throw new FormatException("versiunea listei lipsește sau este greșită");
        if (!DateOnly.TryParseExact(Text("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw new FormatException("data listei lipsește sau este greșită");
        var list = new KnownDrivers { Commit = commit.ToLowerInvariant(), Date = date };
        foreach (var (group, kind, listedAs, verified) in Groups)
        {
            if (!root.TryGetProperty(group, out var names) || names.ValueKind != JsonValueKind.Object) throw new FormatException($"grupa „{group}” lipsește din listă");
            foreach (var driver in names.EnumerateObject())
            {
                if (driver.Name.Length > MaxName || MftParser.SafeText(driver.Name) != driver.Name) throw new FormatException("un nume din listă este prea lung sau conține caractere ascunse");
                if (driver.Value.ValueKind != JsonValueKind.Array) throw new FormatException("un driver din listă nu are amprente");
                foreach (var file in driver.Value.EnumerateArray())
                    list.Add(driver.Name, kind, listedAs, verified, file.ValueKind == JsonValueKind.String ? file.GetString()! : "");
            }
        }
        return list.Count > 0 ? list : throw new FormatException("lista nu conține niciun driver");
    }

    /// <param name="prints">„SHA-1 SHA-256”, or only one of them.</param>
    private void Add(string name, KnownDriverKind kind, KnownDriverKind listedAs, bool verified, string prints)
    {
        var parts = prints.Length <= 105 ? prints.Split(' ') : [];
        if (parts.Length is 0 or > 2 || parts.Any(p => p.Length is not (40 or 64) || !p.All(char.IsAsciiHexDigit)) || parts.Length == 2 && (parts[0].Length != 40 || parts[1].Length != 64))
            throw new FormatException("o amprentă din listă nu este SHA-1 sau SHA-256");
        if (parts.Any(p => EmptyFile.Contains(p) || p.All(c => c == '0'))) throw new FormatException("lista conține amprenta unui fișier gol");
        if (++Count > MaxDrivers) throw new FormatException("lista are prea multe intrări");
        var driver = new KnownDriver(name, kind, listedAs, verified, parts.FirstOrDefault(p => p.Length == 40) ?? "", parts.FirstOrDefault(p => p.Length == 64) ?? "");
        foreach (var p in parts)
            if (!_byPrint.TryAdd(p, driver)) throw new FormatException("aceeași amprentă apare de două ori în listă");
    }
}
