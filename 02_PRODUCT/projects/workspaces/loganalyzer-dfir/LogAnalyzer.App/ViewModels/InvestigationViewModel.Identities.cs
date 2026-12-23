using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>Master plan 6.10, „Identități” tab: accounts by SID across DCs, servers and workstations, their sessions, directory and GPO changes, and the gaps.</summary>
    public partial class InvestigationViewModel
    {
        public ObservableCollection<IdentityRecord> IdentityRows { get; } = new();
        public ObservableCollection<string> IdentityDetail { get; } = new();
        public ObservableCollection<string> IdentityGaps { get; } = new();
        public ObservableCollection<string> IdentityDirectory { get; } = new();
        /// <summary>The selected account's path: host → session → process → resource (Analysis/identity_graph.json).</summary>
        public ObservableCollection<IdentityPathNode> IdentityPathRoots { get; } = new();
        [ObservableProperty] private string _identityPathLine = "";
        [ObservableProperty] private IdentityRecord? _selectedIdentity;
        [ObservableProperty] private string _identityLine = NoCaseText;
        [ObservableProperty] private bool _identityPrivilegedOnly;

        internal void FillIdentities()
        {
            IdentityRows.Clear(); IdentityDetail.Clear(); IdentityGaps.Clear(); IdentityDirectory.Clear();
            var rep = _result?.Identity;
            if (rep is null)
            {
                IdentityLine = _result is null ? NoCaseText : "Identitățile nu au fost reconstituite pentru acest caz (analizat cu o versiune anterioară). Reanalizați cazul din „Rulări și diferențe”.";
                return;
            }
            foreach (var i in rep.Identities.Where(i => !IdentityPrivilegedOnly || i.Privileged)) IdentityRows.Add(i);
            foreach (var g in rep.Gaps) IdentityGaps.Add($"{g.What} {g.Why}");
            foreach (var c in rep.DirectoryChanges.OrderByDescending(c => c.IsGpo).Take(500))
                IdentityDirectory.Add($"{(c.IsGpo ? "GPO · " : "")}{When(c.Utc, "fără oră")} · {c.Dc} · {c.Operation} · {c.ObjectDn}{(c.Attribute.Length > 0 ? $" · {c.Attribute}" : "")} · de {c.ActorName} ({c.ActorSid}) · {c.EvidenceId} {c.Locator}");
            int gpo = rep.DirectoryChanges.Count(c => c.IsGpo);
            IdentityLine = $"{RoText.Count(rep.Identities.Count, "identitate", "identități")} ({RoText.Pronoun(rep.Identities.Count(i => i.Privileged), "privilegiată", "privilegiate")}), "
                + $"{RoText.Count(rep.Sessions.Count, "sesiune", "sesiuni")}, {RoText.Count(rep.DirectoryChanges.Count, "modificare de director", "modificări de director")}"
                + (gpo > 0 ? $" (dintre care {gpo} GPO)" : "")
                + (rep.DomainControllers.Count > 0 ? $"; controlere de domeniu: {string.Join(", ", rep.DomainControllers)}" : "; fără jurnale de controler de domeniu")
                + (rep.DuplicatesDropped > 0 ? $"; {RoText.Count(rep.DuplicatesDropped, "eveniment duplicat numărat", "evenimente duplicate numărate")} o singură dată" : "") + ".";
            SelectedIdentity = IdentityRows.FirstOrDefault();
        }

        partial void OnIdentityPrivilegedOnlyChanged(bool value) => FillIdentities();

        // the record keeps its hours as text, in UTC; the page tells them on the clock of the case, as its other sections do
        private static DateTimeOffset? Moment(string utc) => DateTimeOffset.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        private static string When(string utc, string unknown) => Moment(utc) is { } t ? CaseClock.AtSeconds(t) : unknown;

        partial void OnSelectedIdentityChanged(IdentityRecord? value)
        {
            IdentityDetail.Clear(); IdentityPathRoots.Clear();
            var rep = _result?.Identity;
            if (value is null || rep is null) { IdentityPathLine = ""; return; }
            var graph = _result?.IdentityGraph;
            if (graph is null) IdentityPathLine = "Calea contului nu a fost calculată pentru acest caz (analizat cu o versiune anterioară).";
            else
            {
                foreach (var h in graph.Paths.GetValueOrDefault(value.Key) ?? []) IdentityPathRoots.Add(h);
                IdentityPathLine = IdentityPathRoots.Count == 0
                    ? "Nicio sesiune cu LogonId pentru acest cont: procesele și resursele nu pot fi legate de el."
                    : "Legături doar prin aceeași stație și același LogonId (sesiune → proces) și prin ProcessGuid (proces → resursă); motivul este în dreptul fiecărui rând."
                      + (graph.Gaps.Count > 0 ? " " + string.Join(" ", graph.Gaps.Select(g => g.What)) : "");
            }
            IdentityDetail.Add(value.KnownByNameOnly
                ? $"{value.DisplayName}: văzut doar după nume, fără SID. Nu este legat de alt cont doar pentru că numele seamănă."
                : $"{value.DisplayName} · SID {value.Sid}" + (value.SidHistory.Count > 0 ? $" · istoric SID: {string.Join(", ", value.SidHistory)}" : ""));
            if (value.Names.Count > 1) IdentityDetail.Add("Nume în timp (SID-ul rămâne cheia): " + string.Join(" → ", value.Names.Select(n => n.Name + (n.FirstSeenUtc.Length > 0 ? $" ({CaseClock.AtText(n.FirstSeenUtc)})" : ""))));
            if (value.Privileged) IdentityDetail.Add("Privilegiat: " + value.PrivilegedReason);
            IdentityDetail.Add($"{RoText.Count(value.Logons, "autentificare reușită", "autentificări reușite")}, {RoText.Pronoun(value.FailedLogons, "eșuată", "eșuate")} · stații: {string.Join(", ", value.Hosts)} · {CaseClock.Between(Moment(value.FirstSeenUtc), Moment(value.LastSeenUtc))}");
            foreach (var s in rep.Sessions.Where(s => s.Sid == value.Key).Take(60))
                IdentityDetail.Add($"Sesiune pe {s.Host} (LogonId {s.LogonId}, tip {s.LogonType}{(s.SourceIp.Length > 0 ? ", din " + s.SourceIp : "")}): {When(s.StartUtc, "început necunoscut")} → {When(s.EndUtc, "sfârșit necunoscut")}"
                    + (s.Elevated ? " · cu privilegii speciale" : "") + $" · încredere {s.Confidence}" + (s.Note.Length > 0 ? $" · {s.Note}" : ""));
            foreach (var a in value.Activity.Take(300))
                IdentityDetail.Add($"{When(a.Utc, "fără oră")} · {a.Host} · {a.EventId} · {a.Text} · {a.EvidenceId} {a.Locator}");
            if (value.Activity.Count > 300 || value.ActivityTruncated) IdentityDetail.Add($"… lista este scurtată; toată activitatea este în Analysis/identity.json și în cronologie.");
        }
    }
}
