using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Core.Services.Details
{
    /// <summary>
    /// „Ce faceți” of an alert: the rules write their procedure inside the explanation, in sentences that begin with a verb of the kind „Verificați”, „Întrebați”, „Opriți”, „Nu reporniți”, in ones
    /// that begin with „Dacă” and go on with it, or after a colon („… nu dovedește nimic: citiți scriptul”). Only those are taken; an alert without one has no procedure.
    /// </summary>
    public static class AlertSteps
    {
        private const string Verb = @"(?:(?:Verificați|Întrebați|Aflați|Schimbați|Opriți|Izolați|Păstrați|Citiți|Căutați|Închideți|Tratați|Deconectați|Cereți|Copiați)\b|Nu(?:-l|-i|-o)? (?!puteți|aveți|sunteți|știți|vedeți)\p{L}{3,}(?:ați|eți|iți)\b)";
        private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

        private static readonly Regex Quoted = new("„[^”]*”", RegexOptions.CultureInvariant, Limit);
        private static readonly Regex SentenceEnd = new(@"(?<=[.!?])\s+(?=[\p{Lu}„])|\r?\n", RegexOptions.CultureInvariant, Limit);
        private static readonly Regex Step = new($@"(?:^(?:Dacă [^:;]*?, )?|(?<=[:;]) ){Verb}", Options, Limit);

        public static string Of(string? explanation)
        {
            var text = explanation ?? "";
            // what stands between quotation marks was read from the evidence: it may look like a sentence, but it is no advice of this program
            var plain = Quoted.Replace(text, m => "„" + new string('x', m.Length - 2) + "”");
            var steps = new List<string>();
            int start = 0;
            foreach (Match end in SentenceEnd.Matches(plain))
            {
                Add(start, end.Index);
                start = end.Index + end.Length;
            }
            Add(start, text.Length);
            return string.Join(Environment.NewLine, steps);

            void Add(int from, int to)
            {
                while (from < to && char.IsWhiteSpace(plain[from])) from++;
                if (Step.Match(plain[from..to]) is not { Success: true } step) return;
                var found = text[(from + step.Index)..to].Trim();
                steps.Add(char.ToUpperInvariant(found[0]) + found[1..]);
            }
        }
    }
}
