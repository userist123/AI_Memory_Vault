using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Core.Services.Details
{
    /// <summary>
    /// „Ce faceți” of an alert: the rules write their procedure inside the explanation, in sentences that begin with „Verificați”. Only those are taken; an alert without one has no procedure.
    /// </summary>
    public static class AlertSteps
    {
        private static readonly Regex SentenceEnd = new(@"(?<=[.!?])\s+(?=[\p{Lu}„])|\r?\n", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        public static string Of(string? explanation) =>
            string.Join(Environment.NewLine, SentenceEnd.Split(explanation ?? "").Select(s => s.Trim()).Where(s => s.StartsWith("Verificați", StringComparison.Ordinal)));
    }
}
