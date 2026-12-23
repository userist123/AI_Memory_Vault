using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Case;

/// <summary>
/// When a case was closed and by whom, read from its audit chain and nothing else: the case is not opened for it (T10-6, R18B-7). It says what the pages show and what a new control does with a
/// closed case; whether the case may be written to stays with <see cref="CaseWorkspace.IsReadOnly"/> and with the checks at its opening.
/// </summary>
public sealed record CaseClosing(string By, DateTimeOffset AtUtc)
{
    /// <summary>„închis la 22.12.2026 14:05 (România) de ana”, on the clock of the tables.</summary>
    public string Words => $"închis la {StationClock.Shown(AtUtc, "dd.MM.yyyy HH:mm")} de {By}";

    /// <summary>What <see cref="CaseWorkflow.Move"/> writes in the audit when the approver reopens the case.</summary>
    private static readonly string Reopening = $"{CaseWorkflow.Label(CaseStage.Closed)} {nameof(CaseStage.Investigation)}";

    /// <summary>The last closing, when no reopening came after it; null for a case that is open, has no audit yet or whose audit cannot be read.</summary>
    public static CaseClosing? Of(string caseRoot)
    {
        CaseClosing? last = null;
        try
        {
            var chain = Path.Combine(caseRoot, "Logs", "audit_chain.jsonl");
            if (!File.Exists(chain)) return null;
            foreach (var line in Encoding.UTF8.GetString(HashChain.ReadAllShared(chain)).Split('\n'))
            {
                bool closed = line.Contains("\"action\":\"case.closed\"", StringComparison.Ordinal);
                if (!closed && !(last is not null && line.Contains("\"action\":\"workflow.stage\"", StringComparison.Ordinal))) continue;
                AuditEntry? e;
                try { e = JsonSerializer.Deserialize<AuditEntry>(line, Json.Options); }
                catch (JsonException) { continue; }   // a broken line is told by the check of the chain
                if (e is null) continue;
                if (closed) last = new CaseClosing(e.Detail.StartsWith("by=", StringComparison.Ordinal) ? e.Detail[3..].Trim() : e.Who, e.TimestampUtc);
                else if (e.Detail.StartsWith(Reopening, StringComparison.Ordinal)) last = null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return last;
    }
}
