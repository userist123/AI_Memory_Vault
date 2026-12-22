using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the analysis of the session is given, and what the result of an import says about the part it did not get.</summary>
    public partial class MainViewModel
    {
        /// <summary>"" when the last analysis took everything; written by the import before its result is told.</summary>
        private string _sessionAnalysisScope = "";

        /// <summary>The events the rules read, by the list of the engine itself, and the registry values.</summary>
        private (List<ParsedEvent> Events, List<RegistryArtifact> Registry) SessionAnalysisInput()
        {
            var ids = AnalysisEngine.EventIds.ToList();
            var events = _databaseService.GetEvents(AnalysisEngine.MaxEvents, 0, null, null, ids).ToList();
            var registry = _databaseService.GetRegistryArtifacts(AnalysisEngine.MaxRegistryValues, 0, null).ToList();
            _sessionAnalysisScope = AnalysisEngine.ScopeText(events.Count, _databaseService.GetEventsCount(null, null, ids), registry.Count, _databaseService.GetRegistryArtifactsCount(null));
            return (events, registry);
        }
    }
}
