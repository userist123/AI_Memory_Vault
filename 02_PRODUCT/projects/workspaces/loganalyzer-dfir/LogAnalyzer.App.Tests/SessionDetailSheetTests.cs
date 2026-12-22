using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Details;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 6: the detail sheet compares and shows times in UTC, and calls its own explanation its own.</summary>
public sealed class SessionDetailSheetTests
{
    [Fact]
    public void Related_events_are_found_whatever_the_kind_of_their_times_and_say_utc()
    {
        var utc = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
        static ParsedEvent Ev(DateTime t) => new() { EventId = 4624, TimeCreated = t, Message = "m", XmlData = "<Event><EventData><Data Name=\"TargetUserName\">ion</Data></EventData></Event>" };
        var first = Ev(utc);
        var other = Ev(utc.AddMinutes(1).ToLocalTime());
        var before = DetailSheetBuilder.EventCorpus;
        DetailSheetBuilder.EventCorpus = () => [first, other];
        try
        {
            var sheet = DetailSheetBuilder.Build(first);
            Assert.Equal(utc.AddMinutes(1), Assert.Single(sheet.Related).TimeUtc);
            Assert.Contains("2026-03-01 10:01:00 UTC", sheet.ToPlainText());
            Assert.Contains("printre cele 2 evenimente", sheet.ToPlainText());
            var line = DetailSheetBuilder.Build(new TimelineItem { Timestamp = utc, Description = "d" });
            Assert.Equal(2, line.Related.Count);
        }
        finally { DetailSheetBuilder.EventCorpus = before; }
    }

    [Fact]
    public void The_application_s_own_explanation_is_not_called_external()
    {
        var own = DetailSheetBuilder.Build(new ParsedEvent { EventId = 4625, OfficialDescription = "Text scris de aplicație.", PotentialCriticality = "Brute Force (T1110)" });
        Assert.Contains("Explicația aplicației: Text scris de aplicație.", own.Meaning);
        Assert.DoesNotContain(own.Meaning, m => m.Contains("sursa externă"));
        var kb = DetailSheetBuilder.Build(new ParsedEvent { EventId = 4625, OfficialDescription = "From the knowledge base.", ReferenceUrl = "https://learn.microsoft.com/x" });
        Assert.Contains(kb.Meaning, m => m.StartsWith("Descriere din sursa externă"));
    }
}
