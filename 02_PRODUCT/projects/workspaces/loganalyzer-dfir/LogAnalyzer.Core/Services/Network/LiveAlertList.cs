using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services.Network
{
    /// <summary>
    /// The length of the live alert list. When it is full, the row that leaves is the oldest of the lowest severity, so that a flood of small alerts cannot push a grave one
    /// out of sight; what left is counted by severity and said on the page.
    /// </summary>
    public sealed class LiveAlertList(int max)
    {
        private static readonly string[] Levels = ["Info", "Low", "Medium", "High", "Critical"];
        private readonly int[] _removed = new int[Levels.Length];

        public int Removed => _removed.Sum();

        public void Reset() => System.Array.Clear(_removed);

        private static int Rank(DetectedIssue alert) => alert.Severity?.ToLowerInvariant() switch { "critical" => 4, "high" => 3, "medium" => 2, "low" => 1, _ => 0 };

        /// <param name="newestFirst">The list of the page: a new alert is inserted at its start.</param>
        public void Trim(IList<DetectedIssue> newestFirst)
        {
            int excess = newestFirst.Count - max;
            for (int rank = 0; rank < Levels.Length && excess > 0; rank++)
                for (int i = newestFirst.Count - 1; i >= 0 && excess > 0; i--)
                {
                    if (Rank(newestFirst[i]) != rank) continue;
                    newestFirst.RemoveAt(i);
                    _removed[rank]++;
                    excess--;
                }
        }

        /// <summary>The start of <see cref="Note"/>, by which a status line that holds an older one is recognised.</summary>
        public const string NoteStart = "Lista de alerte este plină";

        public string Note => Removed == 0 ? "" :
            $"{NoteStart} (cel mult {RoText.Number(max)}): au fost scoase din ea {RoText.Count(Removed, "alertă", "alerte")}, întâi cele cu gravitatea cea mai mică și, între ele, cele mai vechi. " +
            $"Scoase după gravitate: {string.Join(", ", Levels.Select((level, rank) => (level, count: _removed[rank])).Reverse().Where(l => l.count > 0).Select(l => $"{ExportText.Severity(l.level)}: {RoText.Number(l.count)}"))}.";
    }
}
