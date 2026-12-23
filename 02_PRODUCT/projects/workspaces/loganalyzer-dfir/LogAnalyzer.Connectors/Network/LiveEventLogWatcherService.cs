using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics.Eventing.Reader;
using System.Security;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Infrastructure.Watchers
{
    public class LiveEventLogWatcherService : ILiveEventSource, ILiveCoverage
    {
        private EventLogWatcher? _securityWatcher;
        private EventLogWatcher? _sysmonWatcher;
        private EventLogWatcher? _powerShellWatcher;
        private EventLogWatcher? _classicPowerShellWatcher;
        private EventLogWatcher? _systemWatcher;
        private bool _isRunning;
        private readonly List<(string Channel, string Reason)> _missing = new();
        private const int Channels = 5;

        public IReadOnlyList<string> MissingChannels => _missing.ConvertAll(m => m.Channel);

        public event Action<ParsedEvent>? OnEventReceived;
        public event Action<string>? OnStatusChanged;
        public event Action<Exception>? OnErrorOccurred;

        public bool IsRunning => _isRunning;

        void ILiveEventSource.StartWatching(string? remoteHost) => StartWatching(remoteHost);

        /// <summary>
        /// Pornește abonarea în timp real la canalele de securitate ale unui host (local sau remote).
        /// </summary>
        public void StartWatching(string? remoteHost = null, string? domain = null, string? username = null, SecureString? password = null)
        {
            if (_isRunning) return;
            _missing.Clear();

            try
            {
                EventLogSession session;
                if (!string.IsNullOrWhiteSpace(remoteHost) && remoteHost != "localhost" && remoteHost != "127.0.0.1" && remoteHost != Environment.MachineName)
                {
                    session = new EventLogSession(remoteHost, domain, username, password, SessionAuthentication.Default);
                    OnStatusChanged?.Invoke($"Conectare live stabilită cu gazda la distanță [{remoteHost}]...");
                }
                else
                {
                    session = EventLogSession.GlobalSession;
                    OnStatusChanged?.Invoke("Abonare live stabilită pe stația locală...");
                }

                // 1. Canal Security
                TrySubscribeChannel(session, "Security", "*", ref _securityWatcher);

                // 2. Canal Sysmon
                TrySubscribeChannel(session, "Microsoft-Windows-Sysmon/Operational", "*", ref _sysmonWatcher);

                // 3. Canal PowerShell Operational & Classic
                TrySubscribeChannel(session, "Microsoft-Windows-PowerShell/Operational", "*", ref _powerShellWatcher);
                TrySubscribeChannel(session, "Windows PowerShell", "*", ref _classicPowerShellWatcher);

                // 4. Canal System
                // 104 = a System-channel log was cleared: the live rule for it could never fire while only 7045 was subscribed (senior review L8)
                TrySubscribeChannel(session, "System", "*[System[(EventID=7045 or EventID=104)]]", ref _systemWatcher);

                _isRunning = _missing.Count < Channels;
                OnStatusChanged?.Invoke(StartStatus(Channels, _missing));
            }
            catch (Exception ex)
            {
                _isRunning = false;
                OnErrorOccurred?.Invoke(ex);
                OnStatusChanged?.Invoke($"Eroare pornire abonare live: {ErrorText.Of(ex)}");
            }
        }

        private void TrySubscribeChannel(EventLogSession session, string channelName, string query, ref EventLogWatcher? watcher)
        {
            try
            {
                var eventQuery = new EventLogQuery(channelName, PathType.LogName, query)
                {
                    Session = session,
                    TolerateQueryErrors = true
                };

                watcher = new EventLogWatcher(eventQuery);
                watcher.EventRecordWritten += Watcher_EventRecordWritten;
                watcher.Enabled = true;
            }
            catch (Exception ex)
            {
                DisposeWatcher(ref watcher);
                _missing.Add((channelName, ErrorText.Of(ex)));
            }
        }

        /// <summary>What really runs: all channels, a part of them (the missing ones named) or nothing (with the reasons).</summary>
        public static string StartStatus(int channels, IReadOnlyList<(string Channel, string Reason)> missing)
        {
            var why = string.Join("; ", missing.Select(m => $"{m.Channel}: {m.Reason}"));
            return missing.Count == 0 ? "🔴 Monitorizare în timp real ACTIVĂ. Se interceptează evenimente..."
                : missing.Count >= channels ? $"Monitorizarea în timp real NU este activă: niciun jurnal nu a putut fi urmărit. {why}"
                : $"Monitorizare în timp real activă parțial ({channels - missing.Count} din {channels} jurnale). Neurmărite: {why}";
        }

        private static string? TryXml(EventRecord rec)
        {
            try { return rec.ToXml(); }
            catch (Exception ex) when (ex is EventLogException or InvalidOperationException) { return null; }
        }

        private void Watcher_EventRecordWritten(object? sender, EventRecordWrittenEventArgs e)
        {
            if (e.EventRecord == null) return;

            try
            {
                using var rec = e.EventRecord;
                string? message = null;
                try
                {
                    message = rec.FormatDescription();
                }
                catch
                {
                    message = $"Event ID {rec.Id} from {rec.ProviderName}";
                }

                var parsed = new ParsedEvent
                {
                    EventId = rec.Id,
                    // Missing record time stays unknown (default), never the time it was received.
                    TimeCreated = rec.TimeCreated ?? default,
                    // the number, never the level name: Windows translates the name
                    Level = EventLevels.FromNumber(rec.Level),
                    ProviderName = rec.ProviderName ?? "SecurityLog",
                    MachineName = rec.MachineName,
                    Message = message ?? $"Eveniment ID {rec.Id}",
                    // the record's XML: who did it (SubjectUserName…), so log-clear subjects and field explanations work live too (senior review L9)
                    XmlData = TryXml(rec),
                };

                OnEventReceived?.Invoke(parsed);
            }
            catch (Exception ex)
            {
                OnErrorOccurred?.Invoke(ex);
            }
        }

        /// <summary>
        /// Oprește abonarea în timp real.
        /// </summary>
        public void StopWatching()
        {
            if (!_isRunning) return;
            _missing.Clear();

            DisposeWatcher(ref _securityWatcher);
            DisposeWatcher(ref _sysmonWatcher);
            DisposeWatcher(ref _powerShellWatcher);
            DisposeWatcher(ref _classicPowerShellWatcher);
            DisposeWatcher(ref _systemWatcher);

            _isRunning = false;
            OnStatusChanged?.Invoke("⏹ Monitorizare în timp real OPRITĂ.");
        }

        private void DisposeWatcher(ref EventLogWatcher? watcher)
        {
            if (watcher != null)
            {
                try
                {
                    watcher.Enabled = false;
                    watcher.EventRecordWritten -= Watcher_EventRecordWritten;
                    watcher.Dispose();
                }
                catch { }
                watcher = null;
            }
        }

        public void Dispose()
        {
            StopWatching();
        }
    }

    /// <summary>Creates live watchers; registered only in the unclassified edition.</summary>
    public sealed class LiveEventSourceFactory : ILiveEventSourceFactory
    {
        public ILiveEventSource? Create() => new LiveEventLogWatcherService();
    }

    /// <summary>Reports when the isolated station gains a network (passive: reads what Windows already knows).</summary>
    public sealed class NetworkChangeWatcher : IConnectivityWatcher
    {
        public IDisposable Watch(Action<LogAnalyzer.Core.Services.Connectivity.ConnectivitySnapshot> onChange)
        {
            System.Net.NetworkInformation.NetworkAddressChangedEventHandler handler =
                (_, _) => onChange(new LogAnalyzer.Core.Services.Connectivity.WindowsConnectivityProbe().Probe());
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += handler;
            return new Subscription(handler);
        }

        private sealed class Subscription(System.Net.NetworkInformation.NetworkAddressChangedEventHandler handler) : IDisposable
        {
            public void Dispose() => System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= handler;
        }
    }
}
