using System;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Services.Edition;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>The state of page „Colectare date” (see <see cref="CollectionPlan"/>).</summary>
    public partial class MainViewModel
    {
        [ObservableProperty] private string _collectionResultText = "Colectarea nu a fost pornită.";

        public bool IsCollectionAvailable => Edition.Has(EditionFeature.AuditScriptCollection);
        public bool IsCollectionUnavailable => !IsCollectionAvailable;
        public string CollectionUnavailableText => CollectionPlan.Unavailable;
        public bool IsCollectionNameTyped => CollectionPlan.NameIsTyped(SelectedTargetType);
        public string CollectionTargetLine => !IsCollectionAvailable ? "Colectarea prin script nu există în această ediție"
            : CollectionPlan.TargetLine(SelectedTargetType, CollectionHostname, Environment.MachineName);
        public string CollectionScopeText => CollectionPlan.Scope(SelectedTargetType);

        /// <summary>The classification of the station's case, from its scope (this session's, or the one its case holds), else the level of the station; „Nesetată” only when nobody wrote one.</summary>
        public string CollectionClassification => ClassificationOf(LogAnalyzer.UI.Services.LiveCase.KnownScope, LogAnalyzer.UI.Services.ReportMarking.Proposed).Value;
        public string CollectionClassificationNote => ClassificationOf(LogAnalyzer.UI.Services.LiveCase.KnownScope, LogAnalyzer.UI.Services.ReportMarking.Proposed).Note;

        internal void RefreshCollectionClassification() { OnPropertyChanged(nameof(CollectionClassification)); OnPropertyChanged(nameof(CollectionClassificationNote)); }

        internal static (string Value, string Note) ClassificationOf(LogAnalyzer.Dfir.Model.CaseScope? scope, string stationLevel)
        {
            if (scope is { IsConfirmed: true })
            {
                var level = LogAnalyzer.Dfir.Case.ScopeForm.ClassificationLevels[scope.Classification == LogAnalyzer.Dfir.Model.ClassificationLevel.Classified ? 0 : 1];
                return (string.IsNullOrWhiteSpace(scope.Marking) ? level : $"{level} · {scope.Marking.Trim()}",
                        "Din scopul cazului acestei stații" + (string.IsNullOrWhiteSpace(scope.Marking) ? "; fără marcaj introdus" : ""));
            }
            return stationLevel.Length > 0
                ? (stationLevel, "Nivelul stației, din profilul de proceduri; scopul cazului stației nu este confirmat")
                : ("Nesetată", "Scopul cazului stației nu este confirmat; se cere la primul control sau la prima investigație pe această stație");
        }

        partial void OnSelectedTargetTypeChanged(string value)
        {
            OnPropertyChanged(nameof(IsCollectionNameTyped));
            OnPropertyChanged(nameof(CollectionTargetLine));
            OnPropertyChanged(nameof(CollectionScopeText));
        }

        partial void OnCollectionHostnameChanged(string value) => OnPropertyChanged(nameof(CollectionTargetLine));
    }
}
