using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester P3-3: after an accepted remote session, or with a program from an unusual place running under the same account, an act of the account need not be of the one at the keyboard.</summary>
public sealed class OtherHandsTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private const string Opening = "Fapta poate să nu fie a omului de la calculator: ";

    private static Finding Act(double? minute, string user = @"FIRMA\ana.pop", string rule = "TEST", string what = "a șters un document", string process = "", string id = "F-0009", string host = "") => new()
    {
        FindingId = id, RuleId = rule, Title = "t", Description = "x", Severity = Severity.Medium, User = user, Host = host, PlainWhat = what, Process = process, Limitations = ["altă limită"],
        FirstSeenUtc = minute is { } m ? T0.AddMinutes(m) : null, LastSeenUtc = minute is { } n ? T0.AddMinutes(n) : null,
    };

    private static Finding Program(double minute, string user = "ana.pop", string what = "Fișierul „factura.pdf.exe” a rulat", string host = "") => Act(minute, user, "EXEC-DISGUISED-NAME", what, @"C:\Users\user\Downloads\factura.pdf.exe", "F-0003", host);
    private static TimelineEvent Tool(double minute, string kind, string accepted = "da", string direction = "Incoming", string end = "") => Row("Artifact:AnyDeskTrace", minute, f: [("Tool", "AnyDesk"), ("Kind", kind), ("Direction", direction), ("Accepted", accepted), ("End Time UTC", end)]);
    private static TimelineEvent Rdp(double minute, string account, string id = "0x77") => Sec(4624, minute, ("TargetUserName", account), ("LogonType", "10"), ("TargetLogonId", id));

    private static string Limit(Finding f, IEnumerable<Finding> others, params TimelineEvent[] t)
    {
        OtherHands.Say([.. others, f], t);
        Assert.Equal("altă limită", f.Limitations[^1]);
        return Assert.Single(f.Limitations.SkipLast(1).DefaultIfEmpty(""));
    }

    private static string At(double minute) => CaseClock.At(T0.AddMinutes(minute), CaseClock.Zone);

    [Fact]
    public void An_act_after_an_accepted_remote_session_can_be_of_the_remote_partner()
    {
        Assert.Equal($"{Opening}o sesiune de la distanță (AnyDesk, {At(10)}) fusese acceptată înainte (sfârșitul ei nu este în jurnale). Jurnalele nu arată cine sau ce a făcut-o.", Limit(Act(20), [], Tool(10, "AcceptedFrom")));
        Assert.Equal($"{Opening}o sesiune de la distanță (AnyDesk, {At(10)}) fusese acceptată înainte. Jurnalele nu arată cine sau ce a făcut-o.", Limit(Act(20), [], Tool(10, "AcceptedFrom"), Tool(30, "SessionEnded", "necunoscut", "necunoscută")));
        // before the session, after its end, a session only asked for or started from here: nothing is said
        Assert.Equal("", Limit(Act(5), [], Tool(10, "AcceptedFrom")));
        Assert.Equal("", Limit(Act(40), [], Tool(10, "AcceptedFrom"), Tool(30, "SessionEnded", "necunoscut", "necunoscută")));
        Assert.Equal("", Limit(Act(40), [], Tool(10, "IncomingSession", end: T0.AddMinutes(30).ToString("o"))));
        Assert.Equal("", Limit(Act(20), [], Tool(10, "IncomingSessionRequest", "necunoscut"), Tool(11, "IncomingSession", direction: "Outgoing")));
        Assert.Equal("", Limit(Act(17 * 60 + 10), [], Tool(10, "AcceptedFrom")));
    }

    /// <summary>Review R19B, 6: the end of a session on another computer closed the one that was still open here, and nothing was said about other hands.</summary>
    [Theory]
    [InlineData("LAB-A", false)]
    [InlineData("LAB-B", true)]
    public void A_session_is_closed_only_by_its_end_on_the_same_computer(string endedOn, bool stillOpen)
    {
        static TimelineEvent On(string host, TimelineEvent e) => new() { Time = e.Time, Source = e.Source, EventId = e.EventId, EvidenceId = "EV-" + host, Locator = e.Locator, Summary = e.Summary, Host = host, Fields = e.Fields };
        foreach (var (start, end) in new[] { (Tool(5, "AcceptedFrom"), Tool(8, "SessionEnded", "necunoscut", "necunoscută")), (Rdp(5, "ana.pop"), Sec(4634, 8, ("TargetLogonId", "0x77"))) })
            Assert.Equal(stillOpen, Limit(Act(20, host: "LAB-A"), [], On("LAB-A", start), On(endedOn, end), On("LAB-B", Sys(6005, -30, "EventLog"))).Contains("fusese acceptată înainte (sfârșitul ei nu este în jurnale)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_remote_desktop_session_is_of_its_own_account_until_its_logoff()
    {
        Assert.StartsWith($"{Opening}o sesiune de la distanță (Desktop la distanță, {At(10)}) fusese acceptată înainte (sfârșitul ei nu este în jurnale). ", Limit(Act(20), [], Rdp(10, "ana.pop")));
        Assert.Equal("", Limit(Act(20), [], Rdp(10, "ion.popescu")));
        Assert.Equal("", Limit(Act(20), [], Rdp(10, "ana.pop"), Sec(4634, 15, ("TargetUserName", "ana.pop"), ("TargetLogonId", "0x77"))));
        Assert.Equal("", Limit(Act(20), [], Sec(4624, 10, ("TargetUserName", "ana.pop"), ("LogonType", "2"), ("TargetLogonId", "0x77"))));
    }

    [Fact]
    public void An_act_after_a_program_from_an_unusual_place_can_be_of_the_program()
    {
        Assert.Equal($"{Opening}programul „factura.pdf.exe” (F-0003) fusese pornit înainte sub același cont. Jurnalele nu arată cine sau ce a făcut-o.", Limit(Act(20), [Program(10)]));
        Assert.Equal($"{Opening}o sesiune de la distanță (AnyDesk, {At(5)}) fusese acceptată înainte (sfârșitul ei nu este în jurnale), iar programul „factura.pdf.exe” (F-0003) fusese pornit înainte sub același cont. Jurnalele nu arată cine sau ce a făcut-o.",
            Limit(Act(20), [Program(10)], Tool(5, "AcceptedFrom")));
        Assert.Equal("", Limit(Act(5), [Program(10)]));
        Assert.Equal("", Limit(Act(20, "ion.popescu"), [Program(10)]));
        Assert.Equal("", Limit(Act(20), [Program(10, what: "Pe un suport amovibil a fost văzut programul „factura.pdf.exe”; nu este dovedit că a rulat")]));
        // the program of another computer of the case is not of this one
        Assert.Equal("", Limit(Act(20, host: "LAB-WS01"), [Program(10, host: "LAB-WS02")]));
        Assert.NotEqual("", Limit(Act(20, host: "LAB-WS01"), [Program(10, host: "lab-ws01")]));
        // the start of the same program is not an act of the program
        Assert.Equal("", Limit(Act(20, process: @"E:\factura.pdf.exe"), [Program(10)]));
    }

    [Fact]
    public void Without_the_hour_of_the_act_it_is_only_said_that_they_are_in_the_case()
    {
        Assert.Equal($"{Opening}o sesiune de la distanță (AnyDesk, {At(10)}) a fost acceptată pe acest calculator, iar programul „factura.pdf.exe” (F-0003) a fost pornit pe acest calculator; ora faptei nu este înregistrată. Jurnalele nu arată cine sau ce a făcut-o.",
            Limit(Act(null, ""), [Program(10)], Tool(10, "AcceptedFrom")));
    }

    [Fact]
    public void What_is_not_told_of_an_account_gets_no_such_limit_and_it_is_said_once()
    {
        Assert.Equal("", Limit(Act(20, what: "Windows a oprit antivirusul"), [], Tool(10, "AcceptedFrom")));
        Assert.Equal("", Limit(Act(20, rule: "REMOTE-TOOL-EXECUTED", what: "a pornit unealta de acces de la distanță"), [], Tool(10, "AcceptedFrom")));
        var f = Act(20);
        OtherHands.Say([f], [Tool(10, "AcceptedFrom")]);
        OtherHands.Say([f], [Tool(10, "AcceptedFrom")]);
        Assert.Equal(2, f.Limitations.Count);
    }

    /// <summary>The demonstration: AnyDesk was accepted on the second day, the command of deletion has no hour.</summary>
    [Fact]
    public void In_the_demonstration_the_deletion_command_can_be_of_the_remote_partner()
    {
        Finding Copy(Finding f) => new() { FindingId = f.FindingId, RuleId = f.RuleId, Title = f.Title, Description = f.Description, Severity = f.Severity, User = f.User, Host = f.Host, Process = f.Process, File = f.File, PlainWhat = f.PlainWhat, FirstSeenUtc = f.FirstSeenUtc, LastSeenUtc = f.LastSeenUtc };
        var copies = demo.Result.Findings.Select(Copy).ToList();
        OtherHands.Say(copies, demo.Result.Timeline);
        // the two of the tester: the scheduled task, made two minutes after the program, and the archive, after the session
        Assert.Equal([$"{Opening}programul „SINCRONIZARE-DEMO.EXE” (F-0007) fusese pornit înainte sub același cont. Jurnalele nu arată cine sau ce a făcut-o."], copies.Single(f => f.RuleId == "PERSIST-TASK").Limitations);
        Assert.Matches("^Fapta poate să nu fie a omului de la calculator: o sesiune de la distanță \\(AnyDesk, .+\\) fusese acceptată înainte \\(sfârșitul ei nu este în jurnale\\), iar programul „SINCRONIZARE-DEMO.EXE” \\(F-0007\\) ",
            Assert.Single(copies.Single(f => f.RuleId == "MEDIA-COPY-COMMAND").Limitations));
        Assert.Equal(["FILE-DELETE-COMMAND", "MEDIA-COPY-COMMAND", "PERSIST-TASK"], copies.Where(f => f.Limitations.Count > 0).Select(f => f.RuleId).Order());
        var command = copies.Single(f => f.RuleId == DeletionFindings.RuleId);
        Assert.Contains("o sesiune de la distanță (AnyDesk, ", Assert.Single(command.Limitations));
        Assert.Contains("; ora faptei nu este înregistrată.", command.Limitations[0]);
        Assert.All(copies, f => Assert.InRange(f.Limitations.Count, 0, 1));
        // the sentence that Windows, a file or an antivirus begins blames no account
        Assert.All(copies.Where(f => f.PlainWhat.Length > 0 && char.IsUpper(f.PlainWhat[0])), f => Assert.Empty(f.Limitations));
    }
}
