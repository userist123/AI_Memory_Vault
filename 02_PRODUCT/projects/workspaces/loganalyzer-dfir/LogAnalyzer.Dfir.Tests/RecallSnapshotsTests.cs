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

    private static ControlCheck P20(RecallFacts? seen, bool admin = true, string recall = "1", string copilot = "1")
    {
        var f = new StationFacts { Posture = StationPosture.Standalone, IsAdministrator = admin, Recall = seen };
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
        Assert.Equal("În profilul contului popescu există poze ale ecranului salvate de Windows Recall, adică copii ale documentelor care nu sunt în nicio evidență. "
            + "Nicio poză nu a fost deschisă sau copiată. " + AllOff, c.Detail);
        Assert.Equal("În profilul contului popescu există poze ale ecranului salvate de Windows Recall, adică copii ale documentelor care nu sunt în nicio evidență.", ControlConclusion.Finding(c));
        Assert.Contains(c.Evidence, e => e == Ukp(profile) + " → conține poze (folderul ImageStore nu este gol)");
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
            Assert.Equal(ControlStatus.Conform, c.Status);
            Assert.Equal(AllOff + " Nu s-a putut vedea dacă există poze Recall în profilul contului popescu (pe drumul spre folder este o legătură către alt loc, care nu este urmată).", c.Detail);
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
        Assert.Equal(AllOff + " Folderul în care Windows Recall salvează poze ale ecranului nu există în profilurile care au putut fi citite."
            + $" Nu s-a putut vedea dacă există poze Recall în profilul contului ionescu ({unread.Reason}). Pentru profilurile altor conturi rulați aplicația ca administrator.", c.Detail);
        Assert.DoesNotContain("administrator", P20(seen).Detail);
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
        Assert.StartsWith("În profilul contului vechi (cont pe care stația nu îl recunoaște, poate șters) există poze ale ecranului salvate de Windows Recall", c.Detail);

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
        Assert.Contains("În profilul contului popescu și în profilul contului ionescu există poze", text);
        var masked = new PiiMasker().Mask(text);
        Assert.All(["popescu", "ionescu", "marinescu", "georgescu", "vasilescu", "dumitrescu"], name => { Assert.Contains(name, text); Assert.DoesNotContain(name, masked, StringComparison.OrdinalIgnoreCase); });
        Assert.Contains("există poze ale ecranului salvate de Windows Recall", masked);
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
        Assert.EndsWith("în profilul contului user (calea nu este locală). Au fost privite primele 200 de profiluri; stația are mai multe.", detail);
    }

    [Fact]
    public void When_nothing_was_looked_at_the_check_says_so()
    {
        Assert.Equal(AllOff + " Nu s-a putut vedea dacă în profilurile stației există poze salvate de Recall.", P20(null).Detail);
        Assert.EndsWith(" Lista profilurilor stației este goală, deci nu se știe dacă există poze salvate de Recall.", P20(new RecallFacts([], [], 0)).Detail);
    }
}
