using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>„Câte evenimente din fiecare fel”: what the Windows logs of a case hold, over every record of the timeline.</summary>
public sealed class EventCountsTests
{
    private const string Auditing = "Microsoft-Windows-Security-Auditing";
    private static readonly DateTimeOffset Start = new(2026, 11, 7, 8, 0, 0, TimeSpan.Zero);
    private static int _record;

    private static TimelineEvent Ev(string id, int minute, string log = "Security", string provider = Auditing, string evidence = "E-1", int? record = null, bool timed = true, DateTimeOffset? at = null)
    {
        var t = at ?? Start.AddMinutes(minute);
        return new TimelineEvent
        {
            Time = timed ? new Timestamp(t, t.ToString("o"), "EVTX SystemTime") : Timestamp.Unknown(""), Source = "EventLog:" + log, EvidenceId = evidence, EventId = id, Provider = provider,
            Host = "LAB-PC", Summary = id, Locator = $"EventRecordID={record ?? Interlocked.Increment(ref _record)}",
        };
    }

    private static TimelineEvent File_() => new() { Time = new Timestamp(Start, "", "none"), Source = "MFT", EvidenceId = "E-9", Summary = "fișier" };

    private static string Row(EventCount r) => string.Join(" | ", r.Log, r.Provider, r.EventId, r.CountText);

    [Fact]
    public void Each_kind_of_event_has_its_number_its_first_and_its_last()
    {
        var c = EventCounts.Build([Ev("4624", 5), Ev("4624", 1), Ev("4624", 9), Ev("4688", 2), Ev("7045", 3, "System", "Service Control Manager"), Ev("1", 4, "System", "Microsoft-Windows-Kernel-General"),
            Ev("1", 6, "System", "Microsoft-Windows-Power-Troubleshooter"), File_(), File_()]);
        Assert.Equal(
        [
            "Jurnalul Securitate | Microsoft-Windows-Security-Auditing | 4624 | 3",
            "Jurnalul Securitate | Microsoft-Windows-Security-Auditing | 4688 | 1",
            "Jurnalul Sistem | Microsoft-Windows-Kernel-General | 1 | 1",
            "Jurnalul Sistem | Microsoft-Windows-Power-Troubleshooter | 1 | 1",   // the same number of another program is another event
            "Jurnalul Sistem | Service Control Manager | 7045 | 1",
        ], c.Rows.Select(Row).Order(StringComparer.Ordinal).OrderByDescending(r => r.EndsWith("| 3", StringComparison.Ordinal)));
        Assert.Equal((Start.AddMinutes(1), Start.AddMinutes(9)), (c.Rows[0].FirstUtc, c.Rows[0].LastUtc));
        Assert.Equal("7 evenimente din 2 jurnale Windows, de 5 feluri. Celelalte rânduri ale cronologiei (2) vin din alte surse, nu din jurnalele Windows.", c.Line);
    }

    [Fact]
    public void A_case_without_logs_says_so()
    {
        Assert.Empty(EventCounts.Build([]).Rows);
        Assert.Equal("Cazul nu are niciun eveniment citit din jurnalele Windows.", EventCounts.Build([File_()]).Line);
        // a log that is there and could not be read is not „no events”
        var broken = new ParseResult { EvidenceId = "E-1", Parser = "EvtxParser", ParserVersion = "1.1", Status = EvidenceStatus.Failed };
        Assert.Equal("Cazul nu are niciun eveniment citit din jurnalele Windows. Un fișier de jurnal nu a putut fi citit deloc (vedeți „Surse lipsă sau incomplete”).", EventCounts.Build([], [broken]).Line);
    }

    [Fact]
    public void What_could_not_be_read_stands_beside_what_was_counted()
    {
        ParseResult[] parsing =
        [
            new() { EvidenceId = "E-1", Parser = "EvtxParser", ParserVersion = "1.1", Records = 2, MalformedRecords = 12, Status = EvidenceStatus.Partial },
            new() { EvidenceId = "E-2", Parser = "MftParser", ParserVersion = "1", Records = 9, MalformedRecords = 70, Status = EvidenceStatus.Partial },
        ];
        Assert.Equal("2 evenimente dintr-un singur jurnal Windows, de un singur fel. Alte înregistrări, cel puțin 12, nu au putut fi citite și nu sunt numărate.", EventCounts.Build([Ev("4624", 0), Ev("4624", 1)], parsing).Line);
    }

    [Fact]
    public void A_record_held_by_two_files_counts_once_and_two_records_of_one_file_count_twice()
    {
        var c = EventCounts.Build([Ev("4624", 0, record: 7), Ev("4624", 0, record: 7, evidence: "E-2"), Ev("4624", 0, record: 8, evidence: "E-2")]);
        Assert.Equal((2L, 1L), (Assert.Single(c.Rows).Count, c.Duplicates));
        Assert.Contains("1 eveniment se află de două ori în fișierele cazului și este numărat o singură dată.", c.Line);
        Assert.Equal(2, Assert.Single(EventCounts.Build([Ev("4624", 0, record: 7), Ev("4624", 0, record: 8)]).Rows).Count);
    }

    [Fact]
    public void A_record_without_a_time_or_with_an_impossible_one_counts_and_moves_neither_the_first_nor_the_last()
    {
        var y1601 = new DateTimeOffset(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var c = EventCounts.Build([Ev("4624", 0, timed: false), Ev("4624", 0, at: y1601), Ev("4624", 3), Ev("4624", 0, at: DateTimeOffset.MaxValue), Ev("4688", 0, timed: false)]);
        Assert.Equal((4L, Start.AddMinutes(3), Start.AddMinutes(3)), (c.Rows[0].Count, c.Rows[0].FirstUtc, c.Rows[0].LastUtc));
        Assert.Equal((1L, null, null), (c.Rows[1].Count, c.Rows[1].FirstUtc, c.Rows[1].LastUtc));
        Assert.Contains("4 evenimente nu au o oră care poate fi folosită: sunt numărate, dar nu schimbă „Prima” și „Ultima”.", c.Line);
    }

    [Fact]
    public void A_million_events_of_invented_kinds_stay_in_bounds()
    {
        var clock = Stopwatch.StartNew();
        var many = new List<TimelineEvent>(1_000_000);
        for (int i = 0; i < 1_000_000; i++) many.Add(new TimelineEvent { Time = new Timestamp(Start, "", "none"), Source = "EventLog:J" + i, EvidenceId = "E-1", EventId = "1", Provider = "P", Summary = "" });
        var c = EventCounts.Build(many);
        Assert.Equal(EventCounts.MaxKinds + 1, c.Rows.Count);
        Assert.Equal(("altele", 990_000L), (c.Rows[^1].Log, c.Rows[^1].Count));
        Assert.Equal(1_000_000, c.Rows.Sum(r => r.Count));
        Assert.Contains("„altele”: 990.000 de evenimente de feluri care nu au mai încăput în cele 10.000 păstrate.", c.Line);
        Assert.Contains("alte 9.500 de feluri, cu 9.500 de evenimente, sunt numai în fișierul CSV", c.Line);
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(2), clock.Elapsed.ToString());
    }

    [Fact]
    public void A_reopened_case_counts_the_same_from_its_timeline_file()
    {
        List<TimelineEvent> events = [Ev("4624", 0, record: 7), Ev("4624", 0, record: 7, evidence: "E-2"), Ev("7045", 2, "System", "Service Control Manager"), Ev("4688", 0, timed: false), File_()];
        var path = Path.Combine(Path.GetTempPath(), "ladfir_e4_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            TimelineCsv.Write(path, events);
            EventCounts made = EventCounts.Build(events), again = EventCounts.Build(TimelineCsv.Read(path));
            Assert.Equal(made.Rows, again.Rows);
            Assert.Equal(made.Line, again.Line);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Names_written_by_an_attacker_are_shown_safely_and_are_no_formula_in_the_file()
    {
        var c = EventCounts.Build([Ev("=1+1", 0, "Jurnal\u202E\nfals", "=cmd|' /C calc'!A0"), Ev("4624", 1, new string('x', 10_000), new string('y', 10_000))]);
        Assert.All(c.Rows, r => Assert.All(new[] { r.Log, r.Channel, r.Provider, r.EventId }, t =>
        {
            Assert.DoesNotContain(t, ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format);
            Assert.True(t.Length < 300, t.Length.ToString());
        }));
        var path = Path.Combine(Path.GetTempPath(), "ladfir_e4_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            c.WriteCsv(path, r => r.EventId == "4624" ? "Autentificare reușită." : "");
            var lines = File.ReadAllLines(path);
            Assert.Equal("Jurnal,Numele jurnalului în Windows,Cine scrie,Cod eveniment,Câte,Ce înseamnă,Prima (UTC),Ultima (UTC)", lines[0]);
            Assert.Equal(4, lines.Length);
            Assert.Contains(lines, l => l.Contains(",'=cmd|", StringComparison.Ordinal) && l.Contains(",'=1+1,1,,", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains(",4624,1,Autentificare reușită.,2026-11-07 08:01:00,2026-11-07 08:01:00", StringComparison.Ordinal));
            Assert.StartsWith("\"Notă: 2 evenimente din 2 jurnale Windows, de 2 feluri.", lines[^1]);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// The table asks what a number means without an event at hand (R29-1: „Volum NTFS montat: un volum fără literă și fără etichetă în eveniment”, whatever the events hold). Every number that the
    /// texts know is asked at every program they know: no sentence may say that something is missing, unknown or empty in „the event”.
    /// </summary>
    [Fact]
    public void The_meaning_of_a_kind_of_event_never_speaks_of_a_field_that_is_missing()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
        var byProvider = ((string Provider, int Id, string Text)[])typeof(EventMeaning).GetField("ByProvider", hidden)!.GetValue(null)!;
        string[] providers = [.. byProvider.Select(p => p.Provider).Distinct(), Auditing, "Security", "Microsoft-Windows-Eventlog", "EventLog", "Service Control Manager", "Microsoft-Windows-Kernel-General", "User32",
            "PowerShell", "Microsoft-Windows-PowerShell", "Microsoft-Windows-Windows Defender", "Microsoft-Windows-Sysmon", "MsiInstaller", "Microsoft Entra SignIn", "Microsoft-Windows-Ntfs", "Alt program"];
        int[] numbers = [.. Enumerable.Range(0, 100_000).Where(n => n < 8_000 || EventMeaning.HasMeaning(n))];
        // words of these texts that speak of the event itself, not of what a record lacks
        var ofTheEvent = new Regex("fără o oprire corectă|(?:rețea|rețeaua) fără fir|sau fără conectivitate|Unul necunoscut poate fura parole");
        var missing = new Regex(@"\bfără\b|\blipse|necunoscut|nu este în eveniment|nu are\b|nu se știe|nu a putut fi citit|„\s*”|""\s*""|«\s*»|—|[:;]\s*[:;,.]|\(\s*\)|\s{2,}|\s[.,;]", RegexOptions.IgnoreCase);
        var wrong = new List<string>();
        int asked = 0;
        foreach (var provider in providers)
            foreach (var number in numbers)
                foreach (var channel in new[] { "Security", "Application" })
                    if (EventInOneSentence.Whole(channel, provider, number.ToString(CultureInfo.InvariantCulture)) is { Length: > 0 } text)
                    {
                        asked++;
                        if (missing.IsMatch(ofTheEvent.Replace(text, "x"))) wrong.Add($"{provider} {number}: {text}");
                    }
        Assert.True(asked > 300, asked.ToString(CultureInfo.InvariantCulture));
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Distinct()));
    }

    [Theory]
    [InlineData("4", "Windows a montat un volum NTFS: din acel moment l-a putut folosi.")]
    [InlineData("142", "Windows a notat spațiul liber al unui volum NTFS.")]
    [InlineData("300", "A început demontarea unui volum NTFS.")]
    [InlineData("303", "Un volum NTFS a fost demontat.")]
    [InlineData("305", "Montarea unui volum NTFS nu a reușit: volumul nu a putut fi folosit atunci.")]
    public void The_events_of_the_volumes_have_a_sentence_of_their_kind(string id, string sentence) =>
        Assert.Equal(sentence, EventInOneSentence.Of("Microsoft-Windows-Ntfs/Operational", "Microsoft-Windows-Ntfs", id));

    /// <summary>The logs of two stations are counted together: the reader is told whose the numbers are (R29-2).</summary>
    [Fact]
    public void The_numbers_of_several_stations_are_told_as_such()
    {
        static TimelineEvent At(string host, int minute)
        {
            var e = Ev("4624", minute);
            return new TimelineEvent { Time = e.Time, Source = e.Source, EvidenceId = e.EvidenceId, EventId = e.EventId, Provider = e.Provider, Host = host, Summary = e.Summary, Locator = e.Locator };
        }
        Assert.Equal("2 evenimente dintr-un singur jurnal Windows, de un singur fel. Jurnalele au 2 nume de stații: LAB-PC și LAB-PC2; numerele sunt ale tuturor la un loc. O stație redenumită apare cu fiecare nume.",
            EventCounts.Build([At("LAB-PC2", 0), At("lab-pc", 1)]).Line);
        Assert.DoesNotContain("nume de stați", EventCounts.Build([At("LAB-PC", 0), At("lab-pc", 1), At("", 2)]).Line);
    }
}
