using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;

namespace LogAnalyzer.Infrastructure.Parsers
{
    public class TriageCsvParser : IArtifactParser
    {
        public string ParserName => "Advanced Forensic Triage CSV Parser";
        public string SupportedFileExtension => ".csv";

        public async IAsyncEnumerable<ParsedEvent> ParseArtifactAsync(
            string filePath,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (!File.Exists(filePath)) yield break;

            FileInfo fileInfo = new FileInfo(filePath);
            string fileName = fileInfo.Name.ToLowerInvariant();
            string machineName = ExtractMachineName(fileInfo.Name);
            DateTime fileTime = fileInfo.LastWriteTimeUtc;

            string[] lines;
            try
            {
                lines = await File.ReadAllLinesAsync(filePath, cancellationToken);
            }
            catch
            {
                yield break;
            }

            if (lines.Length <= 1) yield break;

            for (int i = 1; i < lines.Length; i++)
            {
                if (cancellationToken.IsCancellationRequested) yield break;

                string line = lines[i].Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;

                var columns = ParseCsvLine(line);
                ParsedEvent? evt = null;

                if (fileName.Contains("dnscache"))
                {
                    evt = ParseDnsCache(columns, machineName, fileTime);
                }
                else if (fileName.Contains("kerneldrivers"))
                {
                    evt = ParseKernelDriver(columns, machineName, fileTime);
                }
                else if (fileName.Contains("scheduledtasks"))
                {
                    evt = ParseScheduledTask(columns, machineName, fileTime);
                }
                else if (fileName.Contains("localadmins") || fileName.Contains("localusers"))
                {
                    evt = ParseLocalAdmin(columns, machineName, fileTime, fileName.Contains("localadmins"));
                }
                else if (fileName.Contains("defenderexclusions") || fileName.Contains("defenderstatus"))
                {
                    evt = ParseDefenderExclusion(columns, machineName, fileTime, fileName.Contains("defenderstatus"));
                }
                else if (fileName.Contains("firewallrules"))
                {
                    evt = ParseFirewallRule(columns, machineName, fileTime);
                }
                else if (fileName.Contains("processes"))
                {
                    evt = ParseProcess(columns, machineName, fileTime);
                }
                else if (fileName.Contains("netstat"))
                {
                    evt = ParseNetstat(columns, machineName, fileTime);
                }
                else if (fileName.Contains("powershellhistory"))
                {
                    evt = ParsePowerShellHistory(columns, machineName, fileTime);
                }
                else if (fileName.Contains("usbhistory"))
                {
                    evt = ParseUsbHistory(columns, machineName, fileTime);
                }
                else if (fileName.Contains("activesessions"))
                {
                    evt = ParseActiveSessions(columns, machineName, fileTime);
                }
                else if (fileName.Contains("netroutes"))
                {
                    evt = ParseNetRoutes(columns, machineName, fileTime);
                }

                if (evt != null)
                {
                    // a row states what the table says; its level comes only from the rules on its fields
                    if (EventRules.Judge(evt) is { } judged)
                    {
                        evt.Level = judged.Rank >= 3 ? judged.Severity : judged.Rank == 2 ? "Warning" : "Info";
                        evt.PotentialCriticality = judged.Severity;
                        evt.OfficialDescription = judged.Explanation;
                    }
                    yield return evt;
                }
            }

            await Task.Yield();
        }

        private ParsedEvent? ParseDnsCache(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 2) return null;
            string recordName = cols[1];
            string data = cols.Count > 3 ? cols[3] : string.Empty;

            return new ParsedEvent
            {
                EventId = 20101,
                TimeCreated = time,
                ProviderName = "Triage-DNSCache",
                Level = "Info",
                MachineName = machine,
                Message = $"[Memoria DNS] Nume: {recordName} | Răspuns: {data}",
                XmlData = $"<DnsEntry><Record>{recordName}</Record><Data>{data}</Data></DnsEntry>",
                OfficialDescription = "Rând din memoria cache a clientului DNS, la momentul colectării."
            };
        }

        private ParsedEvent? ParseKernelDriver(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 4) return null;
            string name = cols[0];
            string displayName = cols[1];
            string path = cols[3];
            // only what the cell says: without True or False the row says nothing about the signature
            bool? signed = cols.Count > 4 && bool.TryParse(cols[4], out var value) ? value : null;
            string signer = cols.Count > 5 ? cols[5] : "-";
            string signature = signed switch { true => "DA", false => "NU", _ => "nu este scris în fișier" };

            return new ParsedEvent
            {
                EventId = 20102,
                TimeCreated = time,
                ProviderName = "Triage-KernelDriver",
                Level = "Info",
                MachineName = machine,
                Message = $"[Driver] {name} ({displayName}) | Cale: {path} | Semnătură validă: {signature} | Semnatar: {signer}",
                XmlData = $"<Driver><Name>{name}</Name><Path>{path}</Path>{(signed is { } s ? $"<IsSigned>{s}</IsSigned>" : "")}<Signer>{signer}</Signer></Driver>",
                OfficialDescription = "Rând din lista driverelor, la momentul colectării."
            };
        }

        private ParsedEvent? ParseScheduledTask(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 2) return null;
            string taskName = cols[0];
            string taskPath = cols[1];
            string actions = cols.Count > 3 ? cols[3] : string.Empty;
            string runAs = cols.Count > 4 ? cols[4] : string.Empty;

            return new ParsedEvent
            {
                EventId = 20103,
                TimeCreated = time,
                ProviderName = "Triage-ScheduledTask",
                Level = "Info",
                MachineName = machine,
                Message = $"[Activitate programată] Nume: {taskName} | Cale: {taskPath} | Acțiune: {actions} | Rulează cu contul: {runAs}",
                XmlData = $"<Task><Name>{taskName}</Name><Action>{actions}</Action><RunAs>{runAs}</RunAs></Task>",
                OfficialDescription = "Rând din lista activităților programate, la momentul colectării."
            };
        }

        private ParsedEvent? ParseLocalAdmin(List<string> cols, string machine, DateTime time, bool administrators)
        {
            if (cols.Count < 1) return null;
            string name = cols[0];
            string unknown = "nu este scris în fișier";
            // the table of local users has other columns (Enabled, LastLogon …) and says nothing about who is an administrator
            string sid = administrators && cols.Count > 1 ? cols[1] : string.Empty;
            string source = administrators && cols.Count > 2 ? cols[2] : unknown;
            string message = administrators
                ? $"[Membru al grupului administratorilor] Cont: {name} | SID: {(sid.Length > 0 ? sid : unknown)} | Sursă: {source}"
                : $"[Cont local] Cont: {name} | Rol de administrator: {unknown}";

            return new ParsedEvent
            {
                EventId = 20104,
                TimeCreated = time,
                ProviderName = administrators ? "Triage-LocalAdmins" : "Triage-LocalUsers",
                Level = "Info",
                MachineName = machine,
                Message = message,
                XmlData = $"<Admin><Name>{name}</Name><SID>{sid}</SID></Admin>",
                OfficialDescription = "Rând dintr-un tabel de conturi locale, la momentul colectării."
            };
        }

        private ParsedEvent? ParseDefenderExclusion(List<string> cols, string machine, DateTime time, bool status)
        {
            if (cols.Count < 2) return null;
            // the table of the antivirus status holds True, False and dates: none of them is an exclusion
            string pathExclusion = status ? string.Empty : cols[1];
            string procExclusion = !status && cols.Count > 2 ? cols[2] : string.Empty;

            if (!status && string.IsNullOrWhiteSpace(pathExclusion) && string.IsNullOrWhiteSpace(procExclusion)) return null;
            string message = status
                ? $"[Stare Windows Defender] {string.Join(" | ", cols)}"
                : $"[Excludere Windows Defender] Căi excluse: {pathExclusion} | Procese excluse: {procExclusion}";

            return new ParsedEvent
            {
                EventId = 20105,
                TimeCreated = time,
                ProviderName = "Triage-DefenderExclusions",
                Level = "Info",
                MachineName = machine,
                Message = message,
                XmlData = $"<DefenderExclusion><Path>{pathExclusion}</Path><Process>{procExclusion}</Process></DefenderExclusion>",
                OfficialDescription = "Rând din tabelele Windows Defender, la momentul colectării."
            };
        }

        private ParsedEvent? ParseFirewallRule(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 2) return null;
            string name = cols[0];
            string displayName = cols[1];
            string localPort = cols.Count > 4 ? cols[4] : string.Empty;
            string program = cols.Count > 9 ? cols[9] : string.Empty;

            return new ParsedEvent
            {
                EventId = 20106,
                TimeCreated = time,
                ProviderName = "Triage-FirewallRule",
                Level = "Info",
                MachineName = machine,
                Message = $"[Regulă de firewall pentru conexiuni primite] {displayName} | Port local: {localPort} | Program: {program}",
                XmlData = $"<FirewallRule><Name>{name}</Name><Port>{localPort}</Port><Program>{program}</Program></FirewallRule>",
                OfficialDescription = "Rând din lista regulilor de firewall, la momentul colectării."
            };
        }

        private ParsedEvent? ParseProcess(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 2) return null;
            string pid = cols[0];
            string name = cols[1];
            string path = cols.Count > 2 ? cols[2] : string.Empty;
            string company = cols.Count > 3 ? cols[3] : string.Empty;
            string sha256 = cols.Count > 4 ? cols[4] : string.Empty;

            return new ParsedEvent
            {
                EventId = 20107,
                TimeCreated = time,
                ProviderName = "Triage-ProcessList",
                Level = "Info",
                MachineName = machine,
                Message = $"[Proces activ] PID: {pid} | Nume: {name} | Cale: {path} | SHA256: {sha256} | Producător: {company}",
                XmlData = $"<Process><PID>{pid}</PID><Name>{name}</Name><Path>{path}</Path><SHA256>{sha256}</SHA256></Process>",
                OfficialDescription = "Rând din lista proceselor, la momentul colectării."
            };
        }

        private ParsedEvent? ParseNetstat(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 4) return null;
            string localAddr = cols[0];
            string localPort = cols.Count > 1 ? cols[1] : "";
            string remoteAddr = cols.Count > 2 ? cols[2] : "";
            string remotePort = cols.Count > 3 ? cols[3] : "";
            string state = cols.Count > 4 ? cols[4] : "";
            string owningPid = cols.Count > 5 ? cols[5] : "";

            return new ParsedEvent
            {
                EventId = 20108,
                TimeCreated = time,
                ProviderName = "Triage-Netstat",
                Level = "Info",
                MachineName = machine,
                Message = $"[Conexiune Rețea] {localAddr}:{localPort} -> {remoteAddr}:{remotePort} | Stare: {state} | PID: {owningPid}",
                XmlData = $"<NetConnection><Local>{localAddr}:{localPort}</Local><Remote>{remoteAddr}:{remotePort}</Remote><State>{state}</State><PID>{owningPid}</PID></NetConnection>",
                OfficialDescription = "Conexiune TCP/UDP activă la momentul investigației."
            };
        }

        private ParsedEvent? ParsePowerShellHistory(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 2) return null;
            string user = cols[0];
            string command = cols[1];

            return new ParsedEvent
            {
                EventId = 20109,
                TimeCreated = time,
                ProviderName = "Triage-PowerShellHistory",
                Level = "Info",
                MachineName = machine,
                Message = $"[Istoric PowerShell - {user}] {command}",
                XmlData = $"<PSHistory><User>{user}</User><Command>{command}</Command></PSHistory>",
                OfficialDescription = "Rând din istoricul consolei PowerShell (PSReadLine)."
            };
        }

        private ParsedEvent? ParseUsbHistory(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 2) return null;
            string device = cols[0];
            string serial = cols.Count > 1 ? cols[1] : string.Empty;
            string friendly = cols.Count > 2 ? cols[2] : device;

            return new ParsedEvent
            {
                EventId = 20110,
                TimeCreated = time,
                ProviderName = "Triage-UsbHistory",
                Level = "Info",
                MachineName = machine,
                Message = $"[USB Stor] Dispozitiv: {friendly} | ID: {device} | Serial: {serial}",
                XmlData = $"<UsbDevice><Device>{device}</Device><Serial>{serial}</Serial><FriendlyName>{friendly}</FriendlyName></UsbDevice>",
                OfficialDescription = "Dispozitiv de stocare USB montat pe sistem (istoric USBSTOR)."
            };
        }

        private ParsedEvent? ParseActiveSessions(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 3) return null;
            string session = cols[0];
            string user = cols[1];
            string state = cols.Count > 3 ? cols[3] : "nu este scrisă în fișier";

            bool isRdp = session.Contains("rdp", StringComparison.OrdinalIgnoreCase);

            return new ParsedEvent
            {
                EventId = 20111,
                TimeCreated = time,
                ProviderName = "Triage-ActiveSessions",
                Level = "Info",
                MachineName = machine,
                Message = $"[Sesiune Activă] Sesiune: {session} | Utilizator: {user} | Stare: {state}",
                XmlData = $"<Session><Name>{session}</Name><User>{user}</User><State>{state}</State></Session>",
                OfficialDescription = isRdp ? "Sesiune prin Remote Desktop, la momentul colectării." : "Sesiune de utilizator, la momentul colectării."
            };
        }

        private ParsedEvent? ParseNetRoutes(List<string> cols, string machine, DateTime time)
        {
            if (cols.Count < 2) return null;
            string dest = cols[0];
            string nextHop = cols.Count > 1 ? cols[1] : string.Empty;
            string iface = cols.Count > 3 ? cols[3] : string.Empty;

            return new ParsedEvent
            {
                EventId = 20112,
                TimeCreated = time,
                ProviderName = "Triage-NetRoutes",
                Level = "Info",
                MachineName = machine,
                Message = $"[Rută Rețea] Destinație: {dest} -> Next Hop: {nextHop} (Interfață: {iface})",
                XmlData = $"<Route><Dest>{dest}</Dest><NextHop>{nextHop}</NextHop><Interface>{iface}</Interface></Route>",
                OfficialDescription = "Tabelă de rutare IP a sistemului culeasă la audit."
            };
        }

        private static string ExtractMachineName(string fileName)
        {
            var parts = fileName.Split('_');
            if (parts.Length >= 2) return parts[1];
            return "AuditHost";
        }

        private static List<string> ParseCsvLine(string line)
        {
            var result = new List<string>();
            bool inQuotes = false;
            var current = new System.Text.StringBuilder();

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if (c == ',' && !inQuotes)
                {
                    result.Add(current.ToString().Trim());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            result.Add(current.ToString().Trim());
            return result;
        }
    }
}
