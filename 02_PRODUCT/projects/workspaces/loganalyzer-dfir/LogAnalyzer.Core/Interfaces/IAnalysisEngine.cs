using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Interfaces
{
    public interface IAnalysisEngine
    {
        IEnumerable<DetectedIssue> AnalyzeEvents(IEnumerable<ParsedEvent> events);
        /// <summary>The alerts of stored rows that are read from the oldest on, told in the order in which the pages list the rows: the newest first.</summary>
        IEnumerable<DetectedIssue> AnalyzeStored(IEnumerable<ParsedEvent> oldestFirst) => AnalyzeEvents(oldestFirst.Reverse());
        IEnumerable<DetectedIssue> AnalyzeRegistry(IEnumerable<RegistryArtifact> artifacts);
    }
}