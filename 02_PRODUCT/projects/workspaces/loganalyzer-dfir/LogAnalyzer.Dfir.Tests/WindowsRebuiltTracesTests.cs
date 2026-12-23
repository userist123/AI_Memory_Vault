using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// What is missing from before a big Windows update is not told as cleaned: only for the traces the update rebuilds, only for the time before it, only when another trace confirms its date,
/// and never against a trace that was seen (a cleared log, a deletion in the change journal, a deleted key written after the update).
/// </summary>
public sealed class WindowsRebuiltTracesTests : IDisposable
{
    private static readonly DateTimeOffset Update = new(2026, 10, 14, 9, 15, 0, TimeSpan.Zero);
    private static readonly WindowsRefresh Confirmed = new(Update, true, "194 de activități planificate ale Windows au fost înregistrate din nou în aceeași zi");
    private static readonly WindowsRefresh Unconfirmed = Confirmed with { SupportedBy = null };
    private const string Why = "Windows a fost actualizat pe 2026-10-14 09:15 UTC; o astfel de actualizare reface";
    private const string NotConfirmed = "În registru, Windows apare actualizat pe 2026-10-14 09:15 UTC, dar nicio altă urmă din caz nu confirmă data; o dată din registru poate fi schimbată, de aceea lipsa urmelor de dinainte nu este pusă pe seama ei";
    private readonly IDisposable _clock = CaseClock.Use(TimeZoneInfo.Utc);
    public void Dispose() => _clock.Dispose();
    private static int _n;

    private static TimelineEvent Row(string source, DateTimeOffset at, string eventId = "", params (string K, string V)[] f) => new()
    {
        Time = Timestamp.FromUtc(at.UtcDateTime, "", "test"), Source = source, EventId = eventId, EvidenceId = "EV-R", Locator = $"row={Interlocked.Increment(ref _n)}", Summary = source + " " + eventId,
        Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    // ---- sticks without a key ----

    private static TimelineEvent Logged(string serial, DateTimeOffset at) => Row("EventLog:Microsoft-Windows-Partition/Diagnostic", at, "1006",
        ("SerialNumber", serial), ("BusType", "7"), ("Capacity", "32000000000"), ("Manufacturer", "Acme"), ("Model", "Stick"));
    private static TimelineEvent Key(string serial) => Row("USB", Update.AddDays(3), "", ("Serial", serial), ("FriendlyName", "Acme Stick"), ("Interface", "USBSTOR"));
    private static TimelineEvent Deleted(string serial, DateTimeOffset at) => Row("DeletedRegistryKey", at, "", ("Hive", "SYSTEM"), ("Area", @"Enum\USBSTOR"), ("Serial", serial), ("Deleted", "key"));

    private static List<Finding> Sticks(WindowsRefresh? windows, params TimelineEvent[] events)
    {
        int n = 0;
        var input = new Wp14Input { Scope = new CaseScope { Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Classified }, Windows = windows };
        return Wp14Rules.Run(events, () => $"F-{++n:D4}", input).Where(f => f.RuleId == "MEDIA-TRACES-DELETED").ToList();
    }

    [Fact]
    public void A_stick_connected_only_before_a_confirmed_update_is_not_told_as_cleaned()
    {
        var f = Assert.Single(Sticks(Confirmed, Logged("AAA111", Update.AddDays(-9)), Key("LIVE01")));
        Assert.Equal((Severity.Info, "Dispozitive USB fără cheie în registru, conectate doar înainte ca Windows să fie actualizat"), (f.Severity, f.Title));
        Assert.Null(f.Signals);
        Assert.Contains("conectate doar înainte de această dată: AAA111. " + Why + " cheile dispozitivelor USB din registru, deci lipsa de dinainte nu arată o curățare. Data este din registru (InstallDate) și o confirmă altă urmă: 194", f.Description);
        Assert.DoesNotContain("posibil", f.Description + f.PlainWhat);
        Assert.Contains(f.AlternativeExplanations, a => a.Contains("ștearsă și înainte de această dată"));
        Assert.Empty(AntiOverclaim.Violations(f));
        Assert.Contains("să fie instalat", Assert.Single(Sticks(Confirmed with { Updated = false }, Logged("AAA111", Update.AddDays(-9)), Key("LIVE01"))).Title);
    }

    [Fact]
    public void A_date_that_nothing_confirms_lowers_nothing_and_is_said()
    {
        TimelineEvent[] events = [Logged("AAA111", Update.AddDays(-9)), Key("LIVE01")];
        var today = Assert.Single(Sticks(null, events));
        var f = Assert.Single(Sticks(Unconfirmed, events));
        Assert.Equal((today.Severity, today.Title, today.PlainWhat), (f.Severity, f.Title, f.PlainWhat));
        Assert.Contains(Wp14Rules.TracesMayBeCleanedSignal, f.Signals!);
        Assert.Contains(NotConfirmed, f.Description);
        Assert.DoesNotContain("actualizat", today.Description);
    }

    [Fact]
    public void A_stick_seen_after_the_update_stays_told_and_the_older_one_beside_it_is_explained()
    {
        var f = Assert.Single(Sticks(Confirmed, Logged("AAA111", Update.AddDays(-9)), Logged("BBB222", Update.AddDays(-8)), Logged("BBB222", Update.AddDays(2)), Key("LIVE01")));
        Assert.Contains(Wp14Rules.TracesMayBeCleanedSignal, f.Signals!);
        Assert.True(f.Severity >= Severity.Medium);
        Assert.Contains("nu mai au nicio cheie în registru (Enum\\USBSTOR): BBB222", f.Description);
        Assert.Contains("Alte dispozitive fără cheie, conectate doar înainte de această dată: AAA111.", f.Description);
        // seen after it by any log, not only by the one with its size
        var pnp = Row("EventLog:Microsoft-Windows-Kernel-PnP/Configuration", Update.AddDays(1), "400", ("DeviceInstanceId", @"USBSTOR\Disk&Ven_Acme&Prod_Stick&Rev_1\AAA111&0"));
        Assert.Contains(Wp14Rules.TracesMayBeCleanedSignal, Assert.Single(Sticks(Confirmed, Logged("AAA111", Update.AddDays(-9)), pnp, Key("LIVE01"))).Signals!);
    }

    [Fact]
    public void A_deleted_key_of_the_stick_written_after_the_update_is_direct_evidence()
    {
        var after = Assert.Single(Sticks(Confirmed, Logged("AAA111", Update.AddDays(-9)), Deleted("AAA111", Update.AddHours(5)), Key("LIVE01")));
        Assert.Contains(Wp14Rules.TracesMayBeCleanedSignal, after.Signals!);
        var other = Assert.Single(Sticks(Confirmed, Logged("AAA111", Update.AddDays(-9)), Deleted("QQQ777", Update.AddHours(5)), Key("LIVE01")));
        Assert.Null(other.Signals);
        Assert.Equal((Severity.Low, "Urme de dispozitive șterse din Registrul Windows"), (other.Severity, other.Title));   // the recovered key is still told
        Assert.Contains("AAA111. " + Why, other.Description);
    }

    private static double Minute(DateTimeOffset at) => (at.UtcDateTime - W11.T0).TotalMinutes;

    /// <summary>
    /// Any trace of the stick at or after the update shows that Windows made its key again then: a key missing now is not explained by the update (R27-2). Also the traces that are not among its
    /// connections: a mount whose arrival is already known, a dismount, a failed read, a disk seen by the storage driver, a file opened from it.
    /// </summary>
    [Fact]
    public void A_stick_with_any_trace_after_the_update_is_never_explained_by_it()
    {
        var before = Update.AddDays(-9);
        var known = Row("EventLog:Microsoft-Windows-Partition/Diagnostic", before, "1006", ("SerialNumber", "AAA111"), ("BusType", "7"), ("Capacity", "32000000000"), ("Manufacturer", "Acme"), ("Model", "Stick"),
            ("Vbr0", Convert.ToHexString(VolumeSerialLinkTests.Ntfs(0x11223344A1B2C3D4))));
        var traces = new Dictionary<string, Func<DateTimeOffset, TimelineEvent[]>>
        {
            ["mount"] = at => [known, NtfsLab.Mount("AAA111", Minute(at))],
            ["dismount"] = at => [NtfsLab.Mount("AAA111", Minute(before)), NtfsLab.Dismount("AAA111", Minute(at))],
            ["507"] = at => [known, W11.Ev(Wp14Rules.ClassPnpChannel, 507, Minute(at), "Microsoft-Windows-StorDiag", ("Vendor", "Acme"), ("Model", "Stick"), ("SerialNumber", "AAA111"))],
            ["207"] = at => [known, W11.Ev(Wp14Rules.StorageSpacesChannel, 207, Minute(at), "Microsoft-Windows-StorageSpaces-Driver", ("DriveManufacturer", "Acme"), ("DriveModel", "Stick"), ("DriveSerial", "AAA111"))],
            ["shortcut"] = at => [known, Row("LNK", before, "", ("VolumeSerial", "A1B2C3D4"), ("DriveType", "Removable"), ("LnkTarget", @"E:\plan.docx"), ("LnkFileModifiedUtc", at.UtcDateTime.ToString("o")))],
        };
        foreach (var (name, of) in traces)
        {
            Assert.True(Sticks(Confirmed, [Key("LIVE01"), .. of(before.AddHours(1))]) is [{ Severity: < Severity.Low, Signals: null }], name + " before the update");
            foreach (var after in new[] { Update, Update.AddDays(2) })
                Assert.True(Sticks(Confirmed, [Key("LIVE01"), .. of(after)]) is [{ Severity: >= Severity.Medium, Signals: { } signals } f] && signals.Contains(Wp14Rules.TracesMayBeCleanedSignal)
                    && f.Description.Contains("nu mai au nicio cheie în registru (Enum\\USBSTOR): AAA111") && !f.Description.Contains("nu arată o curățare"), name + " after the update");
        }
    }

    [Fact]
    public void The_log_that_knew_the_stick_is_the_one_that_is_named()
    {
        var volume = NtfsLab.Mount("AAA111", Minute(Update.AddDays(-9)));
        var f = Assert.Single(Sticks(Confirmed, volume, Key("LIVE01")));
        Assert.StartsWith("Dispozitive din jurnalul Ntfs/Operational 4 fără cheie în registru", f.Description);
        Assert.StartsWith("Corelație între jurnalul Ntfs/Operational 4, registrul", f.ClassificationReason);
        Assert.Equal("Ntfs/Operational 4 (dispozitiv fără cheie în Registrul Windows)", Assert.Single(f.SupportingEvidence).Description);
        Assert.DoesNotContain("1006", f.Description + f.ClassificationReason);
        var both = Assert.Single(Sticks(Confirmed, volume, Logged("BBB222", Update.AddDays(-8)), Key("LIVE01")));
        Assert.StartsWith("Dispozitive din jurnalele Partition/Diagnostic 1006 și Ntfs/Operational 4 fără cheie", both.Description);
        Assert.Equal(["Ntfs/Operational 4 (dispozitiv fără cheie în Registrul Windows)", "Partition/Diagnostic 1006 (dispozitiv fără cheie în Registrul Windows)"], both.SupportingEvidence.Select(e => e.Description).Order(StringComparer.Ordinal));
    }

    // ---- logs ----

    private static TimelineEvent Log(string channel, long id, DateTimeOffset at, string eventId = "7036", params (string K, string V)[] f)
    {
        var e = Row("EventLog:" + channel, at, eventId, f);
        return new() { Time = e.Time, Source = e.Source, EventId = eventId, EvidenceId = "EV-" + channel, Provider = "Microsoft-Windows-Eventlog", Locator = $"EventRecordID={id}", Summary = e.Summary, Fields = e.Fields };
    }

    private static string Cover(WindowsRefresh? windows, long firstId, DateTimeOffset start, params TimelineEvent[] more)
    {
        var v = EvtxCompleteness.Assess("System", [Log("System", firstId, start), Log("System", firstId + 1, Update.AddDays(40)), .. more], Update.AddDays(-30), Update.AddDays(40), windows);
        Assert.False(v.Complete);                                      // the log does not cover the period, whoever made it so
        Assert.Contains("interval lipsă", v.Text);
        return v.Text;
    }

    [Fact]
    public void A_log_that_begins_with_a_confirmed_update_is_incomplete_but_not_told_as_cleared()
    {
        var told = Cover(Confirmed, 1, Update.AddMinutes(-20));
        Assert.Contains("este după începutul perioadei: " + Why + " jurnalele Windows, deci lipsa de dinainte nu arată o curățare.", told);
        Assert.DoesNotContain("golit", told);
        Assert.DoesNotContain("..", told);

        // begins long after the update, or not with its first record: the update explains only what is before it
        foreach (var late in new[] { Cover(Confirmed, 1, Update.AddDays(20)), Cover(Confirmed, 5000, Update.AddHours(1)) })
            Assert.Contains("ceea ce explică doar lipsa de dinaintea acelei zile; cea de după ea arată că jurnalul a fost suprascris (circular) sau golit", late);
    }

    [Fact]
    public void Without_a_confirmed_update_the_sentences_about_a_log_stay()
    {
        var today = Cover(null, 5000, Update.AddHours(1));
        Assert.Contains("este după începutul perioadei: jurnalul a fost suprascris (circular) sau golit", today);
        Assert.DoesNotContain("actualizat", today);
        var unsure = Cover(Unconfirmed, 5000, Update.AddHours(1));
        Assert.Contains("jurnalul a fost suprascris (circular) sau golit", unsure);
        Assert.Contains(NotConfirmed, unsure);
        // an update from before the period says nothing of it
        var before = EvtxCompleteness.Assess("System", [Log("System", 5000, Update.AddDays(20)), Log("System", 5001, Update.AddDays(40))], Update.AddDays(5), Update.AddDays(40), Confirmed);
        Assert.Contains("suprascris (circular) sau golit", before.Text);
        Assert.DoesNotContain("actualizat", before.Text);
    }

    [Fact]
    public void A_recorded_clearing_is_told_whatever_the_update()
    {
        var told = Cover(Confirmed, 1, Update.AddMinutes(-20), Log("System", 3, Update.AddDays(2), "104", ("Channel", "System")));
        Assert.Contains("jurnalul a fost golit de 1 dată în perioada controlată", told);
        var cleared = AntiForensics.Evaluate([Log("Security", 1, Update.AddDays(-2), "1102"), Log("Security", 2, Update.AddDays(1))], [], windows: Confirmed).Single(c => c.Id == "AF01");
        Assert.Equal(AntiForensicResult.Detected, cleared.Result);
        Assert.DoesNotContain("actualizat", cleared.Reason);
    }

    [Fact]
    public void A_log_that_does_not_reach_an_older_finding_says_that_the_update_made_it_anew()
    {
        var serious = new[] { Update.AddDays(-5) };
        TimelineEvent[] events = [Log("Microsoft-Windows-Sysmon/Operational", 7, Update.AddDays(-20)), Log("System", 1, Update.AddMinutes(-5)), Log("System", 2, Update.AddHours(3))];
        string Of(WindowsRefresh? w) => AntiForensics.Evaluate(events, [], null, serious, null, w).Single(c => c.Id == "AF05") is { Result: AntiForensicResult.Undetermined } c ? c.Reason : "alt rezultat";
        const string note = " (Windows a fost actualizat pe 2026-10-14 09:15 UTC, iar atunci jurnalele încep din nou: lipsa de dinainte nu arată o curățare)";
        Assert.Contains("începe după o constatare gravă, din 2026-10-09 09:15 UTC" + note, Of(Confirmed));
        Assert.Contains("începe după o constatare gravă, din 2026-10-09 09:15 UTC", Of(null));
        Assert.DoesNotContain("actualizat", Of(null) + Of(Unconfirmed));
    }

    // ---- Prefetch ----

    [Fact]
    public void Prefetch_files_deleted_in_the_journal_stay_detected_and_the_removal_of_Windows_old_is_named()
    {
        AntiForensicCheck Of(WindowsRefresh? w, DateTimeOffset at) => AntiForensics.Evaluate([Row("USN", at, "", ("FileName", "APEL.EXE-1.pf"), ("Reason", "File delete | Close"))], [], windows: w).Single(c => c.Id == "AF06");
        Assert.All([Of(Confirmed, Update.AddDays(10)), Of(Confirmed, Update.AddDays(-1)), Of(Unconfirmed, Update.AddDays(10)), Of(null, Update.AddDays(10))], c => Assert.Equal(AntiForensicResult.Detected, c.Result));
        Assert.Contains("folderul Windows.old, cu fișierele de dinainte, este șters de Windows după un timp, deci unele ștergeri de după acea zi pot fi ale lui", Of(Confirmed, Update.AddDays(10)).Reason);
        Assert.DoesNotContain("Windows.old", Of(Confirmed, Update.AddDays(-1)).Reason + Of(Unconfirmed, Update.AddDays(10)).Reason + Of(null, Update.AddDays(10)).Reason);
    }

    [Fact]
    public void The_story_of_the_sources_names_a_confirmed_update_only()
    {
        var m = LogAnalyzer.Dfir.Coverage.CoverageMatrix.Unknown(LogAnalyzer.Dfir.Windows.Parsers.WindowsParsers.Registry.Descriptors);
        Assert.Equal(LogAnalyzer.Dfir.Coverage.CoverageStory.Lines(m), LogAnalyzer.Dfir.Coverage.CoverageStory.Lines(m, Confirmed));   // nothing was read: nothing is explained
        var read = LogAnalyzer.Dfir.Coverage.CoverageMatrix.Build(new([new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "x", SourceType = "system_hive", StoredPath = "x", OriginalName = "x" }],
            [new ParseResult { EvidenceId = "EV-1", Parser = "SystemHiveExecutionParser", ParserVersion = "1", Status = EvidenceStatus.Success }], [], [], LogAnalyzer.Dfir.Windows.Parsers.WindowsParsers.Registry.Descriptors));
        Assert.Contains(LogAnalyzer.Dfir.Coverage.CoverageStory.Lines(read, Confirmed), l => l.StartsWith(Why + " jurnalele, fișierele Prefetch", StringComparison.Ordinal));
        Assert.DoesNotContain(LogAnalyzer.Dfir.Coverage.CoverageStory.Lines(read, Unconfirmed), l => l.Contains("actualizat"));
    }

    // ---- the other findings ----

    [Fact]
    public void A_finding_from_before_a_confirmed_update_says_that_the_traces_missing_beside_it_were_made_anew()
    {
        static Finding F(string rule, DateTimeOffset at, string mitre = "", string category = "Execution") => new()
        { FindingId = "F-" + rule, RuleId = rule, Title = "t", Description = "d", FirstSeenUtc = at, Severity = Severity.High, MitreTechniqueId = mitre, Category = category };
        List<Finding> Said(IEnumerable<TimelineEvent> confirming)
        {
            var now = new TimelineEvent { Source = WindowsHistoryReader.EventSource, EvidenceId = "EV-1", Provider = "Windows 11 Pro 25H2 (26200)", Summary = "x", Time = Timestamp.FromUtc(Update.UtcDateTime, "", "t"), TimeSemantics = WindowsHistoryReader.Meaning, Locator = @"SOFTWARE\k\InstallDate" };
            List<Finding> all = [F("EXEC-USERPATH", Update.AddDays(-3)), F("EXEC-USERPATH", Update.AddDays(3)), F("LOG-TAMPER", Update.AddDays(-3), "T1070.001", "Defense Evasion"), F("USN-JOURNAL-DELETED", Update.AddDays(-3)), F("MEDIA-TRACES-DELETED", Update.AddDays(-3)),
                F("DEF-HISTORY-ONLY", Update.AddDays(-3), "", "Defense Evasion")];
            WindowsHistory.From([now, .. confirming], []).Say(all);
            return all;
        }
        var said = Said(WindowsHistoryTests.Tasks(40, Update.UtcDateTime));
        Assert.StartsWith("Lipsa altor urme din acea zi nu arată o curățare: după faptă, pe 2026-10-14 09:15 UTC, Windows a fost instalat, iar atunci jurnalele, fișierele Prefetch, setupapi.dev.log, cheile dispozitivelor USB",
            Assert.Single(said[0].Limitations));
        Assert.Equal(Severity.High, said[0].Severity);
        Assert.All(said.Skip(1), f => Assert.Empty(f.Limitations));
        Assert.All(Said([]), f => Assert.Empty(f.Limitations));
        // a detection that is only older than the log is told so; one erased from the log (high) is not explained
        var old = new Finding { FindingId = "F-9", RuleId = "DEF-HISTORY-ONLY", Title = "t", Description = "d", FirstSeenUtc = Update.AddDays(-3), Severity = Severity.Low, Category = "Defense Evasion" };
        WindowsHistory.From([new() { Source = WindowsHistoryReader.EventSource, EvidenceId = "EV-1", Provider = "Windows", Summary = "x", Time = Timestamp.FromUtc(Update.UtcDateTime, "", "t"), Locator = @"SOFTWARE\k\InstallDate" }, .. WindowsHistoryTests.Tasks(40, Update.UtcDateTime)], []).Say([old]);
        Assert.Single(old.Limitations);
    }
}
