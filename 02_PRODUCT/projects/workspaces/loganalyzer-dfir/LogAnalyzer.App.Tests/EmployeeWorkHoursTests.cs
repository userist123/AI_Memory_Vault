using System;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Working hours are personal data: a duration exists only between two real events, otherwise „necunoscut” with what is missing.</summary>
public sealed class EmployeeWorkHoursTests
{
    private static readonly DateTime Day = new(2026, 3, 2, 8, 0, 0, DateTimeKind.Local);

    private static ParsedEvent E(int id, double hour, string user = "user", string logonId = "0x1", int type = 2, string linked = "0x0") => new()
    {
        EventId = id, TimeCreated = Day.AddHours(hour), MachineName = "LAB-PC",
        XmlData = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><EventData>"
            + $"<Data Name='SubjectUserName'>LAB-PC$</Data><Data Name='TargetUserName'>{user}</Data><Data Name='TargetLogonId'>{logonId}</Data>"
            + (id == 4624 || id == 4634 ? $"<Data Name='LogonType'>{type}</Data>" : "")
            + (id == 4624 ? $"<Data Name='TargetLinkedLogonId'>{linked}</Data>" : "") + "</EventData></Event>",
    };

    private static EmployeeSessionActivity[] Run(params ParsedEvent[] e) => new EmployeeActivityAuditEngine().AnalyzeWorkHours(e).ToArray();

    [Fact]
    public void A_logon_without_a_logoff_in_the_log_is_not_called_open_and_has_unknown_hours()
    {
        var r = Assert.Single(Run(E(4624, 0), E(4800, 3)));
        Assert.Null(r.ActiveHours);
        Assert.Null(r.LogoffTime);
        Assert.Equal(("Fără delogare", "fără delogare în jurnal"), (r.SessionStatus, r.LogoffText));   // a log of last month does not show what is open now
        Assert.Equal("necunoscut", r.HoursText);
        Assert.Contains("4634/4647", r.SourceNote);
    }

    [Fact]
    public void Nothing_known_is_never_eight_hours()
    {
        var r = Assert.Single(Run(E(4634, 0), E(4800, 30)));
        Assert.Null(r.ActiveHours);
        Assert.Contains("4624", r.SourceNote);
    }

    [Fact]
    public void A_long_session_keeps_its_real_length_and_each_pair_is_one_row()
    {
        var r = Run(E(4624, 0), E(4634, 30), E(4624, 48, logonId: "0x2"), E(4647, 50, logonId: "0x2"), E(4634, 50, logonId: "0x2"));
        Assert.Equal(new double?[] { 30, 2 }, r.Select(x => x.ActiveHours).ToArray());
    }

    [Fact]
    public void Network_logons_and_the_elevated_twin_are_not_extra_sessions()
    {
        var r = Assert.Single(Run(E(4624, 0, type: 3, logonId: "0x9"), E(4624, 1, logonId: "0x1", linked: "0x2"), E(4624, 1, logonId: "0x2", linked: "0x1"), E(4634, 2, logonId: "0x1"), E(4634, 20, logonId: "0x9", type: 3)));
        Assert.Equal(1, r.ActiveHours);
    }

    [Fact]
    public void Lock_pairs_give_the_locked_time_and_a_lone_lock_gives_none()
    {
        Assert.Equal(1, Assert.Single(Run(E(4624, 0), E(4800, 4), E(4801, 5), E(4634, 9))).LockedHours);
        Assert.Null(Assert.Single(Run(E(4624, 0), E(4800, 4), E(4634, 9))).LockedHours);
        var onlyLocks = Assert.Single(Run(E(4801, 1), E(4800, 3)));
        Assert.Equal(2, onlyLocks.ActiveHours);
        Assert.Contains("4801", onlyLocks.SourceNote);
    }
}
