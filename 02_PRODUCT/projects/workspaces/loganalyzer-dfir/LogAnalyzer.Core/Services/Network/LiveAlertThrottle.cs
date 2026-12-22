using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services.Network
{
    /// <summary>
    /// De-duplicates live alerts (senior review L10): the same alert, about the same object, on the same station for the same account within <see cref="Window"/> does not open a
    /// new alert, sound or toast; its event is added to the alert already shown (up to <see cref="MaxRelated"/>), so nothing is lost and the operator
    /// sees one line per problem instead of one per event. Test alerts are always admitted.
    /// </summary>
    public sealed class LiveAlertThrottle
    {
        public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(10);
        public int MaxRelated { get; init; } = 50;

        /// <summary>At most this many alerts are remembered; above it the ones seen longest ago are forgotten (a repeat of one of them is shown again).</summary>
        public const int MaxOpen = 5000;

        public int Open => _open.Count;

        /// <summary>Repeats folded into an alert already shown, since start.</summary>
        public int Suppressed { get; private set; }

        private readonly Dictionary<string, (DetectedIssue First, DateTime LastUtc)> _open = new(StringComparer.OrdinalIgnoreCase);
        private const int LeastOpen = 1000;
        private int _cleanAt = LeastOpen;

        private static string Fingerprint(string item, string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{item.ToUpperInvariant()}\0{raw.ToUpperInvariant()}")));

        public bool Admit(DetectedIssue alert, ParsedEvent ev)
        {
            if (alert.IsTestAlert) return true;
            string? F(string name) => EventFields.Xml(ev.XmlData, name);
            // Password spraying touches a different account on every event: key it by source address, not by account. A group event names the group as its target:
            // another member put in the same group is another alert.
            var who = alert.MitreTechniqueId == "T1110.003" ? "src:" + (F("IpAddress") ?? F("WorkstationName") ?? "") : $"{F("TargetUserName") ?? F("SubjectUserName")}|{F("MemberSid") ?? F("MemberName")}";
            // the object (command, file, service, log) is part of the key: a different action is never hidden behind an earlier one. A series of failed logons has none:
            // the rules on one event do not judge it
            // two passwords or addresses that look alike once hidden or cut are still two actions: the key is a hash of the text as the event holds it,
            // which is never stored or shown
            var what = Fingerprint(EventRules.Judge(ev)?.Item ?? "", EventFacts.Process(ev)?.Command.Text ?? EventFacts.Script(ev)?.Text
                ?? (EventFacts.Service(ev) is { } service ? $"{service.Name}\0{service.File}" : ""));
            // the severity is part of the key: a graver event is never folded into a milder alert with the same title
            var key = $"{alert.Severity}|{alert.Title}|{ev.MachineName}|{who}|{what}";
            var at = ev.TimeCreated == default ? DateTime.UtcNow : ev.TimeCreated.ToUniversalTime();
            if (_open.TryGetValue(key, out var open) && at - open.LastUtc < Window && at >= open.LastUtc - Window)
            {
                if (open.First.RelatedEvents.Count < MaxRelated) open.First.RelatedEvents.Add(ev);
                _open[key] = (open.First, at > open.LastUtc ? at : open.LastUtc);
                Suppressed++;
                return false;
            }
            _open[key] = (alert, at);
            if (_open.Count > _cleanAt)
            {
                foreach (var old in _open.Where(p => at - p.Value.LastUtc > Window).Select(p => p.Key).ToList()) _open.Remove(old);
                if (_open.Count > MaxOpen)
                    foreach (var old in _open.OrderBy(p => p.Value.LastUtc).Take(_open.Count - MaxOpen / 2).Select(p => p.Key).ToList()) _open.Remove(old);
                _cleanAt = Math.Min(MaxOpen, Math.Max(LeastOpen, 2 * _open.Count));   // with many alerts at once, not every one reads them all
            }
            return true;
        }
    }
}
