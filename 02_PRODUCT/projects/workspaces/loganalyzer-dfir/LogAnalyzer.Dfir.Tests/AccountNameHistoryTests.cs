using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>One account that changed its name, and one person written with and without the domain.</summary>
public sealed class AccountNameHistoryTests
{
    private const string Admin = "S-1-5-21-1-2-3-500";
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static DateTimeOffset At(int day) => new(2026, 12, day, 9, 0, 0, TimeSpan.Zero);

    private static TimelineEvent Privilege(int day, string name, string sid = Admin, string domain = "LAB") => new()
    {
        Time = new Timestamp(At(day), "", "test"), Source = "EventLog:Security", EvidenceId = "EV", EventId = "4672", Host = "LAB-PC", Summary = "x",
        Fields = new() { ["SubjectUserSid"] = sid, ["SubjectUserName"] = name, ["SubjectDomainName"] = domain },
    };

    private static Finding F(string id, string user, int day, string what = "a rulat un script") => new()
    {
        FindingId = id, RuleId = "ANY", Title = "t", Description = "x", Severity = Severity.Medium, User = user, Host = "LAB-PC", PlainWhat = what,
        FirstSeenUtc = At(day), LastSeenUtc = At(day),
    };

    private static IReadOnlyList<PersonStory> People(Func<string, string?> sids, params Finding[] fs) =>
        PeopleStory.Build(fs, null, f => PlainStory.Tell(f, null, Utc, sids), sids);

    [Fact]
    public void A_renamed_account_is_named_as_it_was_then_with_the_present_name_and_is_one_paragraph()
    {
        var sids = AccountResolver.FromEvents([Privilege(10, "packer"), Privilege(12, "Administrator"), Privilege(20, "runneradmin")]);
        var people = People(sids, F("1", Admin, 11), F("2", "runneradmin", 21), F("3", "packer", 10));
        var person = Assert.Single(people);
        Assert.Equal("Contul „runneradmin”", person.Heading);
        Assert.Equal(3, person.Lines.Count);
        Assert.Contains("cineva, folosind contul „runneradmin” (pe atunci „packer”), a rulat", PlainStory.Tell(F("1", Admin, 11), null, Utc, sids));
        Assert.DoesNotContain("pe atunci", PlainStory.Tell(F("2", Admin, 21), null, Utc, sids));
    }

    [Fact]
    public void Two_names_that_mix_in_time_or_an_ordinary_sid_without_a_rename_stay_unresolved()
    {
        Assert.Null(AccountResolver.FromEvents([Privilege(10, "ion"), Privilege(11, "maria"), Privilege(12, "ion")])(Admin));
        Assert.Null(AccountResolver.FromEvents([Privilege(10, "ion", "S-1-5-21-1-2-3-1001"), Privilege(11, "maria", "S-1-5-21-1-2-3-1001")])("S-1-5-21-1-2-3-1001"));
    }

    [Fact]
    public void A_short_name_joins_the_only_full_account_of_that_name_and_never_one_of_two()
    {
        var one = AccountResolver.FromEvents([Privilege(10, "ana", "S-1-5-21-1-2-3-1001")]);
        Assert.Equal(2, Assert.Single(People(one, F("1", @"LAB\ana", 10), F("2", "ana", 11))).Lines.Count);
        // the events know a second domain for the same short name: nothing is joined
        var two = AccountResolver.FromEvents([Privilege(10, "ana", "S-1-5-21-1-2-3-1001"), Privilege(10, "ana", "S-1-5-21-9-9-9-1001", "LAB-PC")]);
        Assert.Equal(2, People(two, F("1", @"LAB\ana", 10), F("2", "ana", 11)).Count);
        Assert.Equal(3, People(one, F("1", @"LAB\ana", 10), F("2", "ana", 11), F("3", @"ALTUL\ana", 11)).Count);
    }
}
