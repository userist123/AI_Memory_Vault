using System.IO;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>What the administrator reads when the check of the data folder stops the start: every sentence must hold for the case it is shown in.</summary>
public sealed class DataRootStartupTests
{
    private const string Guests = "S-1-5-32-546";
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "LogAnalyzer");

    private static DataRootEntry Entry(string path, bool directory = false, bool link = false) => new(path, directory, link, link ? null : new EntryFacts(Guests, []));

    private static DataRootQuestion Question(DataRootEntry[] foreign, DataRootEntry[]? links = null, DataRootProblem[]? refused = null, DataRootProblem[]? failures = null, string failure = "") =>
        new(Root, new(DataRootAction.Ask, foreign, links ?? [], [], failures ?? []), failure) { Refused = refused ?? [] };

    /// <summary>A system that must not be used at all.</summary>
    private sealed class Untouched : IDataRootSystem
    {
        private static InvalidOperationException No() => new("the data folder was touched");
        public void Privileged(Action work) => throw No();
        public string Resolve(string fullPath) => throw No();
        public EntryFacts Read(string fullPath) => throw No();
        public void CreateFolder(string fullPath, DataRootRights rights) => throw No();
        public void Apply(string root, DataRootChange change) => throw No();
        public FileStream OpenRead(string fullPath) => throw No();
        public FileStream CreateFile(string fullPath, DataRootRights rights) => throw No();
        public void Rename(string from, string to) => throw No();
        public void Delete(string fullPath) => throw No();
    }

    /// <summary>Finding 1: the accounts are readable by administrators only, so a process without those rights could only fail later, on the sign-in window.</summary>
    [Fact]
    public void A_start_without_administrator_rights_ends_with_a_message_that_says_what_to_do_and_touches_nothing()
    {
        var told = new List<string>();
        Assert.False(DataRootStartup.Run(Root, new Untouched(), elevated: false, _ => throw new InvalidOperationException("asked"), told.Add));
        var text = Assert.Single(told);
        Assert.Contains("fără drepturi de administrator", text);
        Assert.Contains("aplicația se închide", text);
        Assert.Contains("„Executare ca administrator”", text);
    }

    [Fact]
    public void The_reason_a_check_failed_is_shown_and_the_start_goes_on()
    {
        var told = new List<string>();
        Assert.True(DataRootStartup.Run(Root, new Untouched(), elevated: true, _ => throw new InvalidOperationException("asked"), told.Add));
        Assert.Contains("NU a fost verificată", Assert.Single(told));
        Assert.Contains("the data folder was touched", told[0]);
    }

    [Fact]
    public void The_window_says_what_was_not_used_what_is_not_listed_and_what_a_take_over_does()
    {
        var text = DataRootStartup.Intro(Question([Entry("officers/security_officers.json")]));
        Assert.Contains(Root, text);
        Assert.Contains("aparține altui cont decât Administrators și SYSTEM", text);
        Assert.Contains("aplicația nu a folosit încă nimic din ce este în listă", text);
        Assert.DoesNotContain("nu a citit", text);                   // the files are read to compute their hashes
        // finding 9: the accounts are checked elsewhere
        Assert.Contains("Din folderul „auth” (conturile și jurnalul de audit), lista arată numai legăturile: proprietarul fișierelor de acolo se verifică separat, la autentificare.", text);
        Assert.Contains("înlocuiește fiecare element cu o copie a ei", text);
        Assert.Contains("dacă un fișier s-a schimbat între timp, nu îl preia și întreabă din nou", text);
        Assert.Contains("poate dura câteva minute, în care nu se vede nicio fereastră", text);
        Assert.DoesNotContain("Preluarea anterioară", text);
    }

    [Fact]
    public void A_failed_take_over_is_explained_with_the_item_and_the_reason()
    {
        var text = DataRootStartup.Intro(Question([Entry("tools/x.exe")], failure: "tools/x.exe: Access is denied."));
        Assert.Contains("Preluarea anterioară nu a reușit: tools/x.exe: Access is denied.\n", text);
    }

    [Fact]
    public void What_cannot_be_taken_over_comes_first_with_the_reason_and_the_text_offers_no_take_over()
    {
        var refused = Question([Entry("tools", directory: true)], refused: [new("tools/mare.bin", "are 2.048 MB")], failures: [new("profile/p.json", "acces refuzat")]);
        Assert.False(refused.CanTakeOver);
        var intro = DataRootStartup.Intro(refused);
        Assert.Contains("„NU POATE FI PRELUAT” opresc preluarea", intro);
        Assert.DoesNotContain("Preluați folderul", intro);
        var lines = DataRootStartup.Describe(refused, _ => "LAB-PC\\user").Split(Environment.NewLine);
        Assert.Equal("NU POATE FI PRELUAT: " + Path.Combine(Root, "tools", "mare.bin") + " — are 2.048 MB", lines[0]);
        Assert.Equal("Folder: " + Path.Combine(Root, "tools") + " — cont: LAB-PC\\user", lines[1]);
        Assert.Equal("NEVERIFICAT: " + Path.Combine(Root, "profile", "p.json") + " — acces refuzat", lines[2]);

        var link = Question([], links: [Entry("registers", link: true)]);
        Assert.False(link.CanTakeOver);
        Assert.Contains("O legătură nu poate fi preluată: ștergeți-o de mână", DataRootStartup.Intro(link));
        Assert.StartsWith("LEGĂTURĂ (se șterge de mână): ", DataRootStartup.Describe(link, s => s));
    }

    /// <summary>The list is read from top to bottom and compared with the folder: by path, not in the order in which the disk gave the items; and one very long name does not hide the others.</summary>
    [Fact]
    public void Items_are_listed_by_path_and_a_very_long_one_is_cut_and_says_so()
    {
        var long_ = "tools/" + new string('a', 1_000);
        var lines = DataRootStartup.Describe(Question([Entry("tools", directory: true), Entry(long_), Entry("edition_policy.json"), Entry("officers/o.json")]), s => s).Split(Environment.NewLine);
        Assert.Equal(["edition_policy.json", "o.json", "tools"], lines.Take(3).Select(l => Path.GetFileName(l.Split(" — ")[0].Split(": ")[1])));
        Assert.EndsWith($"… ({Path.Combine(Root, long_).Length} caractere) — cont: " + Guests, lines[3]);
        Assert.True(lines[3].Length < 400, lines[3]);
    }

    [Fact]
    public void A_long_list_says_how_much_of_it_is_shown_and_the_folder_itself_is_named()
    {
        var many = Question([Entry("", directory: true), .. Enumerable.Range(0, 300).Select(i => Entry("tools/" + i))]);
        var lines = DataRootStartup.Describe(many, s => s).Split(Environment.NewLine);
        Assert.Equal("Folder: " + Root + " — cont: " + Guests, lines[0]);
        Assert.Equal(DataRootStartup.MaxShown + 1, lines.Length);
        Assert.Contains($"se arată {DataRootStartup.MaxShown} din 301 elemente", lines[^1]);
    }
}
