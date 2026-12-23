using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// With a case open the alerts are its findings, and the engines of the session read the same events again. What they add to a score must not count an event
    /// a finding already tells. An event is the same when its id, its computer and its time are.
    /// </summary>
    public static class CaseOverlap
    {
        public static List<ParsedEvent> NotInAFinding(IEnumerable<ParsedEvent> events, IEnumerable<DetectedIssue> findings)
        {
            static (int, string, DateTime) Key(ParsedEvent e) => (e.EventId, (e.MachineName ?? "").ToUpperInvariant(), EventTimeText.ToUtc(e.TimeCreated));
            var told = findings.SelectMany(f => f.RelatedEvents).Where(e => e.TimeCreated != default).Select(Key).ToHashSet();
            return events.Where(e => e.TimeCreated == default || !told.Contains(Key(e))).ToList();
        }

        /// <summary>The same place, when a case is open and the pages show loaded files instead of it.</summary>
        public const string LoadedFiles = " Surse: fișierele încărcate în pagini, nu cazul deschis.";

        /// <summary>What the summary of the risk page adds with a case on the pages: where the numbers come from.</summary>
        public static string Sources(int findings, int eventsInFindings) =>
            $" Surse: constatările cazului deschis ({LogAnalyzer.Dfir.Language.RoText.Number(findings)}) și analiza evenimentelor din copiile EVTX ale cazului. " +
            $"Evenimentele deja cuprinse într-o constatare ({LogAnalyzer.Dfir.Language.RoText.Number(eventsInFindings)}) nu sunt numărate a doua oară în scor.";
    }
}
