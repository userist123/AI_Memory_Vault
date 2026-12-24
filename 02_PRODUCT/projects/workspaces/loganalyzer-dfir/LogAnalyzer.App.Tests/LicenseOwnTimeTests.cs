using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LogAnalyzer.Core.Services;
using LicenseService = LogAnalyzer.Core.Services.LicenseService;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A station that recorded this time and has met every licence (so none gets an own time).</summary>
internal sealed class RecordedTime(DateTime floorUtc) : ILicenseTimeMemory
{
    public DateTime FloorFor(string licenseId) => floorUtc;
    public bool HasSeen(string licenseId) => true;
    public void Remember(string licenseId, DateTime? ownTimeFrom) { }
}

/// <summary>
/// The licence and the station's recorded time over several starts, on a real audit file: a clock once wrongly in the future no longer refuses a NEW licence,
/// and no licence is ever given its period back.
/// </summary>
[Collection("LicenseGate")]
public sealed class LicenseOwnTimeTests : IDisposable
{
    private const string Hw = "ABCD1234EFAB5678";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-owntime-" + Guid.NewGuid().ToString("N"));
    private DateTime _now;
    private bool _auditFails;

    public LicenseOwnTimeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        LicenseGate.Configure(null);
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Audit => Path.Combine(_dir, "auth_audit.jsonl");
    private string LicFile => Path.Combine(_dir, "license.lic");
    private static DateTime Utc(int y, int m, int d) => new(y, m, d, 9, 0, 0, DateTimeKind.Utc);

    private string Issue(string id, DateTime issued, DateTime expiry) => LicenseService.SignV2(_key, Hw, expiry, "insula", "Unitatea X", licenseId: id, issuedUtcDate: issued.Date);

    private bool Record(string ev, string detail)
    {
        if (_auditFails) return false;
        new HashChain(Audit).Append(new AuthAuditEntry(ev, "admin", "", "", "", "ok", "", _now, detail, ""));
        return true;
    }

    /// <summary>One start in the order of App.xaml.cs: memory read, saved licence checked, activation window (when there is something to activate), audit open, time recorded.</summary>
    private LicenseService Start(DateTime now, string? activate = null)
    {
        _now = now;
        var memory = new LicenseTimeMemory(Audit);
        var s = new LicenseService([Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())], LicFile, () => Hw, StationPosture.Standalone, () => _now);
        s.UseTimeMemory(memory);
        LicenseGate.Configure(s, () => _now);
        if (!s.IsActivated() && activate is not null) s.ValidateAndSaveKey(activate, out _);
        memory.Open(Record, s.VerifiedClaims?.LicenseId);
        ClockMemory.RecordSeen(Audit, new DateTimeOffset(now), "pornire");
        return s;
    }

    private static bool Works => LicenseGate.Require(LicenseFeatures.CaseLocal, out _);
    private string[] Entries(string ev) => File.ReadAllLines(Audit).Where(l => l.Contains($"\"{ev}\"", StringComparison.Ordinal)).ToArray();

    [Fact]
    public void One_start_with_the_clock_in_the_future_does_not_refuse_a_new_licence()
    {
        var first = Issue("L-1", Utc(2026, 6, 15), Utc(2027, 6, 15));
        Start(Utc(2026, 6, 15), first);
        Assert.True(Works);
        Start(Utc(2031, 1, 1));                                        // the clock was wrong once
        Assert.False(Works);

        var s = Start(Utc(2026, 6, 16));                               // corrected: the licence already used here stays measured against 2031
        Assert.False(Works);
        Assert.True(LicenseGate.IsReadOnly);
        Assert.True(s.ClockBehindFloor);
        Assert.Contains("2031-01-01", s.ExplainSaved());
        Assert.Contains("cereți vânzătorului o licență nouă", s.ExplainSaved());

        // the vendor issues a new, ordinary licence; it is imported in the running application
        Assert.True(s.ValidateAndSaveKey(Issue("L-2", Utc(2026, 6, 16), Utc(2027, 6, 16)), out var r), r.ToString());
        Assert.True(Works);
        Assert.False(s.ClockBehindFloor);
        Assert.Contains("licence_id=L-2; issued=2026-06-16; previous=2031-01-01T09:00:00Z", Assert.Single(Entries(LicenseTimeRecord.OwnTimeEvent)));

        s = Start(Utc(2026, 6, 17));                                   // and it keeps working
        Assert.True(s.IsActivated());
        Assert.True(Works);
        Assert.False(s.ValidateAndSaveKey(first, out _));              // the old one is not reopened by it
        Start(Utc(2027, 6, 17));                                       // the new licence ends at its own end, and a clock set back does not bring it back
        Assert.False(Works);
        Start(Utc(2027, 1, 1));
        Assert.False(Works);
        Assert.Single(Entries(LicenseTimeRecord.OwnTimeEvent));
    }

    [Fact]
    public void A_licence_activated_in_the_run_that_recorded_a_wrong_clock_still_works_at_the_next_start()
    {
        var running = Start(Utc(2040, 1, 1));                          // recorded after the memory had read the audit
        _now = Utc(2026, 6, 16);                                       // corrected while the application runs
        Assert.True(running.ValidateAndSaveKey(Issue("L-2", Utc(2026, 6, 16), Utc(2027, 6, 16)), out var r), r.ToString());
        Assert.Contains("previous=2040-01-01T09:00:00Z", Assert.Single(Entries(LicenseTimeRecord.OwnTimeEvent)));
        Assert.True(Works);

        var s = Start(Utc(2026, 6, 17));
        Assert.True(s.IsActivated());
        Assert.True(Works);
    }

    [Fact]
    public void A_clock_set_back_during_the_run_does_not_revive_an_expired_licence()
    {
        var running = Start(Utc(2026, 6, 15), Issue("L-1", Utc(2026, 6, 15), Utc(2027, 6, 15)));
        Assert.True(Works);
        ClockMemory.RecordSeen(Audit, new DateTimeOffset(Utc(2027, 7, 1)), "raport");     // a report made after the expiry
        _now = Utc(2026, 7, 1);
        Assert.False(Works);
        Assert.False(running.IsActivated());
    }

    [Fact]
    public void A_changed_audit_is_read_again_and_an_unreadable_one_keeps_what_was_read()
    {
        ClockMemory.RecordSeen(Audit, new DateTimeOffset(Utc(2026, 1, 1)), "a");
        var memory = new LicenseTimeMemory(Audit);
        var written = File.GetLastWriteTimeUtc(Audit);
        ClockMemory.RecordSeen(Audit, new DateTimeOffset(Utc(2027, 1, 1)), "b");
        File.SetLastWriteTimeUtc(Audit, written);                      // only the length tells
        Assert.Equal(Utc(2027, 1, 1), memory.FloorFor("A"));

        File.WriteAllText(Audit, File.ReadAllText(Audit).Replace("2027-01-01", "2028-01-01", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(Audit, written.AddSeconds(5));        // only the write time tells
        Assert.Equal(Utc(2028, 1, 1), memory.FloorFor("A"));

        using (var writer = new FileStream(Audit, FileMode.Append, FileAccess.Write, FileShare.None))   // held by a writer: cannot be read now
        {
            writer.WriteByte((byte)'\n');
            writer.Flush();
            Assert.Equal(Utc(2028, 1, 1), memory.FloorFor("A"));
            Assert.True(memory.HasSeen("A"));                          // and no own time from a record that may be stale
        }
    }

    [Fact]
    public void The_new_licence_can_also_be_activated_in_the_window_shown_at_start()
    {
        Start(Utc(2031, 1, 1));
        var s = Start(Utc(2026, 6, 16), Issue("L-2", Utc(2026, 6, 16), Utc(2027, 6, 16)));
        Assert.True(s.IsActivated());
        Assert.True(Works);
        // written after the audit was opened and before the time of this start, so this start counts for it
        var lines = File.ReadAllLines(Audit);
        Assert.Contains(LicenseTimeRecord.OwnTimeEvent, lines[1]);
        Assert.Contains(ClockMemory.Event, lines[2]);
        Assert.Equal(ChainStatus.Valid, new HashChain(Audit).Verify().Status);
        Assert.Equal(Utc(2026, 6, 16), LicenseTimeRecord.Read(Audit).FloorFor("L-2"));
        Assert.Equal(Utc(2031, 1, 1), LicenseTimeRecord.Read(Audit).FloorFor("L-1"));
    }

    [Fact]
    public void A_used_up_licence_is_never_reopened_not_even_next_to_an_unused_one()
    {
        var a = Issue("A", Utc(2026, 1, 1), Utc(2026, 12, 31));
        var b = Issue("B", Utc(2026, 1, 1), Utc(2026, 12, 31));        // bought together, never used
        Start(Utc(2026, 1, 1), a);
        Start(Utc(2027, 3, 1));
        Assert.False(Works);

        var s = Start(Utc(2026, 2, 1), a);                             // clock set back, A entered again
        Assert.False(Works);
        Assert.True(s.ValidateAndSaveKey(b, out _));                   // accepted residual: B gives its own period, once
        Assert.False(s.ValidateAndSaveKey(a, out _));                  // A does not come back with it, now or later
        Start(Utc(2026, 2, 2), a);
        Assert.True(Works);
        Assert.False(LicenseTimeRecord.Read(Audit).FloorFor("A") < Utc(2027, 3, 1));

        Start(Utc(2027, 1, 2));                                        // B used up too
        s = Start(Utc(2026, 3, 1));
        Assert.False(Works);
        foreach (var used in new[] { a, b }) Assert.False(s.ValidateAndSaveKey(used, out _));
        Assert.False(Works);
    }

    [Fact]
    public void A_licence_without_an_issue_date_gets_no_own_time()
    {
        Start(Utc(2031, 1, 1));
        var payload = Encoding.UTF8.GetBytes($"{{\"v\":2,\"id\":\"OLD\",\"hw\":\"{Hw}\",\"exp\":\"2027-01-01\",\"product\":\"LogAnalyzer\",\"mod\":\"insula\",\"feat\":[\"case.local\"],\"holder\":\"H\"}}");
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var old = "LA2." + B64(payload) + "." + B64(_key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var s = Start(Utc(2026, 6, 16));
        Assert.False(s.ValidateAndSaveKey(old, out var r));
        Assert.Equal(LicenseCheck.Expired, r);
        Assert.Empty(Entries(LicenseTimeRecord.OwnTimeEvent));
    }

    [Fact]
    public void An_own_time_does_not_make_an_expired_licence_valid()
    {
        Start(Utc(2031, 1, 1));
        var s = Start(Utc(2027, 6, 17));                                // the new licence ended yesterday by the station's own clock
        Assert.False(s.ValidateAndSaveKey(Issue("L-2", Utc(2026, 6, 16), Utc(2027, 6, 16)), out var r));
        Assert.Equal(LicenseCheck.Expired, r);
        Assert.Empty(Entries(LicenseTimeRecord.OwnTimeEvent));
    }

    [Fact]
    public void A_licence_whose_own_time_cannot_be_recorded_is_not_used()
    {
        Start(Utc(2031, 1, 1));
        var licence = Issue("L-2", Utc(2026, 6, 16), Utc(2027, 6, 16));
        var running = Start(Utc(2026, 6, 16));
        _auditFails = true;
        Assert.False(running.ValidateAndSaveKey(licence, out var r));
        Assert.Equal(LicenseCheck.SaveFailed, r);
        Assert.Contains("nu a putut fi înregistrată", running.ExplainRefusal(r));
        Assert.False(File.Exists(LicFile));
        Assert.Throws<InvalidOperationException>(() => Start(Utc(2026, 6, 16), licence));   // at start: the application closes

        _auditFails = false;                                           // once the audit can be written, the same licence is accepted
        Start(Utc(2026, 6, 16));
        Assert.False(Works);                                           // the file saved by the interrupted start gives nothing by itself
        Start(Utc(2026, 6, 16), licence);
        Assert.True(Works);
    }

    [Fact]
    public void An_ordinary_licence_is_remembered_once_without_its_holder_and_a_failed_note_does_not_stop_it()
    {
        _auditFails = true;
        Start(Utc(2026, 6, 15), Issue("L-1", Utc(2026, 6, 15), Utc(2027, 6, 15)));
        Assert.True(Works);
        _auditFails = false;
        Start(Utc(2026, 6, 16));
        Start(Utc(2026, 6, 17));
        var line = Assert.Single(Entries(LicenseTimeRecord.SeenEvent));
        Assert.Contains("licence_id=L-1", line);
        Assert.DoesNotContain("Unitatea", File.ReadAllText(Audit));
        Assert.Empty(Entries(LicenseTimeRecord.OwnTimeEvent));
    }

    [Fact]
    public void A_later_entry_never_gives_an_own_time_to_a_licence_already_met()
    {
        var record = new LicenseTimeRecord();
        record.Add(LicenseTimeRecord.SeenEvent, LicenseTimeRecord.SeenDetail("A"));
        record.Add(LicenseTimeRecord.OwnTimeEvent, LicenseTimeRecord.OwnTimeDetail("A", Utc(2030, 1, 1), Utc(2031, 1, 1)));
        record.Add(LicenseTimeRecord.OwnTimeEvent, LicenseTimeRecord.OwnTimeDetail("B", Utc(2030, 1, 1), Utc(2031, 1, 1)));
        record.Add(LicenseTimeRecord.OwnTimeEvent, LicenseTimeRecord.OwnTimeDetail("B", Utc(2020, 1, 1), Utc(2031, 1, 1)));
        record.Add(LicenseTimeRecord.OwnTimeEvent, "licence_id=C; issued=ieri");
        Assert.Equal(DateTime.MinValue, record.FloorFor("A"));
        Assert.Equal(Utc(2030, 1, 1).Date, record.FloorFor("B"));
        Assert.True(record.HasSeen("C"));
        Assert.Equal(DateTime.MinValue, record.FloorFor("C"));
        Assert.False(LicenseTimeRecord.IsRecordableId("A; licence_id=B"));
        Assert.False(LicenseTimeRecord.IsRecordableId(""));
        Assert.True(LicenseTimeRecord.IsRecordableId(Guid.NewGuid().ToString()));
    }
}
