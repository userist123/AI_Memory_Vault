using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LogAnalyzer.Core.Models
{
    public enum AlertStatus { Nouă, Investigare, Confirmată, FalsPozitiv }

    public partial class DetectedIssue : ObservableObject
    {
        [ObservableProperty] private string _title = string.Empty;
        [ObservableProperty] private string _severity = "Low";
        [ObservableProperty] private string _explanation = string.Empty;
        /// <summary>The alert in plain words (owner 2026-11-06): when, on which computer, who, what; no codes or attack-tool jargon. "" = only the title.</summary>
        [ObservableProperty] private string _plain = string.Empty;
        [ObservableProperty] private string _mitreTacticName = string.Empty;
        [ObservableProperty] private string _mitreTechniqueId = string.Empty;
        [ObservableProperty] private string _complianceTag = string.Empty;
        [ObservableProperty] private bool _isVerified;
        [ObservableProperty] private AlertStatus _status = AlertStatus.Nouă;
        [ObservableProperty] private string _sessionFileHashes = string.Empty;
        /// <summary>True for the synthetic alert raised by the "test alert" message; it is not a detection and must never be counted or reported as one.</summary>
        [ObservableProperty] private bool _isTestAlert;
        
        public List<ParsedEvent> RelatedEvents { get; set; } = new();

        /// <summary>How many events matched; more than <see cref="RelatedEvents"/> when the list is capped (<see cref="EventMatches.Cap"/>). 0 = not from events.</summary>
        public int MatchCount { get; set; }

        private DateTime? _createdAt;

        /// <summary>
        /// When what the alert reports happened: the value set by its source, else the time of its first dated event; <c>default</c> = unknown
        /// („fără oră”). Never the time of the analysis.
        /// </summary>
        public DateTime CreatedAt
        {
            get => _createdAt ?? EventTimeText.ToUtc(RelatedEvents?.Where(e => e.TimeCreated != default).Select(e => EventTimeText.ToUtc(e.TimeCreated)).DefaultIfEmpty().Min() ?? default);
            set => SetProperty(ref _createdAt, value);
        }

        /// <summary>A grid row's name for UI Automation (lab VM 2026-11-06 read „LogAnalyzer.Core.Models.DetectedIssue”).</summary>
        public override string ToString() => $"{Severity}: {Title}";
    }
}