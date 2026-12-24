using System.Text.Json;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>What the start-up check accepted or restricted reaches the sealed audit even when the start ends before that audit is open (the activation window is closed, a crash).</summary>
public sealed class DataRootRecordsTests : IDisposable
{
    private readonly string _parent = Directory.CreateTempSubdirectory("la-rec-").FullName;
    private readonly string _root, _audit, _file;

    public DataRootRecordsTests()
    {
        Directory.CreateDirectory(_root = Path.Combine(_parent, "LogAnalyzer"));
        _audit = Path.Combine(_root, "auth", "auth_audit.jsonl");
        _file = Path.Combine(_root, DataRootRecords.FileName);
    }

    public void Dispose() => Directory.Delete(_parent, recursive: true);

    private FakeDataRootSystem Station()
    {
        Directory.CreateDirectory(Path.Combine(_root, "officers"));
        File.WriteAllText(Path.Combine(_root, "officers", "o.json"), "O");
        var s = new FakeDataRootSystem(_root);
        s.Own("officers", FakeDataRootSystem.Inherited); s.Own("officers/o.json", FakeDataRootSystem.Planted);
        return s;
    }

    private DataRootOutcome Start(FakeDataRootSystem s, bool answer = true) => DataRootGuard.Run(_root, s, true, _ => answer);

    /// <summary>What the application does once the audit is open: one line for every record.</summary>
    private List<(string Event, string Detail)> Deliver(DataRootOutcome outcome, bool protectedStore = true, bool accepts = true)
    {
        var written = new List<(string, string)>();
        DataRootRecords.Deliver(_root, outcome.Audit, _audit, () => protectedStore, (ev, detail) =>
        {
            if (!accepts) return false;
            written.Add((ev, detail));
            Directory.CreateDirectory(Path.GetDirectoryName(_audit)!);
            File.AppendAllText(_audit, JsonSerializer.Serialize(new AuthAuditEntry(ev, "", "", "", "", "", "", DateTimeOffset.UtcNow, detail, ""), Json.Line) + "\n");
            return true;
        });
        return written;
    }

    [Fact]
    public void A_start_that_ends_before_the_audit_is_open_leaves_its_records_to_the_next_one()
    {
        var s = Station();
        var first = Start(s);                                      // the administrator accepts, then closes the activation window: nothing is delivered
        Assert.Equal([DataRootGuard.RestrictedEvent, DataRootGuard.AcceptedEvent], first.Audit.Select(a => a.Event));
        var third = Start(s, answer: false);                       // two starts later, nothing to ask about any more
        third = Start(s, answer: false);
        Assert.True(third.Continue);
        Assert.Equal(first.Audit, third.Audit);
        Assert.Equal(first.Audit, Deliver(third));
        Assert.False(File.Exists(_file));
        var fourth = Start(s, answer: false);
        Assert.Empty(fourth.Audit);
    }

    [Fact]
    public void Records_that_the_audit_refused_or_that_went_into_an_unprotected_one_are_kept_and_never_written_twice_into_the_same_audit()
    {
        var s = Station();
        var outcome = Start(s);
        Assert.Empty(Deliver(outcome, accepts: false));
        Assert.True(File.Exists(_file));
        outcome = Start(s);
        Assert.Equal(2, Deliver(outcome, protectedStore: false).Count);      // this audit belongs to another account: it will be deleted by hand
        Assert.True(File.Exists(_file));
        outcome = Start(s);
        Assert.Empty(Deliver(outcome, protectedStore: false));               // it holds them already
        File.Delete(_audit);
        outcome = Start(s);
        Assert.Equal(2, Deliver(outcome).Count);                             // the new audit says them as well
        Assert.False(File.Exists(_file));
    }

    [Fact]
    public void The_file_of_records_is_for_administrators_only_and_stays_out_of_the_check()
    {
        var s = Station();
        Start(s);
        Assert.Contains((_file + ".nou", DataRootRights.AdministratorsOnly), s.FileRights);
        Assert.DoesNotContain(FakeDataRootSystem.Guests, File.ReadAllText(_file));
        Assert.Equal(DataRootAction.Ok, DataRootGuard.Decide(DataRootGuard.Scan(_root, s)).Action);
    }

    /// <summary>A standard user cannot write a record: a file that is not the application's own, or that others can change, is not read.</summary>
    [Theory]
    [InlineData(FakeDataRootSystem.Guests, false)]
    [InlineData(FakeDataRootSystem.Admins, true)]
    public void A_planted_file_of_records_is_not_read_and_has_to_be_deleted(string owner, bool writable)
    {
        File.WriteAllText(_file, """[{"event":"data_root.accepted","detail":"items=ascuns"}]""");
        var s = new FakeDataRootSystem(_root);
        s.Own(DataRootRecords.FileName, new EntryFacts(owner, writable ? [(FakeDataRootSystem.Admins, FakeDataRootSystem.Full), (FakeDataRootSystem.Users, 0x1301BF)] : []));
        var asked = new List<DataRootQuestion>();
        var outcome = DataRootGuard.Run(_root, s, true, q => { asked.Add(q); return true; });
        Assert.False(outcome.Continue);
        Assert.Empty(outcome.Audit);
        Assert.False(asked.Single().CanTakeOver);
        Assert.Contains("este un fișier de lucru al aplicației în care a putut scrie alt cont; ștergeți-l", Assert.Single(asked[0].Refused).Why);
        File.Delete(_file);
        s.Forget(DataRootRecords.FileName);
        Assert.True(Start(s).Continue);
    }

    [Fact]
    public void A_damaged_file_of_records_is_named_and_not_overwritten()
    {
        File.WriteAllText(_file, "{");
        var s = Station();
        var outcome = Start(s);
        Assert.True(outcome.Continue);
        Assert.Contains(DataRootRecords.FileName + " este deteriorat", outcome.Notice);
        Assert.Contains("nu a putut fi", outcome.Notice);
        Assert.Equal("{", File.ReadAllText(_file));
        Assert.Equal([DataRootGuard.RestrictedEvent, DataRootGuard.AcceptedEvent], outcome.Audit.Select(a => a.Event));      // this start still writes its own
        Assert.Equal("O", File.ReadAllText(Path.Combine(_root, "officers", "o.json")));
    }

    [Fact]
    public void A_half_written_file_of_records_is_replaced()
    {
        File.WriteAllText(_file + ".nou", "[{\"ev");
        var s = Station();
        s.Own(DataRootRecords.FileName + ".nou", FakeDataRootSystem.AdministratorsOnly);
        var outcome = Start(s);
        Assert.True(outcome.Continue);
        Assert.Equal("", outcome.Notice);
        Assert.False(File.Exists(_file + ".nou"));
        Assert.Equal(outcome.Audit, Start(s).Audit);
    }
}
