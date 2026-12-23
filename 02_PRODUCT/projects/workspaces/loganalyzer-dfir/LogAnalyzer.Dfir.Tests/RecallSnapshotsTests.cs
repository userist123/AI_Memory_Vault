using System.Diagnostics;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>P20: whether Windows Recall has left snapshots in the profiles. Only folders are listed; what could not be looked at is said, never taken as „not there”.</summary>
public sealed class RecallSnapshotsTests : IDisposable
{
    private const string Person = "S-1-5-21-1-2-3-1001", Other = "S-1-5-21-1-2-3-1002";
    private const string AllOff = "Politicile opresc atât Recall (poze periodice ale ecranului), cât și Copilot.";
    private readonly string _root = Directory.CreateTempSubdirectory("la-recall-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Profile(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private static string Ukp(string profile) => Path.Combine(profile, "AppData", "Local", "CoreAIPlatform.00", "UKP");
    private static string Store(string profile) => Directory.CreateDirectory(Path.Combine(Ukp(profile), "{00000000-1111-2222-3333-444444444444}")).FullName;

    private static RecallFacts Look(IReadOnlyList<UserProfileEntry> profiles, Func<string, string?>? nameOf = null, Func<string, IEnumerable<FileSystemInfo>>? entries = null) =>
        RecallSnapshots.Collect(CancellationToken.None, profiles, nameOf ?? (sid => sid == Person ? "popescu" : "ionescu"), _ => "", entries);

    private static ControlCheck P20(RecallFacts? seen, bool admin = true, string recall = "1", string copilot = "1", string build = "26100")
    {
        var f = new StationFacts { Posture = StationPosture.Standalone, IsAdministrator = admin, Recall = seen };
        f.Settings["OS.Build"] = build;
        f.Settings["AI.DisableAIDataAnalysis"] = recall; f.Settings["AI.AllowRecallEnablement"] = recall.Length == 0 ? "" : StationFactCollector.Absent;
        f.Settings["AI.CopilotTurnOffHklm"] = copilot; f.Settings["AI.CopilotTurnOffHkcu"] = copilot.Length == 0 ? "" : StationFactCollector.Absent;
        return ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == "P20");
    }

    [Fact]
    public void Saved_images_are_a_nonconformity_even_when_the_policies_are_set_and_no_file_is_opened()
    {
        var profile = Profile("popescu");
        var image = Path.Combine(Directory.CreateDirectory(Path.Combine(Store(profile), "ImageStore")).FullName, "poza");
        using var held = File.Open(image, FileMode.Create, FileAccess.ReadWrite, FileShare.None);   // whoever opened it would fail

        var seen = Look([new(Person, profile)]);
        Assert.Equal(new RecallFolderFact("popescu", true, Ukp(profile), RecallFolderState.Images), Assert.Single(seen.Folders));
        Assert.Empty(seen.Unread);

        var c = P20(seen);
        Assert.Equal(ControlStatus.Neconform, c.Status);
        // an entry of the folder was seen, and no file was opened: that it is a picture is not known (R32-13)
        const string found = "În profilul contului popescu folderul de poze Windows Recall (ImageStore) nu este gol: conține, de regulă, poze ale ecranului, adică copii ale documentelor care nu sunt în nicio evidență.";
        Assert.Equal(found + " Nicio poză nu a fost deschisă sau copiată. " + AllOff, c.Detail);
        Assert.Equal(found, ControlConclusion.Finding(c));
        Assert.Contains(c.Evidence, e => e == Ukp(profile) + " → nu este gol, nici folderul de poze ImageStore din el");
        Assert.StartsWith("Treceți constatarea în procesul-verbal înainte de orice ștergere. Politicile sunt setate, dar folderul nu este gol:", c.Recommendation);
        Assert.Contains("Opriți prin politică", P20(seen, recall: "0").Recommendation);
    }

    [Fact]
    public void A_folder_with_something_else_than_images_is_told_as_what_it_is()
    {
        var profile = Profile("popescu");
        File.WriteAllText(Path.Combine(Store(profile), "ukg.db"), "x");
        Directory.CreateDirectory(Path.Combine(Store(profile), "ImageStore"));

        var c = P20(Look([new(Person, profile)]));
        Assert.Equal(ControlStatus.Neconform, c.Status);
        Assert.StartsWith("În profilul contului popescu folderul Windows Recall nu este gol: pot fi în el poze ale ecranului sau textul citit din ele. Nicio poză nu a fost deschisă", c.Detail);
        Assert.DoesNotContain("există poze", c.Detail);
    }

    [Fact]
    public void An_empty_folder_or_none_adds_one_sentence_and_changes_no_verdict()
    {
        var profile = Profile("popescu");
        var none = Look([new(Person, profile)]);
        Assert.Empty(none.Folders);
        const string absent = " Folderul în care Windows Recall salvează poze ale ecranului nu există în niciun profil al stației.";
        Assert.Equal((ControlStatus.Conform, AllOff + absent, ""), (P20(none).Status, P20(none).Detail, P20(none).Recommendation));
        Assert.Equal(ControlStatus.DeVerificat, P20(none, recall: StationFactCollector.Absent, copilot: StationFactCollector.Absent).Status);
        var unreadPolicies = P20(none, recall: "", copilot: "");
        Assert.Equal(ControlStatus.Nedeterminat, unreadPolicies.Status);   // no snapshot now does not say that Recall is off
        Assert.EndsWith(absent, unreadPolicies.Detail);

        Directory.CreateDirectory(Ukp(profile));
        var empty = Look([new(Person, profile)]);
        Assert.Equal(RecallFolderState.Empty, Assert.Single(empty.Folders).State);
        Assert.Equal((ControlStatus.Conform, AllOff + " Folderul Windows Recall există în profilul contului popescu, dar este gol."), (P20(empty).Status, P20(empty).Detail));
    }

    [Fact]
    public void Policies_that_could_not_be_read_do_not_hide_the_images()
    {
        var c = P20(new RecallFacts([new("popescu", true, @"C:\Users\user\" + RecallSnapshots.Place, RecallFolderState.Images)], [], 1), recall: "", copilot: "");
        Assert.Equal((ControlStatus.Neconform, UndeterminedCause.Necunoscuta), (c.Status, c.Cause));
        Assert.Contains("nu au putut fi citite", c.Detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_link_is_not_followed_and_is_said(bool wholeProfile)
    {
        var elsewhere = Profile("altundeva");
        Directory.CreateDirectory(Path.Combine(Store(elsewhere), "ImageStore", "poza"));
        var profile = Path.Combine(_root, "popescu");
        if (wholeProfile) Link(profile, elsewhere);
        else { Directory.CreateDirectory(Path.GetDirectoryName(Ukp(profile))!); Link(Ukp(profile), Ukp(elsewhere)); }
        try
        {
            var seen = Look([new(Person, profile)]);
            Assert.Empty(seen.Folders);
            var c = P20(seen);
            Assert.Equal(ControlStatus.DeVerificat, c.Status);   // what is behind the link was not looked at: anybody could make one to be told „Conform”
            Assert.Equal("Nu s-a putut vedea dacă există poze Recall în profilul contului popescu (pe drumul spre folder este o legătură către alt loc, care nu este urmată). " + AllOff, c.Detail);
        }
        finally { Directory.Delete(wholeProfile ? profile : Ukp(profile)); }
    }

    /// <summary>A junction on Windows (no special right is needed for one), a symbolic link elsewhere.</summary>
    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd(); p.WaitForExit();
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), "the test could not create a junction");
    }

    [Fact]
    public void A_link_inside_the_folder_is_not_followed_either()
    {
        var elsewhere = Profile("altundeva");
        Directory.CreateDirectory(Path.Combine(elsewhere, "ImageStore", "poza"));
        var profile = Profile("popescu");
        Directory.CreateDirectory(Ukp(profile));
        var store = Path.Combine(Ukp(profile), "{0}");
        Link(store, elsewhere);
        try { Assert.Equal(RecallFolderState.Content, Assert.Single(Look([new(Person, profile)]).Folders).State); }
        finally { Directory.Delete(store); }
    }

    [Fact]
    public void A_profile_without_rights_is_said_with_its_reason_and_never_taken_as_empty()
    {
        string mine = Profile("popescu"), his = Profile("ionescu");
        Directory.CreateDirectory(Ukp(his));
        var seen = Look([new(Person, mine), new(Other, his)], entries: f => f.StartsWith(his, StringComparison.Ordinal) ? throw new UnauthorizedAccessException() : new DirectoryInfo(f).EnumerateFileSystemInfos());
        Assert.Empty(seen.Folders);
        var unread = Assert.Single(seen.Unread);
        Assert.Equal(("ionescu", RecallFolderState.Unread), (unread.Account, unread.State));
        Assert.NotEqual("", unread.Reason);

        var c = P20(seen, admin: false);
        Assert.Equal($"Nu s-a putut vedea dacă există poze Recall în profilul contului ionescu ({unread.Reason}). " + AllOff
            + " Folderul în care Windows Recall salvează poze ale ecranului nu există în profilurile care au putut fi citite.", c.Detail);
        Assert.Equal(@"Porniți aplicația ca administrator și repetați controlul. Dacă rămân profiluri neprivite, căutați în fiecare folderul AppData\Local\CoreAIPlatform.00\UKP: trebuie să lipsească sau să fie gol.", c.Recommendation);
        Assert.Equal(c.Recommendation["Porniți aplicația ca administrator și repetați controlul. ".Length..], P20(seen).Recommendation);
        Assert.Contains(c.Evidence, e => e == $"{Ukp(his)} → necitit: {unread.Reason}");
    }

    [Fact]
    public void Of_a_folder_with_a_hundred_thousand_files_only_the_first_entries_are_asked()
    {
        var profile = Profile("popescu");
        Directory.CreateDirectory(Ukp(profile));
        int asked = 0;
        IEnumerable<FileSystemInfo> Many(string folder) { for (int i = 0; i < 100_000; i++) { asked++; yield return new FileInfo(Path.Combine(folder, "f" + i)); } }
        Assert.Equal(RecallFolderState.Content, Assert.Single(Look([new(Person, profile)], entries: Many).Folders).State);
        Assert.InRange(asked, 1, 64);

        Directory.CreateDirectory(Path.Combine(Store(profile), "ImageStore"));
        asked = 0;
        IEnumerable<FileSystemInfo> ManyImages(string folder) => folder.EndsWith("ImageStore", StringComparison.Ordinal) ? Many(folder) : new DirectoryInfo(folder).EnumerateFileSystemInfos();
        Assert.Equal(RecallFolderState.Images, Assert.Single(Look([new(Person, profile)], entries: ManyImages).Folders).State);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void The_profile_of_a_deleted_account_is_looked_at_and_named_by_its_folder()
    {
        string listed = Profile("popescu"), left = Profile("vechi");
        Directory.CreateDirectory(Path.Combine(Store(left), "ImageStore", "poza"));

        // still in the list of Windows, without a name
        var c = P20(Look([new(Person, left)], nameOf: _ => null));
        Assert.StartsWith("În profilul contului vechi (cont pe care stația nu îl recunoaște, poate șters) folderul de poze Windows Recall (ImageStore) nu este gol", c.Detail);

        // no longer in the list: found beside the others
        var beside = RecallSnapshots.WithoutEntry(_root, [new(Person, listed + Path.DirectorySeparatorChar)]);
        Assert.Equal(left, Assert.Single(beside).ProfilePath);
        Assert.Equal("vechi", Assert.Single(Look(beside, nameOf: _ => null).Folders).Account);
    }

    [Fact]
    public void The_names_of_the_profiles_are_hidden_in_a_masked_text()
    {
        static RecallFolderFact At(string name, RecallFolderState state, string reason = "", bool known = true) => new(name, known, @"C:\Users\" + name + @"\" + RecallSnapshots.Place, state, reason);
        var c = P20(new RecallFacts([At("popescu", RecallFolderState.Images), At("ionescu", RecallFolderState.Images), At("marinescu", RecallFolderState.Content), At("georgescu", RecallFolderState.Empty)],
            [At("vasilescu", RecallFolderState.Unread, "acces refuzat"), At("dumitrescu", RecallFolderState.Unread, "acces refuzat", known: false)], 6));
        var text = c.Detail + "\n" + string.Join("\n", c.Evidence);
        Assert.Contains("În profilul contului popescu și în profilul contului ionescu folderul de poze", text);
        var masked = new PiiMasker().Mask(text);
        Assert.All(["popescu", "ionescu", "marinescu", "georgescu", "vasilescu", "dumitrescu"], name => { Assert.Contains(name, text); Assert.DoesNotContain(name, masked, StringComparison.OrdinalIgnoreCase); });
        Assert.Contains("folderul de poze Windows Recall (ImageStore) nu este gol", masked);
    }

    [Fact]
    public void A_name_made_to_mislead_is_shown_neutral_and_short()
    {
        var profile = Profile("x");
        Directory.CreateDirectory(Path.Combine(Store(profile), "ImageStore", "poza"));
        var name = Assert.Single(Look([new(Person, profile)], nameOf: _ => "a\u202Eb\r\nc" + new string('x', 10_000)).Folders).Account;
        Assert.StartsWith(@"a\u202Eb\u000D\u000Ac", name);
        Assert.True(name.Length < 200);
    }

    [Fact]
    public void Accounts_of_the_system_are_left_out_a_refused_path_is_said_and_so_is_the_limit()
    {
        var some = Enumerable.Range(0, 203).Select(i => new UserProfileEntry(Person + i, Path.Combine(_root, "p" + i))).ToList();
        var seen = RecallSnapshots.Collect(CancellationToken.None, [new("S-1-5-18", _root), .. some], _ => "user", p => p.EndsWith("p0", StringComparison.Ordinal) ? "calea nu este locală" : "");
        Assert.Equal((200, true, 1), (seen.Looked, seen.MoreProfiles, seen.Unread.Count));
        var detail = P20(seen).Detail;
        Assert.Contains("nu există în profilurile care au putut fi citite.", detail);
        Assert.StartsWith("Nu s-a putut vedea dacă există poze Recall în profilul contului user (calea nu este locală). Nu s-a putut vedea dacă există poze Recall în toate profilurile: au fost privite primele 200 de profiluri, iar stația are mai multe. ", detail);
    }

    [Fact]
    public void When_nothing_was_looked_at_the_check_says_so()
    {
        Assert.Equal("Nu s-a putut vedea dacă în profilurile stației există poze salvate de Recall. " + AllOff, P20(null).Detail);
        Assert.Equal("Lista profilurilor stației este goală, deci nu se știe dacă există poze salvate de Recall. " + AllOff, P20(new RecallFacts([], [], 0)).Detail);
    }

    private static readonly RecallFolderFact Refused = new("ionescu", true, @"C:\ProgramData\Kit\ionescu\" + RecallSnapshots.Place, RecallFolderState.Unread, "acces refuzat");

    public static TheoryData<string, RecallFacts?, string> NotKnown => new()
    {
        { "the check failed", null, "Nu s-a putut vedea dacă în profilurile stației există poze salvate de Recall." },
        { "no profile was listed", new RecallFacts([], [], 0), "Lista profilurilor stației este goală, deci nu se știe dacă există poze salvate de Recall." },
        { "no profile could be looked at", new RecallFacts([], [Refused], 1), "Nu s-a putut vedea dacă există poze Recall în profilul contului ionescu (acces refuzat)." },
        { "one of three could not", new RecallFacts([], [Refused], 3), "Nu s-a putut vedea dacă există poze Recall în profilul contului ionescu (acces refuzat)." },
        { "more profiles than were looked at", new RecallFacts([], [], 200, MoreProfiles: true), "Nu s-a putut vedea dacă există poze Recall în toate profilurile: au fost privite primele 200 de profiluri, iar stația are mai multe." },
    };

    /// <summary>„Conform” would calm without having looked (R29-4): the reason stands first, and what to do beside it.</summary>
    [Theory]
    [MemberData(nameof(NotKnown))]
    public void What_was_not_looked_at_is_never_conform(string because, RecallFacts? seen, string reason)
    {
        foreach (var build in new[] { "26100", "26200", "", StationFactCollector.Absent, "nu e un număr" })
        {
            var c = P20(seen, admin: false, build: build);
            Assert.True(c.Status == ControlStatus.DeVerificat, $"{because}, build „{build}”: {c.Status}");
            Assert.Equal(reason, ControlConclusion.Finding(c));
            Assert.Contains(AllOff, c.Detail);
            Assert.StartsWith("Porniți aplicația ca administrator și repetați controlul. ", c.Recommendation);
            Assert.Contains(RecallSnapshots.Place, c.Recommendation);
        }
        Assert.DoesNotContain("ca administrator", P20(seen, admin: true).Recommendation);
        Assert.Equal(ControlStatus.Neconform, P20(seen, recall: "0").Status);   // what the policies allow stays a non-conformity
        Assert.Equal(ControlStatus.Nedeterminat, P20(seen, recall: "", copilot: "").Status);
    }

    /// <summary>Windows before 11 24H2 (build 26100) has no Recall: there the profiles need not be looked at, and it is said why.</summary>
    [Theory]
    [MemberData(nameof(NotKnown))]
    public void A_Windows_that_cannot_have_Recall_stays_conform_and_says_so(string because, RecallFacts? seen, string reason)
    {
        var c = P20(seen, admin: false, build: "19045");
        Assert.True(c.Status == ControlStatus.Conform, because);
        Assert.StartsWith(AllOff, c.Detail);
        Assert.Contains(reason, c.Detail);
        Assert.EndsWith(" Windows Recall nu există însă pe această versiune de Windows (build 19045): a apărut odată cu Windows 11 24H2 (build 26100).", c.Detail);
        Assert.Equal("", c.Recommendation);
        // a folder that is there is there, whatever the version says
        Assert.Equal(ControlStatus.Neconform, P20(new RecallFacts([Refused with { State = RecallFolderState.Images, Reason = "" }], [], 1), build: "19045").Status);
    }
}
