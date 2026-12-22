using LogAnalyzer.Dfir.Auth;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The alerts of one period, the monitor's journal against the sealed audit (pure; used by check D05 and by the device section of the control report, so both give
/// the same numbers). The journal is a plain file every account may write: an alert only it holds proves nothing.
/// </summary>
/// <param name="AuditUsable">The sealed audit was read and its chain verifies; false = nothing could be compared and every alert is unconfirmed.</param>
/// <param name="Confirmed">
/// The alerts of the period that the sealed audit proves, in time order, with the device name, kind and text of its record: the journal's own, and those sealed while the monitor could not
/// write its journal or taken from the audit because the file cannot be used (there is nothing odd about the file not having them).
/// </param>
/// <param name="Unconfirmed">The journal's alerts of the period without one: the write was refused or came later, or the row was added to the file.</param>
/// <param name="MissingCritical">The sealed critical alerts of the period that the journal does not have.</param>
/// <param name="MissingInfo">How many sealed informational alerts of the period the journal does not have (it keeps only the latest <see cref="DeviceJournal.MaxInfoAlerts"/>).</param>
public sealed record DeviceAlertComparison(bool AuditUsable, IReadOnlyList<DeviceAlertRecord> Confirmed, IReadOnlyList<DeviceAlertRecord> Unconfirmed,
    IReadOnlyList<DeviceAuditAlert> MissingCritical, int MissingInfo)
{
    /// <summary>How far the time of the sealed record may be from the time of the alert (it is written right after the alert is raised).</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    public IReadOnlyList<DeviceAlertRecord> UnconfirmedCritical { get; } = [.. Unconfirmed.Where(a => a.Severity == DeviceAlertSeverity.Critical)];
    public int UnconfirmedInfo => Unconfirmed.Count - UnconfirmedCritical.Count;

    /// <summary>What follows a number of alerts taken from the journal: how many of them the sealed audit does not confirm ("" = it confirms all).</summary>
    public string CountNote => Unconfirmed.Count == 0 ? ""
        : !AuditUsable ? ", neconfirmate (jurnalul sigilat nu a putut fi folosit)"
        : Unconfirmed.Count == 1 ? ", dintre care una neconfirmată de jurnalul sigilat"
        : $", dintre care {Unconfirmed.Count} neconfirmate de jurnalul sigilat";

    /// <summary>The sentence about the informational alerts that only the journal holds ("" = none): they are counted, their text is not repeated.</summary>
    public string UnconfirmedInfoText => !AuditUsable || UnconfirmedInfo == 0 ? ""
        : $"Alerte informative neconfirmate: {UnconfirmedInfo}. Apar în jurnalul monitorului (un fișier nesigilat, pe care îl pot modifica Administratorii și SYSTEM, iar dacă a fost scris de o versiune mai veche a aplicației îl putea modifica orice cont), dar nu au înregistrare în jurnalul sigilat la ora lor: " +
          "scrierea a fost refuzată sau întârziată, ori rândurile au fost adăugate în fișier. Nu sunt luate ca dovadă și textul lor nu se listează.";

    /// <param name="period">The summary of the same journal for the same period (its alerts are the ones compared).</param>
    public static DeviceAlertComparison Of(DeviceJournal journal, DeviceMonitorSummary period, DeviceAuditReading? audit, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        if (audit is not { ChainValid: true }) return new(false, [], period.Alerts, [], 0);
        // the whole journal and the whole audit are matched, then the period is cut out: a pair on its edge, or an alert outside the scope of the report, is not "missing"
        var matched = new Dictionary<DeviceAlertRecord, DeviceAuditAlert>(ReferenceEqualityComparer.Instance);
        var (critical, info) = Missing(journal, audit, matched);
        // the alerts check D05 added from the audit (DeviceJournalRebuild.ForControl) are in the period's list too: proven where the file could not have them, missing from it otherwise
        var own = new HashSet<DeviceAlertRecord>(journal.Alerts, ReferenceEqualityComparer.Instance);
        var never = audit.Unwritten();
        bool Excused(DateTimeOffset t) => journal.ForControl is not null && (journal.Unusable || never.Any(u => u.Holds(t)));
        bool Lost(DeviceAuditAlert a) => a.TimeUtc >= fromUtc && a.TimeUtc <= toUtc && !Excused(a.TimeUtc);
        return new(true, [.. period.Alerts.Where(a => matched.ContainsKey(a) || !own.Contains(a) && Excused(a.TimeUtc)).Select(a => matched.TryGetValue(a, out var r) ? AsSealed(a, r) : a)],
            [.. period.Alerts.Where(a => own.Contains(a) && !matched.ContainsKey(a))], [.. critical.Where(Lost).OrderBy(a => a.TimeUtc)], info.Count(Lost));
    }

    /// <summary>The sealed alerts, critical and informational, that the journal does not have (the whole history).</summary>
    public static (IReadOnlyList<DeviceAuditAlert> Critical, IReadOnlyList<DeviceAuditAlert> Info) Missing(DeviceJournal journal, DeviceAuditReading audit) =>
        Missing(journal, audit, new Dictionary<DeviceAlertRecord, DeviceAuditAlert>(ReferenceEqualityComparer.Instance));

    private static (IReadOnlyList<DeviceAuditAlert> Critical, IReadOnlyList<DeviceAuditAlert> Info) Missing(DeviceJournal journal, DeviceAuditReading audit, Dictionary<DeviceAlertRecord, DeviceAuditAlert> matched) =>
        (Match(journal.Alerts.Where(a => a.Severity == DeviceAlertSeverity.Critical), audit.CriticalAlerts, audit, matched),
         Match(journal.Alerts.Where(a => a.Severity != DeviceAlertSeverity.Critical), audit.InfoAlerts, audit, matched));

    /// <summary>What may be printed as confirmed: only the time is the journal's (within <see cref="Tolerance"/> of the sealed one), a name or a kind changed in the file is not.</summary>
    private static DeviceAlertRecord AsSealed(DeviceAlertRecord alert, DeviceAuditAlert record) =>
        alert with { Device = record.Device, Text = record.Text, Class = Enum.TryParse<DeviceClass>(record.Class, ignoreCase: true, out var kind) ? kind : alert.Class };

    /// <summary>One sealed record confirms one alert of the same device with the same text (a copy added by hand stays unconfirmed). Returns the records left over.</summary>
    private static List<DeviceAuditAlert> Match(IEnumerable<DeviceAlertRecord> alerts, IReadOnlyList<DeviceAuditAlert> records, DeviceAuditReading audit,
        Dictionary<DeviceAlertRecord, DeviceAuditAlert> matched)
    {
        static string Key(string identity, string text) => identity + "\n" + text;
        var open = records.GroupBy(r => Key(r.Identity, r.Text), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new Queue<DeviceAuditAlert>(g.OrderBy(r => r.TimeUtc)), StringComparer.OrdinalIgnoreCase);
        var left = new List<DeviceAuditAlert>();
        foreach (var a in alerts.OrderBy(a => a.TimeUtc))
        {
            // the audit's records carry the present identity of a re-keyed medium, an older alert of the journal the one it had then
            if (!open.TryGetValue(Key(audit.Follow(OperationAudit.DeviceField(a.Identity)), OperationAudit.DeviceField(a.Text)), out var queue)) continue;
            while (queue.Count > 0 && a.TimeUtc - queue.Peek().TimeUtc > Tolerance) left.Add(queue.Dequeue());
            if (queue.Count > 0 && queue.Peek().TimeUtc - a.TimeUtc <= Tolerance) matched[a] = queue.Dequeue();
        }
        left.AddRange(open.Values.SelectMany(q => q));
        return left;
    }
}
