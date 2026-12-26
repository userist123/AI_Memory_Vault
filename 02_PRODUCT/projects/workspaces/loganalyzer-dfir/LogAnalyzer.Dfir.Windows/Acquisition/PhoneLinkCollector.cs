using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Acquisition;

/// <summary>One profile of the station: how many linked phones have files in it, or why it could not be read (<see cref="Unread"/> not empty: nothing is known about it).</summary>
public sealed record PhoneLinkProfile(string Account, string Sid, int Phones, string Unread, DateTimeOffset? FirstUtc, DateTimeOffset? LastUtc);

/// <summary>
/// The phones linked through Windows „Legătura cu telefonul” (Phone Link, package Microsoft.YourPhone). The application keeps one folder for each phone, with phone.db and photos.db.
/// ONLY the presence of these two files and their dates are read: no message, contact or photo is opened, copied or counted. The folder of the package alone means nothing: every Windows 11
/// has it, with no phone linked.
/// </summary>
public sealed class PhoneLinkCollector : ICollector
{
    public const string SourceType = "phone_link_json", Schema = "la.phonelink/1";
    /// <summary>Limits: profiles of a station, and phones of a profile (one folder each).</summary>
    public const int MaxProfiles = 200, MaxPhones = 100;
    private static readonly string[] IndexedFolder = ["AppData", "Local", "Packages", "Microsoft.YourPhone_8wekyb3d8bbwe", "LocalCache", "Indexed"];
    private static readonly string[] Databases = ["phone.db", "photos.db"];

    private readonly Func<IReadOnlyList<UserProfileEntry>> _profiles;
    public PhoneLinkCollector() : this(null) { }
    public PhoneLinkCollector(Func<IReadOnlyList<UserProfileEntry>>? profiles) => _profiles = profiles ?? UserArtifactsCollector.ReadProfileList;

    public string Name => "PhoneLinkCollector";
    public string Version => "1.0";
    /// <summary>Without elevation the other profiles may be unreadable: that is said, never taken for „no phone”.</summary>
    public bool RequiresElevation => false;
    public CollectionProfile Profiles => CollectionProfile.StandardAndUp;

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        var o = new CollectorOutcome { Source = Path.Combine([@"C:\Users\*", .. IndexedFolder]), Tool = "System.IO (numai prezența și datele fișierelor)" };
        List<PhoneLinkProfile> found;
        try { found = Read(_profiles(), ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            o.Errors.Add("Telefoanele legate: lista profilurilor (ProfileList) nu a putut fi citită (" + ErrorText.Of(ex).TrimEnd('.') + ")");
            o.Status = EvidenceStatus.Failed;
            return o;
        }
        var path = Path.Combine(ctx.Case.RawDir("PhoneLink"), $"phone_link_{DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.json");
        File.WriteAllText(path, ToJson(found, DateTimeOffset.UtcNow), new UTF8Encoding(false));
        o.Evidence.Add(ctx.Case.RegisterStored(path, o.Source, "PhoneLink", SourceType, TemporalType.CurrentSnapshot, Name, Version,
            notes: "Prezența și datele fișierelor phone.db și photos.db din fiecare profil. Mesajele, contactele și pozele nu au fost deschise și nu au fost copiate."));
        return o;   // a profile that could not be read is in the file, and the parser says it
    }

    /// <summary>What each profile holds. Only names, attributes and dates are asked of Windows; a link is never followed.</summary>
    public static List<PhoneLinkProfile> Read(IEnumerable<UserProfileEntry> profiles, CancellationToken ct = default)
    {
        var all = new List<PhoneLinkProfile>();
        foreach (var p in profiles.Where(p => UserArtifactsCollector.IsSid(p.KeyName)).OrderBy(p => p.KeyName, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (all.Count == MaxProfiles) { all.Add(new("", "", 0, $"limita de {RoText.Number(MaxProfiles)} de profiluri a fost atinsă; restul nu au fost cercetate", null, null)); break; }
            var account = Path.GetFileName(p.ProfilePath.TrimEnd('\\', '/'));
            all.Add(UserArtifactsCollector.UnsafeProfilePath(p.ProfilePath) is { Length: > 0 } why ? new(account, p.KeyName, 0, why, null, null) : ReadProfile(account, p));
        }
        return all;
    }

    /// <summary>One profile, whose path was already allowed by <see cref="Read"/>.</summary>
    internal static PhoneLinkProfile ReadProfile(string account, UserProfileEntry p)
    {
        PhoneLinkProfile Unread(string why) => new(account, p.KeyName, 0, why, null, null);
        var root = Path.Combine([p.ProfilePath, .. IndexedFolder]);
        var link = UserArtifactsCollector.ReparseOnPath(root, out var unreadable);   // first: only a look behind a link can make Windows sign in at another computer
        if (unreadable.Length > 0) return Unread(unreadable);
        if (link.Length > 0) return Unread("calea trece printr-o legătură spre alt loc, care nu este urmată");
        int phones = 0;
        DateTimeOffset? first = null, last = null;
        try
        {
            foreach (var phone in new DirectoryInfo(root).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
            {
                bool any = false;
                foreach (var name in Databases)
                {
                    var file = new FileInfo(Path.Combine(phone.FullName, "System", "Database", name));
                    if (UserArtifactsCollector.ReparseOnPath(file.FullName).Length > 0) continue;
                    try { if (File.GetAttributes(file.FullName).HasFlag(FileAttributes.Directory)) continue; }   // the attributes, not Exists: a refusal is not an absence
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { continue; }
                    any = true;
                    foreach (var (t, written) in new[] { (file.LastWriteTimeUtc, true), (file.CreationTimeUtc, false) })
                    {
                        if (t.Year < 2016 || t > DateTime.UtcNow.AddDays(1)) continue;   // a date that cannot be real is left out
                        var at = new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc));
                        if (first is null || at < first) first = at;
                        if (written && (last is null || at > last)) last = at;   // only a write: a file moved from another computer has a new creation date and an old content
                    }
                }
                if (any && ++phones == MaxPhones) break;
            }
        }
        catch (DirectoryNotFoundException) { return new(account, p.KeyName, 0, "", null, null); }   // no phone was ever linked here
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return Unread(ErrorText.Of(ex).TrimEnd('.')); }
        return new(account, p.KeyName, phones, "", first, last);
    }

    /// <summary>One sentence for the control of the station: where phones are linked, and which profiles could not be read.</summary>
    public static string InWords(IReadOnlyList<PhoneLinkProfile> profiles)
    {
        var linked = profiles.Where(p => p.Phones > 0).ToList();
        int unread = profiles.Count(p => p.Unread.Length > 0);
        var said = linked.Count > 0
            ? $"un telefon este sau a fost legat prin aplicația Windows „Legătura cu telefonul”, în {string.Join(", ", linked.Take(5).Select(p => $"profilul „{p.Account}”"))}{(linked.Count > 5 ? $" și încă {RoText.Number(linked.Count - 5)}" : "")}"
            : profiles.Count > unread ? "în profilurile citite nu sunt fișierele unui telefon legat prin aplicația Windows „Legătura cu telefonul”" : "";
        var gap = unread == 0 ? "" : $"{RoText.Count(unread, "profil nu a putut fi citit", "profiluri nu au putut fi citite")}, deci nu se știe dacă acolo a fost legat un telefon";
        return said.Length > 0 && gap.Length > 0 ? said + "; " + gap : said + gap;
    }

    private static readonly JsonSerializerOptions Compact = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One profile per line, so that a quoted locator points at one line.</summary>
    public static string ToJson(IReadOnlyList<PhoneLinkProfile> profiles, DateTimeOffset collectedUtc) =>
        "{\n\"schema\":\"" + Schema + "\",\n\"collectedUtc\":" + JsonSerializer.Serialize(collectedUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)) +
        ",\n\"machine\":" + JsonSerializer.Serialize(Environment.MachineName, Compact) + ",\n\"profiles\":[\n" + string.Join(",\n", profiles.Select(p => JsonSerializer.Serialize(p, Compact))) + "\n]\n}\n";
}
