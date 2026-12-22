using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Details;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The event corpus of the detail sheet is one static: these tests do not run beside the others that set it.</summary>
[CollectionDefinition("Y2 event corpus", DisableParallelization = true)]
public sealed class Y2EventCorpusCollection;

/// <summary>Related events: only values of the same kind relate two events; the System part relates nothing.</summary>
[Collection("Y2 event corpus")]
public sealed class Y2RelatedEventsTests
{
    private static readonly DateTime At = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

    private static ParsedEvent Ev(int id, int minute, string system, string data, string machine = "LAB-PC") => new()
    {
        EventId = id, TimeCreated = At.AddMinutes(minute), MachineName = machine, Message = "m",
        XmlData = $"<Event><System>{system}</System><EventData>{data}</EventData></Event>",
    };

    private static string D(string name, string value) => $"<Data Name=\"{name}\">{value}</Data>";

    private static List<ParsedEvent> Related(ParsedEvent of, params ParsedEvent[] others)
    {
        var before = DetailSheetBuilder.EventCorpus;
        DetailSheetBuilder.EventCorpus = () => [of, .. others];
        try { return DetailSheetBuilder.Build(of).Related.Select(r => (ParsedEvent)r.Source).ToList(); }
        finally { DetailSheetBuilder.EventCorpus = before; }
    }

    [Fact]
    public void A_process_id_is_not_found_in_the_level_of_another_event()
    {
        var sysmon = Ev(1, 0, "<EventID>1</EventID>", D("ProcessId", "4") + D("ParentProcessId", "812"));
        var service = Ev(7036, 1, "<EventID>7036</EventID><Level>4</Level><Task>812</Task>", D("param1", "812") + D("param2", "running"));
        Assert.Empty(Related(sysmon, service));
    }

    [Fact]
    public void Values_of_the_same_kind_relate_two_events_also_written_differently()
    {
        var created = Ev(4688, 0, "", D("NewProcessId", "0x1a4") + D("SubjectLogonId", "0x5a1b2") + D("NewProcessName", @"C:\t\m.exe"));
        var network = Ev(3, 1, "", D("ProcessId", "420") + D("Image", @"C:\t\other.exe"));
        var logoff = Ev(4634, 2, "", D("TargetLogonId", "0x5A1B2"));
        var file = Ev(11, 3, "", D("TargetFilename", @"C:\t\m.exe"));
        var elsewhere = Ev(4634, 2, "", D("TargetLogonId", "0x5a1b2") + D("ProcessId", "420"), "LAB-PC-2");
        var unrelated = Ev(5, 2, "", D("Level", "420") + D("TargetUserName", "0x5a1b2"));
        Assert.Equal([network, logoff, file], Related(created, network, logoff, file, elsewhere, unrelated));
    }

    [Fact]
    public void An_account_and_an_address_are_compared_with_their_own_kind()
    {
        var logon = Ev(4624, 0, "", D("TargetUserName", "ion") + D("IpAddress", "::ffff:10.0.0.7"));
        var sysmon = Ev(1, 1, "", D("User", @"LAB\ion"));
        var connection = Ev(3, 2, "", D("SourceIp", "10.0.0.7"));
        var noise = Ev(3, 2, "", D("WorkstationName", "ion") + D("Image", "10.0.0.7"));
        Assert.Equal([sysmon, connection], Related(logon, sysmon, connection, noise));
    }
}
