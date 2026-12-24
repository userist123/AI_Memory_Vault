using System.Globalization;
using System.Security.Principal;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Registers;
using Microsoft.Win32;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>What stands at the place where Windows Recall keeps its snapshots. Images = its folder ImageStore holds at least one entry; Content = the folder is not empty, and no image was seen.</summary>
public enum RecallFolderState { Empty, Content, Images, Unread }

/// <param name="Account">The account of the profile; for one the station has no name for (deleted, or of a domain that does not answer), the name of the profile folder.</param>
/// <param name="Reason">Why the folder could not be looked at; only with <see cref="RecallFolderState.Unread"/>.</param>
public sealed record RecallFolderFact(string Account, bool AccountKnown, string Folder, RecallFolderState State, string Reason = "");

/// <param name="Folders">The profiles where the folder of Recall is there.</param>
/// <param name="Unread">The profiles where it could not be looked at: never taken as „not there”.</param>
/// <param name="Looked">How many profiles were asked, with or without the folder.</param>
/// <param name="MoreProfiles">The station has more profiles than the limit; those were not asked.</param>
public sealed record RecallFacts(IReadOnlyList<RecallFolderFact> Folders, IReadOnlyList<RecallFolderFact> Unread, int Looked, bool MoreProfiles = false);

/// <summary>
/// Check P20, besides the policies: whether Windows Recall has left snapshots of the screen in the profiles of the station (%LOCALAPPDATA%\CoreAIPlatform.00\UKP; the images are in
/// {GUID}\ImageStore, https://securelist.com/forensic-artifacts-in-windows-11/117680/). Only folders are listed, and only their first entries: no image and no database is opened or
/// copied. A link is not followed, because behind it can be another place or another computer.
/// </summary>
internal static class RecallSnapshots
{
    internal const string Place = @"AppData\Local\CoreAIPlatform.00\UKP";
    private const string ImageFolder = "ImageStore";
    private const int MaxProfiles = UserArtifactsCollector.DefaultMaxProfiles, MaxStores = 64, MaxNamed = 5, MaxShown = 160;
    /// <summary>Windows 11 24H2, the first version that has Recall (https://learn.microsoft.com/windows/client-management/manage-recall).</summary>
    private const int FirstBuild = 26100;

    // ---- the station ------------------------------------------------------------------------------------------------------

    /// <summary>The arguments are for tests; without them the profiles, the names of the accounts and the folders are those of this station.</summary>
    internal static RecallFacts Collect(CancellationToken ct, IReadOnlyList<UserProfileEntry>? profiles = null, Func<string, string?>? nameOf = null, Func<string, string>? refuse = null,
        Func<string, IEnumerable<FileSystemInfo>>? entries = null)
    {
        profiles ??= OfThisStation();
        List<RecallFolderFact> folders = [], unread = [];
        var people = profiles.Where(p => !StationDiscovery.IsServiceSid(p.KeyName)).DistinctBy(p => p.ProfilePath, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var p in people.Take(MaxProfiles))
        {
            ct.ThrowIfCancellationRequested();
            var why = (refuse ?? UserArtifactsCollector.UnsafeProfilePath)(p.ProfilePath);
            var folder = Path.Combine([p.ProfilePath, .. Place.Split('\\')]);
            var (state, reason) = why.Length > 0 ? (RecallFolderState.Unread, why) : Look(folder, entries ?? Entries);
            if (state is not { } seen) continue;
            var name = (nameOf ?? AccountOf)(p.KeyName);
            (seen == RecallFolderState.Unread ? unread : folders).Add(new RecallFolderFact(
                Shown(string.IsNullOrWhiteSpace(name) ? Path.GetFileName(p.ProfilePath.TrimEnd('\\', '/')) : name), !string.IsNullOrWhiteSpace(name), Shown(folder), seen, Shown(reason)));
        }
        return new RecallFacts(folders, unread, Math.Min(people.Count, MaxProfiles), people.Count > MaxProfiles);
    }

    /// <summary>One profile; null = the folder is not there. Asked by listing it, never by „does it exist”, which also says no when the access is refused.</summary>
    internal static (RecallFolderState? State, string Reason) Look(string folder, Func<string, IEnumerable<FileSystemInfo>> entries)
    {
        try
        {
            if (UserArtifactsCollector.ReparseOnPath(folder, out var unreadable).Length > 0)
                return (RecallFolderState.Unread, unreadable.Length > 0 ? unreadable : "pe drumul spre folder este o legătură către alt loc, care nu este urmată");
            var first = entries(folder).Take(MaxStores).ToList();
            return (first.Count == 0 ? RecallFolderState.Empty : first.Any(e => HasImages(e, entries)) ? RecallFolderState.Images : RecallFolderState.Content, "");
        }
        catch (DirectoryNotFoundException) { return (null, ""); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return (RecallFolderState.Unread, ErrorText.Of(ex).TrimEnd('.')); }
    }

    /// <summary>Whether this store holds an image. One that cannot be listed does not count as images: the folder above is already known not to be empty.</summary>
    private static bool HasImages(FileSystemInfo store, Func<string, IEnumerable<FileSystemInfo>> entries)
    {
        if (store is not DirectoryInfo || store.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        var images = Path.Combine(store.FullName, ImageFolder);
        try { return UserArtifactsCollector.ReparseOnPath(images).Length == 0 && entries(images).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    private static IEnumerable<FileSystemInfo> Entries(string folder) => new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 });

    private static IReadOnlyList<UserProfileEntry> OfThisStation()
    {
        var listed = UserArtifactsCollector.ReadProfileList();
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        return key?.GetValue("ProfilesDirectory") is string root && UserArtifactsCollector.UnsafeProfilePath(root).Length == 0 ? [.. listed, .. WithoutEntry(root, listed)] : listed;
    }

    /// <summary>The folders beside the profiles that Windows no longer lists, such as the one left by a deleted account. Two names are links that Windows itself makes.</summary>
    internal static IReadOnlyList<UserProfileEntry> WithoutEntry(string root, IReadOnlyList<UserProfileEntry> listed)
    {
        var known = listed.Select(p => p.ProfilePath.TrimEnd('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new DirectoryInfo(root).EnumerateDirectories()
            .Where(d => !known.Contains(d.FullName) && !(d.Attributes.HasFlag(FileAttributes.ReparsePoint) && d.Name is "All Users" or "Default User"))
            .Take(MaxProfiles + 1).Select(d => new UserProfileEntry("", d.FullName)).ToList();
    }

    /// <summary>The name of the account, without the name of this station; null = the station has none for it.</summary>
    private static string? AccountOf(string sid)
    {
        try
        {
            var name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
            return name.StartsWith(Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase) ? name[(Environment.MachineName.Length + 1)..] : name;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return null; }
    }

    private static string Shown(string s)
    {
        var start = string.Concat(s.EnumerateRunes().Take(MaxShown).Select(r => r.ToString()));
        return MftParser.SafeText(start) + (start.Length < s.Length ? "…" : "");
    }

    // ---- the check --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Adds to P20, made from the policies, what was seen in the profiles. A folder that is not empty is a non-conformity whatever the policies say. Profiles that could not be looked at make a
    /// „Conform” of the policies „De verificat” (R29-4), except on a Windows that has no Recall.
    /// </summary>
    internal static void Apply(ControlReport r)
    {
        int at = r.Checks.FindLastIndex(c => c.Id == "P20");
        if (at >= 0) r.Checks[at] = With(r.Checks[at], r.Facts.Recall, r.Facts.IsAdministrator, r.Facts.Settings.GetValueOrDefault("OS.Build", ""));
    }

    private static ControlCheck With(ControlCheck policies, RecallFacts? facts, bool administrator, string build)
    {
        var seen = facts ?? new RecallFacts([], [], 0);
        var images = seen.Folders.Where(p => p.State == RecallFolderState.Images).ToList();
        var content = seen.Folders.Where(p => p.State == RecallFolderState.Content).ToList();
        var empty = seen.Folders.Where(p => p.State == RecallFolderState.Empty).ToList();
        bool found = images.Count + content.Count > 0;

        var notSeen = new List<string>();
        if (facts is null) notSeen.Add("Nu s-a putut vedea dacă în profilurile stației există poze salvate de Recall.");
        else if (seen.Looked == 0) notSeen.Add("Lista profilurilor stației este goală, deci nu se știe dacă există poze salvate de Recall.");
        if (seen.Unread.Count > 0) notSeen.Add($"Nu s-a putut vedea dacă există poze Recall în {Names(seen.Unread)}.");
        if (seen.MoreProfiles) notSeen.Add($"Nu s-a putut vedea dacă există poze Recall în toate profilurile: au fost privite primele {RoText.Count(MaxProfiles, "profil", "profiluri")}, iar stația are mai multe.");
        bool without = int.TryParse(build, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and < FirstBuild && !found;   // an unknown version can have Recall
        bool doubt = notSeen.Count > 0 && !found && !without && policies.Status == ControlStatus.Conform;

        var said = new List<string>();
        if (doubt) said.AddRange(notSeen);   // first: the short report prints only the first sentence, and it must say why this is not „Conform”
        if (images.Count > 0) said.Add($"În {Names(images)} folderul de poze Windows Recall ({ImageFolder}) nu este gol: conține, de regulă, poze ale ecranului, adică copii ale documentelor care nu sunt în nicio evidență.");
        if (content.Count > 0) said.Add($"În {Names(content)} folderul Windows Recall nu este gol: pot fi în el poze ale ecranului sau textul citit din ele.");
        if (found) said.Add("Nicio poză nu a fost deschisă sau copiată.");
        said.Add(policies.Detail);
        if (empty.Count > 0) said.Add($"Folderul Windows Recall există în {Names(empty)}, dar este gol.");
        if (seen.Folders.Count == 0 && seen.Looked > seen.Unread.Count)
            said.Add($"Folderul în care Windows Recall salvează poze ale ecranului nu există în {(seen.Unread.Count == 0 && !seen.MoreProfiles ? "niciun profil al stației" : "profilurile care au putut fi citite")}.");
        if (!doubt) said.AddRange(notSeen);
        if (notSeen.Count > 0 && without) said.Add($"Windows Recall nu există însă pe această versiune de Windows (build {number}): a apărut odată cu Windows 11 24H2 (build {FirstBuild}).");

        var look = notSeen.Count == 0 || without ? "" : (administrator ? "" : "Porniți aplicația ca administrator și repetați controlul. ") +
            $"Dacă rămân profiluri neprivite, căutați în fiecare folderul {Place}: trebuie să lipsească sau să fie gol.";
        var evidence = facts is null ? policies.Evidence : policies.Evidence.Append($@"{Place} → căutat în {RoText.Count(seen.Looked, "folder de profil", "foldere de profil")}, numai ca prezență și conținut; niciun fișier deschis")
            .Concat(seen.Folders.Concat(seen.Unread).Select(p => $"{p.Folder} → " + p.State switch
            {
                RecallFolderState.Images => $"nu este gol, nici folderul de poze {ImageFolder} din el",
                RecallFolderState.Content => $"nu este gol; în folderul {ImageFolder} nu s-a văzut nicio poză",
                RecallFolderState.Empty => "gol",
                _ => $"necitit: {p.Reason}",
            }));
        return policies with
        {
            Detail = string.Join(" ", said), Evidence = evidence.Take(200).ToList(),
            Status = found ? ControlStatus.Neconform : doubt ? ControlStatus.DeVerificat : policies.Status, Cause = found ? UndeterminedCause.Necunoscuta : policies.Cause,
            Recommendation = !found ? string.Join(" ", new[] { policies.Recommendation, look }.Where(t => t.Length > 0))
                : "Treceți constatarea în procesul-verbal înainte de orice ștergere. "
                  + (policies.Status == ControlStatus.Conform ? "Politicile sunt setate, dar folderul nu este gol: reporniți stația, ca Windows să le aplice, apoi repetați controlul. " : "")
                  + "După documentația Microsoft, politica ce oprește salvarea pozelor le șterge și pe cele salvate deja." + (policies.Recommendation.Length > 0 ? " " + policies.Recommendation : "") + (look.Length > 0 ? " " + look : ""),
        };
    }

    /// <summary>„profilul contului popescu și în profilul contului ionescu”: each name stands after „contului”, so that a masked text knows it is one.</summary>
    private static string Names(IReadOnlyList<RecallFolderFact> at)
    {
        var said = at.Take(MaxNamed).Select(p => $"profilul contului {p.Account}" + (p.AccountKnown ? "" : " (cont pe care stația nu îl recunoaște, poate șters)") + (p.Reason.Length > 0 ? $" ({p.Reason})" : "")).ToList();
        if (at.Count > MaxNamed) said.Add("încă " + RoText.CountMasc(at.Count - MaxNamed, "profil", "profiluri"));
        return said.Count == 1 ? said[0] : string.Join(", în ", said[..^1]) + " și în " + said[^1];
    }
}
