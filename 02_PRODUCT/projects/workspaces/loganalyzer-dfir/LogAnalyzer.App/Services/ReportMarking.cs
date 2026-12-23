using System;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// The marking proposed for a document: the one of the confirmed scope, else the level of the station written in the procedure profile, else nothing. One place for every page, so
    /// that a level written once is not forgotten on the next document. It is only a proposal: the page shows it in its own field before anything is printed, and the person can change it.
    /// </summary>
    public static class ReportMarking
    {
        /// <summary>Tests: another level than the one in the profile of the station.</summary>
        internal static Func<string?>? Level { get; set; }

        public static string Proposed
        {
            get
            {
                if (LiveCase.CurrentScope is { IsConfirmed: true } scope && !string.IsNullOrWhiteSpace(scope.Marking)) return scope.Marking.Trim();
                var level = Level is null ? ProfileProvider.Shared.Current?.StationLevel : Level();
                // „neclasificat” is not a marking (decision 21): the scope window refuses it too
                return string.IsNullOrWhiteSpace(level) || SecrecyLevels.IsUnclassifiedMarking(level) ? "" : StationLevelRules.Resolve(level)?.Name ?? level.Trim();
            }
        }
    }
}
