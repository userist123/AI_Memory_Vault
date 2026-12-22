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

        partial void OnSelectedTargetTypeChanged(string value)
        {
            OnPropertyChanged(nameof(IsCollectionNameTyped));
            OnPropertyChanged(nameof(CollectionTargetLine));
            OnPropertyChanged(nameof(CollectionScopeText));
        }

        partial void OnCollectionHostnameChanged(string value) => OnPropertyChanged(nameof(CollectionTargetLine));
    }
}
