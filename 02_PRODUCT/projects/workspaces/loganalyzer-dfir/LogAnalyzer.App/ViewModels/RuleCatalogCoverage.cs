using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Detection;

namespace LogAnalyzer.UI.ViewModels
{
    internal sealed record RuleCatalog(int Rules, int BuiltIn, int FailedFiles, IReadOnlyCollection<string> Techniques);

    /// <summary>
    /// The MITRE technique ids of the rules that really run: the shipped Rules folder (plus the case's), the built-in event rules and the rules of the full
    /// investigation.
    /// </summary>
    internal static class RuleCatalogCoverage
    {
        /// <summary>The investigation techniques that a rule can really mark: T1564.004 is named only by the anti-forensic check AF14, which is always
        /// "Undetermined" (alternate data streams are not collected).</summary>
        public static IReadOnlyList<string> Markable { get; } = InvestigationTechniques.All.Where(t => t != "T1564.004").ToList();

        /// <param name="roots">The first root is the shipped catalog; without it there is no coverage statement (null).</param>
        public static RuleCatalog? Read(IReadOnlyList<string> roots, IReadOnlyList<string> builtInTechniques)
        {
            if (roots.Count == 0 || !Directory.Exists(roots[0])) return null;
            try
            {
                var engine = DetectionEngine.Load(roots.ToArray());
                if (engine.Rules.Count == 0) return null;
                var ids = engine.Rules.Select(r => r.MitreTechniqueId).Concat(builtInTechniques).Concat(Markable).ToList();
                // a Sigma rule may carry several attack.* tags; the engine identity keeps only the first
                foreach (var file in roots.Select(r => Path.Combine(r, "sigma")).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.yml")))
                {
                    try
                    {
                        foreach (var tag in SigmaLite.Load((Path.GetFileName(file), File.ReadAllText(file))).Rules.SelectMany(r => r.Tags))
                            if (Regex.IsMatch(tag, @"^attack\.t\d{4}(\.\d{3})?$", RegexOptions.IgnoreCase)) ids.Add(tag[7..]);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { }   // already counted in engine.LoadErrors
                }
                return new RuleCatalog(engine.Rules.Count, builtInTechniques.Count, engine.LoadErrors.Select(g => g.Artifact).Distinct().Count(),
                    ids.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim().ToUpperInvariant()).Distinct().ToList());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        public static string Describe(RuleCatalog? catalog, MitreMatrixHeatmap map) => catalog is null
            ? "Catalogul de reguli nu este disponibil: acoperirea nu se calculează."
            : $"Acoperire: {map.CoveredTechniques} din {map.MatrixTechniques} de tehnici din matrice ({LogAnalyzer.Dfir.Language.RoText.Number(map.OverallVisibilityCoverage.GetValueOrDefault(), "0.#")}%) au cel puțin o regulă: "
              + $"{catalog.Rules} reguli de catalog (Sigma, YARA), {catalog.BuiltIn} reguli pe evenimente și regulile investigației complete, care pot marca {Markable.Count} de tehnici."
              + (catalog.FailedFiles > 0 ? $" Fișiere de reguli neîncărcate sau încărcate parțial: {catalog.FailedFiles}." : "")
              + " O tehnică acoperită nu înseamnă că orice folosire a ei este detectată.";
    }
}
