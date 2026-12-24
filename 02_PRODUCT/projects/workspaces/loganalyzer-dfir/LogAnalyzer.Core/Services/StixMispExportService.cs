using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class StixMispExportService
    {
        /// <summary>STIX 2.1 pattern per IOC type (audit 2026-10-11: every IOC used to be exported as a SHA-256 file hash).</summary>
        public static string StixPattern(IocItem ioc)
        {
            var v = Value(ioc).Trim().Replace("\\", "\\\\").Replace("'", "\\'");
            return ioc.Type switch
            {
                IocType.IPv4 => $"[ipv4-addr:value = '{v}']",
                IocType.IPv6 => $"[ipv6-addr:value = '{v}']",
                IocType.Domain => $"[domain-name:value = '{v}']",
                IocType.URL => $"[url:value = '{v}']",
                _ => v.Length switch { 32 => $"[file:hashes.MD5 = '{v}']", 40 => $"[file:hashes.'SHA-1' = '{v}']", 128 => $"[file:hashes.'SHA-512' = '{v}']", _ => $"[file:hashes.'SHA-256' = '{v}']" },
            };
        }

        /// <summary>
        /// MISP attribute type per IOC (audit 2026-10-11: every non-hash IOC used to be exported as "ip-dst", so domains and URLs reached partners
        /// labelled as IP addresses). Hash type follows the hex length; IPv4/IPv6 are destination IPs.
        /// </summary>
        public static string MispType(IocItem ioc) => ioc.Type switch
        {
            IocType.Hash => (ioc.Value ?? "").Trim().Length switch { 32 => "md5", 40 => "sha1", 128 => "sha512", _ => "sha256" },
            IocType.Domain => "domain",
            IocType.URL => "url",
            _ => "ip-dst",
        };

        /// <summary>Said of every exported indicator: the application read it in the text of an alert and checked it against nothing.</summary>
        public const string ExtractedOnly = "Extras automat din textul alertelor; neverificat și neconfirmat ca malițios.";

        /// <summary>An address can hold a name and a password (https://name:password@…).</summary>
        private static string Value(IocItem ioc) => ioc.Type is IocType.URL ? SecretMask.Apply(ioc.Value ?? "") : ioc.Value ?? "";

        /// <summary>The texts of an alert as they leave: no password of a command in them. The scope of the export then says it once.</summary>
        private static (string Title, string Explanation) Shown(DetectedIssue issue) => (SecretMask.Apply(issue.Title ?? ""), SecretMask.Apply(issue.Explanation ?? ""));

        private static string PasswordNotice(IEnumerable<DetectedIssue>? issues) =>
            LogAnalyzer.Dfir.Privacy.SecretMask.AnyHidden((issues ?? []).Select(Shown).SelectMany(t => new[] { t.Title, t.Explanation })) ? " " + LogAnalyzer.Dfir.Privacy.SecretMask.Notice : "";

        // no byte-order mark: JSON parsers of other products reject it
        private static readonly UTF8Encoding Json = new(encoderShouldEmitUTF8Identifier: false);

        public static void ExportToStix21(string filePath, List<DetectedIssue> issues, List<IocItem> iocs, object? sessionHashes = null, string? coverage = null, IReadOnlyList<string>? scope = null) =>
            File.WriteAllText(filePath, BuildStix21(issues, iocs, sessionHashes, coverage, scope), Json);

        /// <summary>The STIX 2.1 bundle as text (security audit #14: the string-returning exports no longer go through a temporary file).</summary>
        public static string BuildStix21(List<DetectedIssue> issues, List<IocItem> iocs, object? sessionHashes = null, string? coverage = null, IReadOnlyList<string>? scope = null)
        {
            var bundleId = $"bundle--{Guid.NewGuid()}";
            var identityId = $"identity--{Guid.NewGuid()}";
            var incidentId = $"incident--{Guid.NewGuid()}";

            var objects = new List<object>
            {
                new
                {
                    type = "identity",
                    spec_version = "2.1",
                    id = identityId,
                    created = DateTime.UtcNow.ToString("o"),
                    modified = DateTime.UtcNow.ToString("o"),
                    name = "LogAnalyzer",
                    identity_class = "system"
                },
                new
                {
                    type = "incident",
                    spec_version = "2.1",
                    id = incidentId,
                    created = DateTime.UtcNow.ToString("o"),
                    modified = DateTime.UtcNow.ToString("o"),
                    name = "Sesiune de analiză LogAnalyzer",
                    description = "Alerte și valori extrase automat dintr-o sesiune de analiză; neverificate." + (coverage is null ? "" : " Conținut: " + coverage + ".") + (scope is null ? "" : " " + string.Join(" ", scope)) + PasswordNotice(issues)
                }
            };

            var indicatorIds = new List<string>();

            if (issues != null)
            {
                foreach (var issue in issues)
                {
                    var shown = Shown(issue);
                    // An alert is not an indicator: it is exported as a note on the incident, with its ATT&CK technique as a reference
                    // (audit 2026-10-11: it used to be an indicator with the pattern "process:name = <technique id>", which matches nothing).
                    objects.Add(new
                    {
                        type = "note",
                        spec_version = "2.1",
                        id = $"note--{Guid.NewGuid()}",
                        created = DateTime.UtcNow.ToString("o"),
                        modified = DateTime.UtcNow.ToString("o"),
                        @abstract = shown.Title,
                        content = (string.IsNullOrWhiteSpace(shown.Explanation) ? "Alertă fără text explicativ." : shown.Explanation) + (string.IsNullOrWhiteSpace(issue.MitreTechniqueId) ? "" : $" (MITRE ATT&CK {issue.MitreTechniqueId})") + " " + ExportText.Facts(issue),
                        object_refs = new[] { incidentId }
                    });
                }
            }

            if (iocs != null)
            {
                foreach (var ioc in iocs)
                {
                    var indId = $"indicator--{Guid.NewGuid()}";
                    indicatorIds.Add(indId);
                    objects.Add(new
                    {
                        type = "indicator",
                        spec_version = "2.1",
                        id = indId,
                        created = DateTime.UtcNow.ToString("o"),
                        modified = DateTime.UtcNow.ToString("o"),
                        name = $"{ioc.Type switch { IocType.Domain => "Domeniu", IocType.Hash => "Amprentă (hash)", IocType.URL => "Adresă web", _ => "Adresă IP" }}: {Value(ioc)}",
                        description = ExtractedOnly,
                        indicator_types = new[] { "anomalous-activity" },
                        valid_from = DateTime.UtcNow.ToString("o"),
                        pattern = StixPattern(ioc),
                        pattern_type = "stix"
                    });
                }
            }

            // Relationship SRO
            foreach (var indId in indicatorIds)
            {
                objects.Add(new
                {
                    type = "relationship",
                    spec_version = "2.1",
                    id = $"relationship--{Guid.NewGuid()}",
                    created = DateTime.UtcNow.ToString("o"),
                    modified = DateTime.UtcNow.ToString("o"),
                    relationship_type = "related-to",   // STIX 2.1 does not define "indicates" towards an incident
                    source_ref = indId,
                    target_ref = incidentId
                });
            }

            var bundle = new
            {
                type = "bundle",
                id = bundleId,
                objects = objects
            };

            return JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
        }

        public static void ExportToMispJson(string filePath, List<DetectedIssue> issues, List<IocItem> iocs, string operatorName, string? coverage = null, IReadOnlyList<string>? scope = null) =>
            File.WriteAllText(filePath, BuildMispJson(issues, iocs, operatorName, coverage, scope), Json);

        /// <summary>The MISP event as text (no temporary file).</summary>
        public static string BuildMispJson(List<DetectedIssue> issues, List<IocItem> iocs, string operatorName, string? coverage = null, IReadOnlyList<string>? scope = null)
        {
            var attributes = new List<object>();
            if (scope is not null)
                attributes.Add(new { type = "comment", category = "Other", value = string.Join(" ", scope), comment = "Ce acoperă acest eveniment.", to_ids = false });
            if (PasswordNotice(issues) is { Length: > 0 } hidden)
                attributes.Add(new { type = "comment", category = "Other", value = hidden.Trim(), comment = "Ce nu se arată în acest eveniment.", to_ids = false });

            if (issues != null)
            {
                foreach (var issue in issues)
                {
                    var shown = Shown(issue);
                    var attribute = new Dictionary<string, object?>
                    {
                        ["type"] = "text",
                        ["category"] = "Other",
                        ["value"] = $"{shown.Title} ({ExportText.Severity(issue.Severity)})",
                        ["comment"] = $"{shown.Explanation} {ExportText.Facts(issue)}".Trim(),
                        ["to_ids"] = false
                    };
                    if (ExportText.Times(issue) is { } seen)
                    {
                        attribute["first_seen"] = ExportText.Iso(seen.First);
                        attribute["last_seen"] = ExportText.Iso(seen.Last);
                    }
                    attributes.Add(attribute);
                }
            }

            if (iocs != null)
            {
                foreach (var ioc in iocs)
                {
                    attributes.Add(new
                    {
                        type = MispType(ioc),
                        category = ioc.Type is IocType.Hash ? "Payload delivery" : "Network activity",
                        value = Value(ioc),
                        comment = ExtractedOnly,
                        to_ids = false
                    });
                }
            }

            var mispEvent = new
            {
                Event = new
                {
                    info = $"LogAnalyzer: sesiune de analiză, operator {operatorName}" + (coverage is null ? "" : $" ({coverage})"),
                    date = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                    threat_level_id = "4",   // undefined: the application does not rate the threat
                    analysis = "0",          // initial
                    distribution = "0",
                    Attribute = attributes
                }
            };

            return JsonSerializer.Serialize(mispEvent, new JsonSerializerOptions { WriteIndented = true });
        }

        public string ExportToStixJson(
            IEnumerable<KerberosAdFinding> kerbFindings,
            IEnumerable<StandaloneSamFinding> samFindings,
            IEnumerable<UbaAnomalyItem> ubaAnomalies)
        {
            var dummyIssues = (kerbFindings ?? Enumerable.Empty<KerberosAdFinding>())
                .Select(k => new DetectedIssue { Title = k.AttackType, Severity = k.Severity, Explanation = k.Description, MitreTechniqueId = k.MitreTechniqueId })
                .Concat((samFindings ?? Enumerable.Empty<StandaloneSamFinding>()).Select(s => new DetectedIssue { Title = s.FindingType, Severity = s.Severity, Explanation = s.Description, MitreTechniqueId = s.MitreTechniqueId }))
                .ToList();

            return BuildStix21(dummyIssues, new List<IocItem>());
        }

        public string ExportToStix21(
            IEnumerable<KerberosAdFinding> kerbFindings,
            IEnumerable<StandaloneSamFinding> samFindings,
            IEnumerable<UbaAnomalyItem> ubaAnomalies) => ExportToStixJson(kerbFindings, samFindings, ubaAnomalies);

        public string ExportToMispJson(
            IEnumerable<KerberosAdFinding> kerbFindings,
            IEnumerable<StandaloneSamFinding> samFindings,
            IEnumerable<UbaAnomalyItem>? ubaAnomalies = null,
            IEnumerable<FileServerAuditFinding>? fileFindings = null)
        {
            var dummyIssues = (kerbFindings ?? Enumerable.Empty<KerberosAdFinding>())
                .Select(k => new DetectedIssue { Title = k.AttackType, Severity = k.Severity, Explanation = k.Description, MitreTechniqueId = k.MitreTechniqueId })
                .Concat((samFindings ?? Enumerable.Empty<StandaloneSamFinding>()).Select(s => new DetectedIssue { Title = s.FindingType, Severity = s.Severity, Explanation = s.Description, MitreTechniqueId = s.MitreTechniqueId }))
                .ToList();

            return BuildMispJson(dummyIssues, new List<IocItem>(), "Forensic Analyst");
        }
    }
}
