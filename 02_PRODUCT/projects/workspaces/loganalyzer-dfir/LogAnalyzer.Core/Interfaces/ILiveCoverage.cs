using System.Collections.Generic;

namespace LogAnalyzer.Core.Interfaces
{
    /// <summary>A live source that knows which of its channels it could not watch (empty = all of them are watched).</summary>
    public interface ILiveCoverage
    {
        IReadOnlyList<string> MissingChannels { get; }
    }
}
