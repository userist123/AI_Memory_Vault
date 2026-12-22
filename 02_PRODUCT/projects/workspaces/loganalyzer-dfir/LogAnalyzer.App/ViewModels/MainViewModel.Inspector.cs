using System;
using System.Collections.Generic;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.Views;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the inspector, the raw-alert window and the anomaly list write about a time, a computer and the values found in a text.</summary>
    public partial class MainViewModel
    {
        internal const string UnknownMachine = "necunoscut";

        /// <summary>UTC like the event grids, labelled; „fără oră” when the evidence has none.</summary>
        internal static string EvidenceTime(DateTime time) => time.Ticks == 0 ? EventTimeText.Unknown : DateDisplay.Utc(time) + " UTC";

        /// <summary>The computer named by the alert's own events, never the analyst's computer.</summary>
        internal static string MachineOf(DetectedIssue alert) => alert.RelatedEvents?.Find(e => !string.IsNullOrWhiteSpace(e.MachineName))?.MachineName ?? UnknownMachine;

        /// <summary>The same extraction as the session exports (<see cref="SessionIndicators"/>).</summary>
        internal static IReadOnlyList<IocItem> InspectorIndicators(string message) => SessionIndicators.Collect([new DetectedIssue { Explanation = message }]).Indicators;
    }
}
