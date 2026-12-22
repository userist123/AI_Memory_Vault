using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.UI.ViewModels
{
    public partial class MainViewModel
    {
        /// <summary>What the last click on a technique or a stage showed, or why it could not.</summary>
        [ObservableProperty] private string _pivotNote = "";
        /// <summary>Where the coverage on the matrix page comes from, or why there is none.</summary>
        [ObservableProperty] private string _mitreCoverageText = "";

        /// <summary>Filters the event list to the events attached to these alerts; without attached events it says so and stays on the page.</summary>
        private void ShowDetectionEvents(IReadOnlyList<DetectedIssue> alerts, string what)
        {
            var events = DetectionPivot.Events(alerts);
            PivotNote = DetectionPivot.Note(alerts.Count, events.Count, what);
            StatusMessage = PivotNote;
            if (events.Count == 0) return;
            SearchEventsText = string.Empty;
            _searchDebounceTimer?.Stop();   // the delayed reload would replace the filtered list
            EvtxCurrentPage = 1;
            EvtxTotalPages = 1;
            Events.Clear();
            Events.AddRange(events);
            // the next reload of the list (search, paging, profile) writes the database count back
            EvtxRowsText = $"{GridPaging.RowsText(1, events.Count, events.Count)} (numai evenimentele alertelor alese)";
            SelectedTabIndex = 1;
        }
    }
}
