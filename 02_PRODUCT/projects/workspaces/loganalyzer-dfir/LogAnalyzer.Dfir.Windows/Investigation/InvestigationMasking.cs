using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// The masked outputs of a case (report, timeline, preview): one way to make their masker, so the same person, station, address or medium has the same pseudonym in all of them,
/// and names of files that do not say which station the case is about.
/// </summary>
public static class InvestigationMasking
{
    /// <summary>
    /// The masker of this state of the case. It reads the whole timeline, so it is made on a background thread. Two maskers made from the same analysis number everything the same
    /// way; after a new analysis the numbers can be others.
    /// </summary>
    /// <param name="operatorAccount">The account that makes the export (the report names it as the investigator).</param>
    /// <param name="runs">The collection runs as they were when the export was asked for; a page passes its own copy, because another command can read them again meanwhile.</param>
    public static PiiMasker MaskerFor(InvestigationResult r, string operatorAccount = "", IReadOnlyList<AcquisitionRunRow>? runs = null)
    {
        var masker = PiiMasker.ForCase(r.Case.Info, r.Timeline, r.Findings, r.Case.LoadEvidence(), RegisterPeople(r));
        // the operator before the collection runs: the report reads the runs again when it is written, and a run learned then must not move his number
        masker.KnownUser(operatorAccount);
        LearnRuns(masker, runs ?? r.AcquisitionRuns);
        // a reopened case has these accounts only in the kept answer: its timeline no longer has the fields
        if (r.DeletedFiles is { } deleted)
            foreach (var account in deleted.Files.Concat(deleted.FromBin).Select(f => f.Account).Concat(deleted.Commands.Select(c => c.Account)).Distinct(StringComparer.OrdinalIgnoreCase)) masker.KnownUser(account);
        LearnKept(masker, r);
        return masker;
    }

    /// <summary>
    /// The accounts and the stations that the other answers kept with the case name: the identities and their sessions, the changes of policy and of the clock, the checks for hidden traces, the rules
    /// that matched. All of them are printed by the report, and the timeline of a reopened case no longer has the fields they come from.
    /// </summary>
    private static void LearnKept(PiiMasker masker, InvestigationResult r)
    {
        if (r.Identity is { } identity)
        {
            foreach (var host in identity.Identities.SelectMany(i => i.Hosts).Concat(identity.Sessions.SelectMany(s => new[] { s.Host, s.Workstation })).Concat(identity.DirectoryChanges.Select(c => c.Dc))
                .Concat(identity.DomainControllers).Concat((identity.LogonCounts ?? []).Select(c => c.Workstation)).Distinct(StringComparer.OrdinalIgnoreCase)) masker.KnownHost(host);
            foreach (var account in identity.Identities.SelectMany(i => i.Names).Select(n => n.Domain.Length > 0 ? n.Domain + "\\" + n.Name : n.Name).Concat(identity.DirectoryChanges.Select(c => c.ActorName))
                .Concat((identity.LogonCounts ?? []).Select(c => c.Account)).Distinct(StringComparer.OrdinalIgnoreCase)) masker.KnownUser(account);
        }
        if (r.PolicyTimeline is { } policy)
        {
            foreach (var host in policy.Changes.Select(c => c.Host).Concat(policy.Applications.Select(a => a.Host)).Distinct(StringComparer.OrdinalIgnoreCase)) masker.KnownHost(host);
            foreach (var account in policy.Changes.Select(c => c.Who).Concat(policy.Time.Jumps.Select(j => j.Actor)).Distinct(StringComparer.OrdinalIgnoreCase)) masker.KnownUser(account);
        }
        foreach (var quote in r.AntiForensics.SelectMany(c => c.Evidence).Select(e => e.Quote).Concat(r.Detections.Select(d => d.Match))) masker.LearnFrom(quote);
    }

    internal static void LearnRuns(PiiMasker masker, IReadOnlyList<AcquisitionRunRow> runs)
    {
        foreach (var run in runs) { masker.KnownUser(run.Operator); masker.KnownHost(run.Station); }
    }

    /// <summary>The persons of the users register that the sentences of this case name beside the accounts; the register is not in the timeline.</summary>
    internal static IReadOnlyList<string> RegisterPeople(InvestigationResult r)
    {
        if (PlainStory.CurrentPersonOf is not { } personOf) return [];
        var accountOfSid = AccountResolver.FromEvents(r.Timeline);
        var people = new List<string>();
        foreach (var raw in r.Findings.SelectMany(f => (f.User ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // a SID is asked as itself and as the account the case's events give it (review round 2: a SID-only finding printed the register's surname in clear)
            var names = new List<string> { raw };
            if (AccountResolver.IsSid(raw) && accountOfSid(raw) is { Length: > 0 } resolved) names.Add(resolved);
            // the events of a reopened case no longer say whose a SID is; the identities kept with it do
            if (r.Identity is { } identity) names.AddRange(identity.Identities.Where(i => i.Sid.Equals(raw, StringComparison.OrdinalIgnoreCase)).SelectMany(i => i.Names).Select(n => n.Name));
            foreach (var account in names)
            {
                var shortName = account.Contains('\\') ? account[(account.LastIndexOf('\\') + 1)..] : account;
                if ((personOf(account) ?? personOf(shortName)) is { Length: > 0 } person && !people.Contains(person)) people.Add(person);
            }
        }
        return people;
    }

    /// <summary>
    /// The name proposed for a masked file: the id of the case holds the name of the station, so it is masked by the masker of the content (<see cref="MaskerFor"/>). A masker made
    /// from the case alone could give another number than the report has (a number that stands in a name or a text of the case is never given).
    /// </summary>
    public static string FileName(PiiMasker masker, CaseInfo info, string before, string after)
    {
        var id = new string(masker.Mask(info.CaseId).Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ':' or '\\' or '/' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : c).ToArray());
        return before + id + after;
    }
}
