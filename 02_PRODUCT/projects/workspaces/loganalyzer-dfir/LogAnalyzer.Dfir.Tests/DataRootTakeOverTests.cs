using System.Security.Cryptography;
using System.Text;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// What an administrator accepts is replaced by copies: the previous owner may hold a handle opened earlier, or change a file while the question is on the screen. The order of the steps
/// and every possible failure of each run on a real folder, with the Windows part faked.
/// </summary>
public sealed class DataRootTakeOverTests : IDisposable
{
    private static readonly EntryFacts Planted = FakeDataRootSystem.Planted;

    private readonly string _parent = Directory.CreateTempSubdirectory("la-take-").FullName;
    private readonly string _root;

    public DataRootTakeOverTests() => Directory.CreateDirectory(_root = Path.Combine(_parent, "LogAnalyzer"));
    public void Dispose() { if (Directory.Exists(_parent)) Directory.Delete(_parent, recursive: true); }

    private void Put(string relative, string text) => Put(_root, relative, text);

    private static void Put(string root, string relative, string text)
    {
        var full = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Path = content of every file of the data folder, without the application's own list of records.</summary>
    private static SortedDictionary<string, string> Content(string root) => new(!Directory.Exists(root) ? [] :
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => (Path: Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'), Full: f))
            .Where(f => !f.Path.StartsWith(DataRootRecords.FileName, StringComparison.Ordinal)).ToDictionary(f => f.Path, f => File.ReadAllText(f.Full)), StringComparer.Ordinal);

    private static string[] WorkFolders(string root) => Directory.GetDirectories(Path.GetDirectoryName(root)!, Path.GetFileName(root) + ".preluare-*");

    private static List<string> Accepted(DataRootOutcome outcome) => [.. outcome.Audit.Where(a => a.Event == DataRootGuard.AcceptedEvent).Select(a => a.Detail)];

    /// <summary>Starts the application; the answers are given in order (missing = close). Returns what was asked.</summary>
    private static (DataRootOutcome Outcome, List<DataRootQuestion> Asked) Start(string root, FakeDataRootSystem system, params Func<DataRootQuestion, bool>[] answers)
    {
        var asked = new List<DataRootQuestion>();
        var outcome = DataRootGuard.Run(root, system, true, q => { asked.Add(q); return asked.Count <= answers.Length && answers[asked.Count - 1](q); });
        return (outcome, asked);
    }

    private static bool Yes(DataRootQuestion q) => true;

    [Fact]
    public void An_accepted_file_is_replaced_by_a_new_one_with_the_same_content_and_is_recorded_with_its_hash()
    {
        Put("officers/security_officers.json", "ofițer"); Put("profile/p.json", "profil");
        var s = new FakeDataRootSystem(_root);
        s.Own("officers/security_officers.json", Planted);
        var before = Content(_root);
        // the old file is still in the hands of the account that made it
        DataRootOutcome outcome;
        List<DataRootQuestion> asked;
        using (var old = new FileStream(Path.Combine(_root, "officers", "security_officers.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            (outcome, asked) = Start(_root, s, Yes);
            Assert.True(outcome.Continue);
            Assert.Single(asked);
            old.Write("SCHIMBAT"u8);
            old.Flush();
            Assert.Equal(before, Content(_root));                  // the handle changes the old file, which is not in the data folder any more
        }
        Assert.True(AuthStoreProtection.IsTrusted(s.Of("officers/security_officers.json").OwnerSid));
        Assert.Contains(new DataRootChange("officers/security_officers.json", false, Inherit: true), s.Applied);
        // older versions of Windows keep the name of a deleted file until the last handle is closed: then this start names the work folder and the next one deletes it
        Assert.True(WorkFolders(_root) is not [var work] ? outcome.Notice.Length == 0 : outcome.Notice.Contains($"Folderul de lucru al preluării ({work}) nu a putut fi închis"), outcome.Notice);
        var detail = Assert.Single(Accepted(outcome));
        Assert.StartsWith($"items=officers/security_officers.json; items_total=1; files_total=1; files_listed=1; files=officers/security_officers.json={Sha("ofițer")}; utc=", detail);
        Assert.DoesNotContain(FakeDataRootSystem.Guests, detail);    // no account in the record
        var second = Start(_root, s);
        Assert.True(second.Outcome.Continue);
        Assert.Equal("", second.Outcome.Notice);
        Assert.Empty(second.Asked);
        Assert.Empty(WorkFolders(_root));
        Assert.Equal(before, Content(_root));
    }

    [Fact]
    public void An_accepted_folder_is_made_again_with_everything_in_it()
    {
        Put("registers/a.json", "A"); Put("registers/deep/er/b.json", "B"); Put("profile/p.json", "P");
        Directory.CreateDirectory(Path.Combine(_root, "registers", "gol"));
        var s = new FakeDataRootSystem(_root);
        s.Own("registers", Planted); s.Own("registers/deep/er/b.json", Planted);
        var before = Content(_root);
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.True(outcome.Continue, outcome.Notice);
        Assert.Equal(["registers", "registers/deep/er/b.json"], asked.Single().Decision.Foreign.Select(f => f.Path).Order());
        Assert.Equal(before, Content(_root));
        Assert.True(Directory.Exists(Path.Combine(_root, "registers", "gol")));
        Assert.StartsWith($"items=registers; items_total=1; files_total=2; files_listed=2; files=registers/a.json={Sha("A")} | registers/deep/er/b.json={Sha("B")}; utc=", Assert.Single(Accepted(outcome)));
        Assert.Empty(WorkFolders(_root));
    }

    /// <summary>The list of records is in the data folder that is replaced: what earlier starts could not write into the audit yet is in it.</summary>
    [Fact]
    public void Records_kept_by_an_earlier_start_survive_the_take_over_of_the_data_folder()
    {
        Put("profile/p.json", "P");
        var s = new FakeDataRootSystem(_root);
        s.Own("profile", FakeDataRootSystem.Inherited);
        var restricted = Assert.Single(Start(_root, s).Outcome.Audit);
        s.Own("", Planted);
        Assert.Contains(restricted, Start(_root, s, Yes).Outcome.Audit);
        var later = Start(_root, s).Outcome;                       // the activation window was closed; the next start still has both
        Assert.Equal([DataRootGuard.RestrictedEvent, DataRootGuard.AcceptedEvent], later.Audit.Select(a => a.Event));
        Assert.Equal(restricted, later.Audit[0]);
    }

    /// <summary>A standard user made the data folder before the first installation; the accounts were made in it afterwards, by the application.</summary>
    [Fact]
    public void A_foreign_data_folder_is_made_again_and_the_auth_folder_is_moved_untouched()
    {
        Put("auth/accounts.json", "conturi"); Put("auth/auth_audit.jsonl", "jurnal"); Put("profile/p.json", "P"); Put("device_monitor/device_monitor.json", "{}");
        var s = new FakeDataRootSystem(_root);
        s.Own("", Planted); s.Own("auth/accounts.json", Planted);
        var before = Content(_root);
        var (outcome, _) = Start(_root, s, Yes);
        Assert.True(outcome.Continue, outcome.Notice);
        Assert.Equal(before, Content(_root));
        Assert.Equal(Planted.OwnerSid, s.Of("auth/accounts.json").OwnerSid);                    // whose accounts they are stays visible to the sign-in check
        Assert.Equal([("", DataRootRights.Root), ("device_monitor", DataRootRights.Inherited), ("profile", DataRootRights.Inherited)],
            s.Folders.Where(f => f.Path.Contains("nou-0")).Select(f => (f.Path[(f.Path.IndexOf("nou-0", StringComparison.Ordinal) + 5)..].TrimStart(Path.DirectorySeparatorChar), f.Rights)).Order());
        Assert.DoesNotContain(s.Files, f => f.Contains("auth"));                                                  // not copied
        Assert.StartsWith("items=.; items_total=1; files_total=2; files_listed=2; files=device_monitor/device_monitor.json=", Assert.Single(Accepted(outcome)));
        Assert.Empty(WorkFolders(_root));
    }

    [Fact]
    public void A_file_changed_while_the_question_is_on_the_screen_is_not_taken_and_is_asked_again_with_the_reason()
    {
        Put("officers/o.json", "arătat"); Put("registers/r.json", "R");
        var s = new FakeDataRootSystem(_root);
        s.Own("officers/o.json", Planted); s.Own("registers/r.json", Planted);
        var (outcome, asked) = Start(_root, s, _ => { Put("officers/o.json", "altul"); return true; });
        Assert.False(outcome.Continue);
        Assert.Equal(2, asked.Count);
        Assert.Equal("", asked[0].Failure);
        Assert.Equal("officers/o.json: conținutul s-a schimbat după ce lista a fost afișată", asked[1].Failure);
        Assert.Equal(2, asked[1].Decision.Foreign.Count);
        Assert.Empty(outcome.Audit);
        Assert.Equal("altul", Content(_root)["officers/o.json"]);
        Assert.Empty(WorkFolders(_root));
        // the second answer is about the content of the second list
        (outcome, _) = Start(_root, s, Yes);
        Assert.Contains("officers/o.json=" + Sha("altul"), Assert.Single(Accepted(outcome)));
    }

    [Theory]
    [InlineData("a", "ab")]          // grew
    [InlineData("ab", "a")]          // shrank
    public void A_file_of_another_size_is_a_changed_one(string shown, string now)
    {
        Put("officers/o.json", shown);
        var s = new FakeDataRootSystem(_root);
        s.Own("officers/o.json", Planted);
        var (outcome, asked) = Start(_root, s, _ => { Put("officers/o.json", now); return true; });
        Assert.Contains("conținutul s-a schimbat", asked[1].Failure);
        Assert.Empty(outcome.Audit);
        Assert.Equal(now, Content(_root)["officers/o.json"]);
    }

    [Theory]
    [InlineData("registers/nou.json", "registers/nou.json")]        // a new file in a listed folder
    [InlineData("tools/x.exe", null)]                                 // somewhere that was not listed: the next round finds it by itself
    public void What_is_added_while_the_question_is_on_the_screen_is_never_taken_silently(string added, string? named)
    {
        Put("registers/r.json", "R"); Put("tools/t.json", "T");
        var s = new FakeDataRootSystem(_root);
        s.Own("registers", Planted);
        var (outcome, asked) = Start(_root, s, _ => { Put(added, "ascuns"); s.Own(added, Planted); return true; });
        Assert.False(outcome.Continue);
        Assert.Equal(2, asked.Count);
        Assert.Equal(added, asked[1].Decision.Foreign.Single(f => f.Path != "registers").Path);
        Assert.Contains((named ?? added) + ": conținutul s-a schimbat după ce lista a fost afișată", asked[1].Failure);
        Assert.Empty(Accepted(outcome));
    }

    [Fact]
    public void A_link_that_appears_while_the_question_is_on_the_screen_is_never_followed()
    {
        var secret = Path.Combine(_parent, "secret");
        Directory.CreateDirectory(secret);
        File.WriteAllText(Path.Combine(secret, "parole.txt"), "secret");
        Put("registers/sub/r.json", "R");
        var s = new FakeDataRootSystem(_root);
        s.Own("registers", Planted);
        var (outcome, asked) = Start(_root, s, _ =>
        {
            Directory.Delete(Path.Combine(_root, "registers", "sub"), recursive: true);
            Directory.CreateSymbolicLink(Path.Combine(_root, "registers", "sub"), secret);
            return true;
        }, Yes);
        Assert.False(outcome.Continue);
        Assert.False(asked[1].CanTakeOver);
        Assert.Equal("registers/sub", Assert.Single(asked[1].Decision.Links).Path);
        Assert.Empty(outcome.Audit);
        Assert.Equal("secret", File.ReadAllText(Path.Combine(secret, "parole.txt")));
        Assert.Empty(WorkFolders(_root));
    }

    [Fact]
    public void A_folder_that_cannot_be_renamed_stops_the_take_over_with_its_name_and_changes_nothing()
    {
        Put("registers/r.json", "R");
        var s = new FakeDataRootSystem(_root);
        s.Own("registers", Planted);
        var held = Path.Combine(_root, "registers");
        s.Before = (_, what) => { if (what.StartsWith("redenumire " + held + " ", StringComparison.Ordinal)) throw new IOException("este ținut deschis de un program"); };
        var before = Content(_root);
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.Equal("registers: este ținut deschis de un program", asked[1].Failure);
        Assert.Equal(before, Content(_root));
        Assert.Equal(Planted.OwnerSid, s.Of("registers").OwnerSid);
        Assert.Empty(outcome.Audit);
        Assert.Empty(WorkFolders(_root));
    }

    /// <summary>Finding 2: the record of the first item was lost when the second one failed.</summary>
    [Fact]
    public void What_was_taken_before_a_failure_is_recorded_and_the_rest_is_asked_again()
    {
        Put("a.json", "A"); Put("b.json", "B"); Put("c.json", "C");
        var s = new FakeDataRootSystem(_root);
        foreach (var f in new[] { "a.json", "b.json", "c.json" }) s.Own(f, Planted);
        s.Before = (_, what) => { if (what.StartsWith("redenumire " + Path.Combine(_root, "b.json") + " ", StringComparison.Ordinal)) throw new IOException("ținut deschis"); };
        var before = Content(_root);
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.Equal("b.json: ținut deschis", asked[1].Failure);
        var taken = "abc".Select(c => c + ".json").Except(asked[1].Decision.Foreign.Select(f => f.Path)).ToList();
        Assert.Equal(before, Content(_root));
        var detail = string.Join("\n", Accepted(outcome));
        foreach (var f in new[] { "a.json", "b.json", "c.json" }) Assert.Equal(taken.Contains(f), detail.Contains(f + "=" + Sha(before[f])));
        Assert.DoesNotContain("b.json", taken);
    }

    [Fact]
    public void Too_many_or_too_large_files_and_a_file_nobody_can_read_are_refused_before_anything_changes()
    {
        Put("tools/mare.bin", "x"); Put("tools/mic.bin", "x");
        var s = new FakeDataRootSystem(_root);
        s.Own("tools", Planted);
        s.Lengths["tools/mare.bin"] = 2L << 30;
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.False(asked[0].CanTakeOver);
        var large = Assert.Single(asked[0].Refused);               // only the file that has to be moved: the small one beside it is not the reason
        Assert.Equal("tools/mare.bin", large.Path);
        Assert.StartsWith("are 2.048 MB, din 2.048 MB de preluat, iar aplicația preia cel mult 1.024 MB; mutați-l din folder", large.Why);
        Assert.EndsWith("copiați-l la loc ca administrator (copiat, nu mutat)", large.Why);      // a moved file keeps its owner and would be asked about again
        Assert.Equal(0, s.Changes);

        Put("tools/mediu.bin", "x");
        s.Lengths["tools/mare.bin"] = 900L << 20; s.Lengths["tools/mediu.bin"] = 200L << 20;
        (_, asked) = Start(_root, s, Yes);
        Assert.Equal("tools/mare.bin", Assert.Single(asked[0].Refused).Path);
        s.Lengths["tools/mediu.bin"] = 1100L << 20;
        (_, asked) = Start(_root, s, Yes);
        Assert.Equal("tools/mediu.bin", Assert.Single(asked[0].Refused).Path);

        s.Lengths.Clear();
        s.Held = Path.Combine(_root, "tools", "mic.bin");
        (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.Equal("tools/mic.bin", Assert.Single(asked[0].Refused).Path);
        Assert.Contains("este ținut deschis de un program", asked[0].Refused[0].Why);
        Assert.Equal(0, s.Changes);

        s.Held = null;
        for (int i = 0; i <= DataRootTakeOver.MaxFiles; i++) File.WriteAllText(Path.Combine(_root, "tools", i + ".txt"), "");
        (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.Contains($"cel mult {DataRootTakeOver.MaxFiles}", Assert.Single(asked[0].Refused).Why);
        Assert.Equal(0, s.Changes);
    }

    [Fact]
    public void An_unreadable_item_in_a_foreign_folder_refuses_the_take_over_and_is_named()
    {
        Put("tools/sub/x.txt", "x"); Put("profile/p", "p"); Put("bad/y", "y");
        var s = new FakeDataRootSystem(_root);
        s.Own("tools", Planted);
        s.Unreadable = Path.Combine(_root, "tools", "sub");
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.Equal("tools/sub", Assert.Single(asked[0].Refused).Path);
        // outside of what is taken over it only has to be said
        s.Unreadable = Path.Combine(_root, "bad");
        (outcome, asked) = Start(_root, s, Yes);
        Assert.True(outcome.Continue);
        Assert.Empty(asked[0].Refused);
        Assert.Contains("bad: acces refuzat", outcome.Notice);
        Assert.Single(Accepted(outcome));
    }

    /// <summary>A name of a folder the application makes itself, taken by a plain file.</summary>
    [Fact]
    public void A_plain_file_in_the_place_of_the_auth_folder_can_only_be_deleted_by_hand()
    {
        Put("auth", "fișier");
        var s = new FakeDataRootSystem(_root);
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.False(asked.Single().CanTakeOver);
        Assert.Equal("auth", Assert.Single(asked[0].Refused).Path);
        Assert.Equal(0, s.Changes);
    }

    /// <summary>Every account may create a folder in %ProgramData%: one made in the moment the data folder is replaced must not pass for it.</summary>
    [Fact]
    public void A_data_folder_made_by_somebody_else_during_the_exchange_is_not_used_and_the_content_comes_back()
    {
        Put("auth/accounts.json", "conturi"); Put("profile/p.json", "P");
        var s = new FakeDataRootSystem(_root);
        s.Own("", Planted);
        var before = Content(_root);
        s.Before = (_, what) =>
        {
            if (!what.EndsWith("nou-0 -> " + _root, StringComparison.Ordinal)) return;
            Put("capcană.json", "ascuns");
            s.Own("", Planted);
        };
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.Single(asked);
        Assert.Contains(_root + " nu a putut fi pus la loc: alt program a creat altul în timpul preluării", outcome.Notice);
        Assert.Empty(outcome.Audit);
        var work = Assert.Single(WorkFolders(_root));
        Assert.Contains("Conținutul lui este în folderul " + work + ".", outcome.Notice);
        Assert.Equal(before, Content(Path.Combine(work, "vechi-0")));
        s.Before = null;
        // the next start says the same as long as that folder is there, and puts everything back once it is gone
        Assert.False(Start(_root, s, Yes).Outcome.Continue);
        Assert.Single(WorkFolders(_root));
        Directory.Delete(_root, recursive: true);
        (outcome, asked) = Start(_root, s, Yes);
        Assert.True(outcome.Continue, outcome.Notice);
        Assert.Contains("a fost întreruptă la o pornire anterioară", asked.Single().Failure);
        Assert.Equal(before, Content(_root));
        Assert.Single(Accepted(outcome));
        Assert.Empty(WorkFolders(_root));
    }

    /// <summary>A standard user can write a plan that „puts back” a file of his: only a work folder of the administrators, closed to everybody else, is believed.</summary>
    [Fact]
    public void A_planted_work_folder_is_neither_read_nor_deleted()
    {
        Put("profile/p.json", "P");
        var s = new FakeDataRootSystem(_root);
        var linked = Directory.CreateDirectory(Path.Combine(_parent, "altundeva")).FullName;
        foreach (var (folder, facts) in new (string, EntryFacts)[] { (_root + ".preluare-aaaaaaaa", Planted), (_root + ".preluare-bbbbbbbb", FakeDataRootSystem.Readable), (linked, FakeDataRootSystem.AdministratorsOnly) })
        {
            Put(folder, "nou-0", "ascuns");
            Put(folder, "preluare.json", """{"utc":"2026-01-01T00:00:00Z","items":[{"path":"registers","directory":false,"files":{}}]}""");
            s.OwnFull(folder, facts);
        }
        Directory.CreateSymbolicLink(_root + ".preluare-cccccccc", linked);
        s.OwnFull(_root + ".preluare-cccccccc", FakeDataRootSystem.AdministratorsOnly);
        var (outcome, asked) = Start(_root, s);
        Assert.True(outcome.Continue);
        Assert.Empty(asked);
        Assert.Equal("", outcome.Notice);
        Assert.Empty(outcome.Audit);
        Assert.Equal(["profile/p.json"], Content(_root).Keys);
        Assert.Equal(3, WorkFolders(_root).Length);
        Assert.True(File.Exists(Path.Combine(linked, "preluare.json")));
    }

    /// <summary>
    /// A standard user deletes a folder with such a name while he keeps a handle on it: from then on Windows refuses everybody, until he lets go. That must not stop every start. A work
    /// folder that cannot be read for another reason does: it may hold the only copy of something.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_work_folder_that_refuses_the_administrator_is_not_an_own_one_but_one_that_cannot_be_read_stops_the_start(bool refused)
    {
        Put("profile/p.json", "P");
        var work = Directory.CreateDirectory(_root + ".preluare-dddddddd").FullName;
        var s = new FakeDataRootSystem(_root) { Unreadable = work, UnreadableIs = refused ? new UnauthorizedAccessException("acces refuzat") : new IOException("eroare de disc") };
        var (outcome, asked) = Start(_root, s);
        Assert.Equal(refused, outcome.Continue);
        Assert.Empty(asked);
        if (refused) Assert.Equal("", outcome.Notice);
        else Assert.Contains($"({work}) nu poate fi folosit: eroare de disc", outcome.Notice);
        Assert.True(Directory.Exists(work));
    }

    /// <summary>Two starts at once: the other one finishes with its work folder just when this one looks at it.</summary>
    [Fact]
    public void A_work_folder_that_is_gone_when_it_is_looked_at_does_not_stop_the_start()
    {
        Put("profile/p.json", "P");
        var work = Directory.CreateDirectory(_root + ".preluare-dddddddd").FullName;
        var s = new FakeDataRootSystem(_root) { Gone = work };
        var (outcome, _) = Start(_root, s);
        Assert.True(outcome.Continue);
        Assert.Equal("", outcome.Notice);
    }

    [Fact]
    public void A_damaged_plan_stops_the_start_and_nothing_is_deleted()
    {
        Put("profile/p.json", "P");
        var s = new FakeDataRootSystem(_root);
        var work = _root + ".preluare-aaaaaaaa";
        Put(work, "vechi-0/p.json", "singurul exemplar"); Put(work, "preluare.json", "{");
        s.OwnFull(work, FakeDataRootSystem.AdministratorsOnly);
        for (int start = 0; start < 2; start++)
        {
            var (outcome, _) = Start(_root, s, Yes);
            Assert.False(outcome.Continue);
            Assert.Contains("O preluare neterminată nu poate fi încheiată", outcome.Notice);
            Assert.Contains(work, outcome.Notice);
            Assert.Equal("singurul exemplar", File.ReadAllText(Path.Combine(work, "vechi-0", "p.json")));
        }
    }

    [Fact]
    public void An_old_file_that_is_still_held_open_does_not_stop_the_start_and_is_deleted_by_the_next_one()
    {
        Put("registers/r.json", "R");
        var s = new FakeDataRootSystem(_root);
        s.Own("registers", Planted);
        s.Before = (_, what) => { if (what.StartsWith("ștergere ", StringComparison.Ordinal) && what.EndsWith("r.json", StringComparison.Ordinal)) throw new IOException("ținut deschis"); };
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.True(outcome.Continue);
        Assert.Single(asked);
        Assert.Single(Accepted(outcome));
        var work = Assert.Single(WorkFolders(_root));
        Assert.Contains($"Folderul de lucru al preluării ({work}) nu a putut fi închis: ținut deschis", outcome.Notice);
        s.Before = null;
        (outcome, asked) = Start(_root, s);
        Assert.True(outcome.Continue);
        Assert.Empty(asked);
        Assert.Equal("", outcome.Notice);
        Assert.Empty(WorkFolders(_root));
    }

    /// <summary>
    /// The copies take a while and no window is shown meanwhile: the application is started a second time, at any moment of the take-over of the first one. The second start neither
    /// finishes nor undoes what the first one is doing, and nothing is lost.
    /// </summary>
    [Theory]
    [MemberData(nameof(Scenarios))]
    public void A_second_start_during_a_take_over_leaves_it_alone(string scenario)
    {
        int refused = 0;
        for (int n = 1; ; n++)
        {
            var root = Path.Combine(_parent, "start" + n, "LogAnalyzer");
            Directory.CreateDirectory(root);
            var items = Prepare(scenario, root, out var s);
            var before = Content(root);
            DataRootOutcome? second = null;
            s.Before = (step, _) =>
            {
                if (step != n) return;
                s.Before = null;
                second = Start(root, s, Yes).Outcome;
            };
            var (first, _) = Start(root, s, Yes, Yes);
            if (second is null) break;
            var at = $"{scenario}, step {n}: {string.Join(" | ", s.Log)}\n{first.Notice}\n{second.Notice}";
            if (!second.Continue)
            {
                refused++;
                Assert.Contains("Folderul de date este preluat chiar acum de altă pornire a aplicației", second.Notice);
            }
            s.Before = null;
            var (last, _) = Start(root, s, Yes);
            Assert.True(last.Continue, at);
            Assert.True(before.SequenceEqual(Content(root)), at + "\n" + string.Join(", ", Content(root)));
            Assert.True(WorkFolders(root).Length == 0, at);
            Assert.All(items, i => Assert.True(Accepted(last).Any(d => d.Split("; ")[0]["items=".Length..].Split(" | ").Contains(i.Length == 0 ? "." : i)), at));
        }
        Assert.True(refused > 5, "second starts that were refused: " + refused);
    }

    [Fact]
    public void Foreign_content_is_not_used_when_nobody_could_be_asked_about_it()
    {
        Put("officers/o.json", "O");
        var s = new FakeDataRootSystem(_root);
        s.Own("officers/o.json", Planted);
        var (outcome, _) = Start(_root, s, _ => throw new InvalidOperationException("fereastra nu s-a deschis"));
        Assert.False(outcome.Continue);
        Assert.Contains("verificarea lui nu a putut fi încheiată", outcome.Notice);
        Assert.Contains("fereastra nu s-a deschis", outcome.Notice);
        Assert.Equal(0, s.Changes);
    }

    [Fact]
    public void Without_administrator_rights_nothing_is_taken_whatever_the_answer()
    {
        Put("officers/o.json", "O");
        var s = new FakeDataRootSystem(_root);
        s.Own("officers/o.json", Planted);
        Assert.False(DataRootGuard.Run(_root, s, elevated: false, _ => true).Continue);
        Assert.Equal(0, s.Changes);
    }

    [Fact]
    public void A_folder_above_an_accepted_file_that_stays_open_to_others_stops_the_take_over()
    {
        Put("officers/o.json", "O");
        var s = new FakeDataRootSystem(_root);
        s.Own("officers", FakeDataRootSystem.Inherited); s.Own("officers/o.json", Planted);
        s.Before = (_, what) => { if (what == "drepturi officers") throw new IOException("disc protejat"); };
        var (outcome, asked) = Start(_root, s, Yes);
        Assert.False(outcome.Continue);
        Assert.Equal("drepturile nu au putut fi restrânse pentru officers: disc protejat", asked[1].Failure);
        Assert.Empty(s.Files);
        Assert.Empty(outcome.Audit);
    }

    public static TheoryData<string> Scenarios => ["two files", "folder in folder", "data folder"];

    /// <summary>A station where the start asks about more than one thing. Returns the relative paths of the items a take-over replaces.</summary>
    private string[] Prepare(string scenario, string root, out FakeDataRootSystem s)
    {
        s = new FakeDataRootSystem(root);
        Put(root, "auth/accounts.json", "conturi"); Put(root, "profile/p.json", "profil"); Put(root, "registers/r.json", "R"); Put(root, "registers/sub/s.json", "S");
        switch (scenario)
        {
            case "two files":
                s.Own("profile/p.json", Planted); s.Own("registers/r.json", Planted);
                return ["profile/p.json", "registers/r.json"];
            case "folder in folder":
                s.Own("registers", Planted); s.Own("registers/sub", Planted); s.Own("profile", FakeDataRootSystem.Inherited); s.Own("profile/p.json", Planted);
                return ["profile/p.json", "registers"];
            default:
                s.Own("", Planted); s.Own("registers", Planted); s.Own("profile", FakeDataRootSystem.Inherited);
                return [""];
        }
    }

    /// <summary>The records the application kept, wherever its list is at the moment.</summary>
    private static List<(string Event, string Detail)> KeptOnDisk(string root) =>
        [.. Directory.EnumerateFiles(Path.GetDirectoryName(root)!, DataRootRecords.FileName, SearchOption.AllDirectories)
            .SelectMany(f => System.Text.Json.JsonDocument.Parse(File.ReadAllText(f)).RootElement.EnumerateArray().Select(e => (e.GetProperty("event").GetString()!, e.GetProperty("detail").GetString()!)))];

    /// <summary>
    /// The application stops dead before change number n, for every n: the next start finds every file with its content, says what was taken and only that, leaves no work folder, and
    /// a take-over accepted then is complete.
    /// </summary>
    [Theory]
    [MemberData(nameof(Scenarios))]
    public void A_crash_at_any_moment_loses_no_content_and_no_record(string scenario) => EveryStep(scenario, (n, step) => { if (step == n) throw new OutOfMemoryException("oprire"); });

    /// <summary>One step fails and the rest works.</summary>
    [Theory]
    [MemberData(nameof(Scenarios))]
    public void A_failure_of_any_single_step_loses_no_content_and_no_record(string scenario) => EveryStep(scenario, (n, step) => { if (step == n) throw new IOException("refuzat"); });

    /// <summary>From one step on nothing works any more (a disk that became read-only, a folder held open).</summary>
    [Theory]
    [MemberData(nameof(Scenarios))]
    public void When_nothing_works_from_a_moment_on_no_content_and_no_record_is_lost(string scenario) => EveryStep(scenario, (n, step) => { if (step >= n) throw new IOException("refuzat"); });

    private void EveryStep(string scenario, Action<int, int> disturb)
    {
        int n = 0, partial = 0;
        while (true)
        {
            n++;
            var root = Path.Combine(_parent, "start" + n, "LogAnalyzer");
            Directory.CreateDirectory(root);
            var items = Prepare(scenario, root, out var s);
            var before = Content(root);
            s.Before = (step, _) => disturb(n, step);
            DataRootOutcome? stopped = null;
            try { stopped = Start(root, s, Yes).Outcome; }
            catch (OutOfMemoryException) { s.ProcessEnds(); }
            bool reached = s.Changes >= n;
            s.Before = null;
            var kept = KeptOnDisk(root);

            // what the disturbed start itself says: it goes on only when everything is in its place
            if (stopped is { Continue: true }) Assert.True(before.SequenceEqual(Content(root)), $"{scenario}, step {n}: {string.Join(" | ", s.Log)}\n{stopped.Notice}\n{string.Join(", ", Content(root))}");

            var (after, asked) = Start(root, s);                    // a healthy start; the administrator closes the window if it asks
            var at = $"{scenario}, step {n}: {string.Join(" | ", s.Log)}\n{stopped?.Notice}\n{after.Notice}";
            Assert.True(before.SequenceEqual(Content(root)), at + "\n" + string.Join(", ", Content(root)));
            Assert.True(WorkFolders(root).Length == 0, at);
            var open = asked.SelectMany(q => q.Decision.Foreign).Select(f => f.Path).ToHashSet();
            var taken = items.Where(i => !open.Contains(i)).ToList();
            var details = Accepted(after);
            foreach (var item in items)
                Assert.True(taken.Contains(item) == details.Any(d => d.Split("; ")[0]["items=".Length..].Split(" | ").Contains(item.Length == 0 ? "." : item)), at + "\n" + string.Join("\n", details));
            Assert.Equal(taken.Count == items.Length, after.Continue);
            if (taken.Count > 0 && taken.Count < items.Length) partial++;

            var (last, _) = Start(root, s, Yes);                      // and now it is accepted
            Assert.True(last.Continue, at + last.Notice);
            Assert.True(before.SequenceEqual(Content(root)), at);
            Assert.True(WorkFolders(root).Length == 0, at);
            Assert.All(items, i => Assert.Contains(Accepted(last), d => d.Split("; ")[0]["items=".Length..].Split(" | ").Contains(i.Length == 0 ? "." : i)));
            Assert.True(kept.All(last.Audit.Contains) && after.Audit.All(last.Audit.Contains), at + "\na record is lost: " + string.Join("\n", kept.Concat(after.Audit).Except(last.Audit)));
            Assert.True(last.Audit.All(KeptOnDisk(root).Contains), at);
            if (!reached) break;                                      // the take-over has fewer steps than n: every one was disturbed
        }
        Assert.True(n > 8, "steps: " + n);
        if (items_(scenario) > 1) Assert.True(partial > 0, "no step left one item taken and the other not");

        static int items_(string scenario) => scenario == "data folder" ? 1 : 2;
    }
}
