using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// What one event states about itself, read from its named fields: a started program, a script, an installed service, a loaded driver, a changed group, a
    /// connected device. The fields come from the event's XML, whose names are the same in every language of Windows; only an event that came without its XML is
    /// read from the labels of its message, in English or in Romanian. A fact whose field the event does not carry is null: such an event is not judged, neither as an attack nor as clean.
    /// File names are compared whole and folders by whole path segments, so a word inside a document name, a comment or an account name is never taken for a fact.
    /// </summary>
    public static class EventFacts
    {
        // ---------------------------------------------------------------- the fields

        /// <summary>The event was written by this provider, or the row does not say by which: event ids 1, 6, 8, 10, 104, 400 and 4104 are used by several providers.</summary>
        public static bool From(ParsedEvent e, string provider)
        {
            var p = e.ProviderName;
            return string.IsNullOrWhiteSpace(p) || p is "-" or "Windows" or "SecurityLog" || p.Contains(provider, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>One field: from the XML; from the label of the message, in English or in Romanian, only when the event came without its XML data.</summary>
        public static string? Field(ParsedEvent e, string name, string? label = null, string? section = null)
        {
            if (EventFields.HasXml(e)) return EventFields.Xml(e.XmlData, name);
            if (label is null) return null;
            foreach (var under in section is null ? [null] : Labels(section))
                foreach (var one in Labels(label))
                    if (EventFields.Line(e.Message, one, under) is { } value) return value;
            return null;
        }

        /// <summary>The words of a field that holds several of them; for an event without its XML, the label's line and the lines under it.</summary>
        public static string[] Words(ParsedEvent e, string name, string label) =>
            (EventFields.HasXml(e) ? EventFields.Xml(e.XmlData, name) : Labels(label).Select(l => EventFields.Block(e.Message, l)).FirstOrDefault(v => v is not null))
                ?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];

        /// <summary>
        /// The labels and headings as a Romanian Windows writes them: an event exported without its XML has only its message, in the language of the station. A label that
        /// is not the one of the station is not found, and then the field is missing, never guessed.
        /// </summary>
        private static readonly Dictionary<string, string> Romanian = new(StringComparer.Ordinal)
        {
            ["Service Name"] = "Nume serviciu", ["Service File Name"] = "Nume fișier serviciu", ["Service Type"] = "Tip serviciu", ["Service Start Type"] = "Tip pornire serviciu", ["Service Account"] = "Cont serviciu",
            ["Subject"] = "Subiect", ["Creator Subject"] = "Subiect creator", ["Account Name"] = "Nume cont", ["Account Domain"] = "Domeniu cont", ["Security ID"] = "ID de securitate",
            ["New Process Name"] = "Nume proces nou", ["Creator Process Name"] = "Nume proces creator", ["Process Command Line"] = "Linie de comandă proces", ["Process Name"] = "Nume proces",
            ["Object Type"] = "Tip obiect", ["Object Name"] = "Nume obiect", ["Access Mask"] = "Mască de acces", ["Share Name"] = "Nume partajare", ["Relative Target Name"] = "Nume țintă relativ",
            ["Member"] = "Membru", ["Group"] = "Grup", ["Group Name"] = "Nume grup", ["New Logon"] = "Conectare nouă", ["Logon Type"] = "Tip conectare", ["Source Network Address"] = "Adresă rețea sursă",
            ["Account For Which Logon Failed"] = "Cont pentru care conectarea nu a reușit",
        };

        /// <summary>A label in English, then in Romanian: with ș and ț, with the cedilla of the older texts, and without marks, as some exports write it.</summary>
        private static IEnumerable<string> Labels(string label)
        {
            yield return label;
            if (!Romanian.TryGetValue(label, out var ro)) yield break;
            yield return ro;
            if (ro.AsSpan().IndexOfAnyExceptInRange('\0', '\x7F') < 0) yield break;
            yield return ro.Replace('ș', 'ş').Replace('ț', 'ţ');
            yield return ro.Replace('ș', 's').Replace('ț', 't').Replace('ă', 'a').Replace('â', 'a').Replace('î', 'i');
        }

        /// <summary>Who asked for what the event reports: „DOMAIN\account”, the account alone, or null.</summary>
        public static string? Actor(ParsedEvent e) =>
            ActorName(e) is not { } name ? null
            : Account(name, Field(e, "SubjectDomainName", "Account Domain", "Subject") ?? Field(e, "SubjectDomainName", "Account Domain", "Creator Subject"));

        /// <summary>The same account without its domain. The subject of 4688 stands under „Creator Subject:” in the message; Sysmon writes „User” or „SourceUser”.</summary>
        public static string? ActorName(ParsedEvent e) =>
            Field(e, "SubjectUserName", "Account Name", "Subject") ?? Field(e, "SubjectUserName", "Account Name", "Creator Subject") ?? Field(e, "User", "User") ?? Field(e, "SourceUser", "SourceUser");

        /// <summary>
        /// The account a program was started for (4688 <c>TargetUserName</c>), when it is another one than the account that started it; null otherwise. Who did it and for
        /// whom are two things.
        /// </summary>
        public static (string Name, string Account)? StartedFor(ParsedEvent e)
        {
            if (e.EventId != 4688 || !From(e, "Security") || Field(e, "TargetUserName") is not { } name) return null;
            var domain = Field(e, "TargetDomainName");
            return name.Equals(Field(e, "SubjectUserName", "Account Name", "Creator Subject"), StringComparison.OrdinalIgnoreCase) ? null : (name, Account(name, domain));
        }

        /// <summary>
        /// The account is Windows itself or a service of it, not a person. The SID decides where the event has one (the names are translated); the names, in the languages
        /// of Windows met so far, only for an event without it.
        /// </summary>
        public static bool IsSystemAccount(string? sid, string? name) =>
            sid is not null && SystemSid.IsMatch(sid)
            || name is not null && (PlainStory.IsStationAccount(name)
                                    || (sid is null || sid == "S-1-0-0" || !AccountResolver.IsSid(sid)) && TranslatedSystemName.IsMatch(name.Split('\\')[^1].Trim()));

        private static readonly Regex SystemSid = new(@"^S-1-5-(?:7|18|19|20)$|^S-1-5-(?:80|82|90|96)-", RegexOptions.CultureInvariant);
        private static readonly Regex TranslatedSystemName = new(@"^(?:NETZWERKDIENST|LOKALER DIENST|ANONYMOUS-ANMELDUNG|SERVICIU DE RE[ȚŢT]EA|SERVICIU LOCAL|SISTEM|CONECTARE ANONIM[ĂA]|SERVICE R[ÉE]SEAU|SERVICE LOCAL|SYST[ÈE]ME|DefaultAppPool)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The SID of who did it: the subject of the event, or, for a script (4104), the account PowerShell ran under (System part, <c>Security UserID</c>).</summary>
        public static string? ActorSid(ParsedEvent e) =>
            Field(e, "SubjectUserSid") is { } sid ? sid
            : e.EventId == 4104 && UserId.Match(e.XmlData ?? "") is { Success: true } m ? m.Groups[1].Value : null;

        private static readonly Regex UserId = new(@"<Security\s+UserID=['""](S-1-[\d-]+)['""]", RegexOptions.CultureInvariant);

        /// <summary>The account an event is about (created, changed, logging on).</summary>
        public static string? Target(ParsedEvent e, string section) =>
            Field(e, "TargetUserName", "Account Name", section) is { } name ? Account(name, Field(e, "TargetDomainName", "Account Domain", section)) : null;

        internal static string Account(string name, string? domain) => domain is null || name.Contains('\\') ? name : $"{domain}\\{name}";

        // ---------------------------------------------------------------- a started program

        /// <summary>A started program: its file, the command line, the program that started it. <see cref="Where"/> names the field the command line was read from.</summary>
        public sealed record ProcessStart(string Image, string ParentImage, CommandFact Command, string Where);

        /// <summary>
        /// Security 4688, Sysmon 1, or the start of a PowerShell engine (Windows PowerShell 400: its „HostApplication=” line is the command line, and the only one the
        /// station keeps when the audit of command lines is off; the line has the same name in every language). Null when neither the file nor the command line is there.
        /// </summary>
        public static ProcessStart? Process(ParsedEvent e)
        {
            string? image = null, line = null, parent = null, original = null, where;
            if (e.EventId == 4688 && From(e, "Security"))
            {
                image = Field(e, "NewProcessName", "New Process Name");
                line = Field(e, "CommandLine", "Process Command Line") ?? (EventFields.HasXml(e) ? null : EventFields.Line(e.Message, "Process CommandLine"));
                parent = Field(e, "ParentProcessName", "Creator Process Name");
                where = "Security 4688";
            }
            else if (e.EventId == 1 && From(e, "Sysmon"))
            {
                image = Field(e, "Image", "Image");
                line = Field(e, "CommandLine", "CommandLine");
                parent = Field(e, "ParentImage", "ParentImage");
                original = Field(e, "OriginalFileName", "OriginalFileName");
                where = "Sysmon 1";
            }
            else if (e.EventId == 400 && From(e, "PowerShell") && HostApplication(e) is { } host)
            {
                line = host;
                where = "Windows PowerShell 400, HostApplication";
            }
            else return null;
            return image is null && line is null ? null : new ProcessStart(image ?? "", parent ?? "", new CommandFact(line, image, original), where);
        }

        private static string? HostApplication(ParsedEvent e)
        {
            const string key = "HostApplication=";
            foreach (var text in new[] { System.Net.WebUtility.HtmlDecode(e.XmlData ?? ""), e.Message ?? "" })
                foreach (var raw in text.AsSpan().EnumerateLines())
                    if (raw.Trim() is var line && line.StartsWith(key, StringComparison.OrdinalIgnoreCase) && line.Length > key.Length)
                        return line[key.Length..].Trim().ToString();
            return null;
        }

        /// <summary>A script block as PowerShell logged it (4104). The other parts of a long script are events of their own.</summary>
        public static ScriptFact? Script(ParsedEvent e)
        {
            if (e.EventId != 4104 || !From(e, "PowerShell")) return null;
            if (EventFields.HasXml(e))
                return EventFields.Xml(e.XmlData, "ScriptBlockText") is { } text
                    ? new ScriptFact(text, int.TryParse(EventFields.Xml(e.XmlData, "MessageNumber"), out var part) && part > 1) : null;
            // „Creating Scriptblock text (1 of 1):” … „ScriptBlock ID: {…}”
            var m = Regex.Match(e.Message ?? "", @"^[ \t]*Creating Scriptblock text(?:[ \t]*\((\d+) of \d+\))?:(.*?)(?=^[ \t]*ScriptBlock ID:|\z)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Multiline);
            return m.Success && m.Groups[2].Value.Trim() is { Length: > 0 } body ? new ScriptFact(body, m.Groups[1].Success && m.Groups[1].Value != "1") : TranslatedScript(e.Message ?? "");
        }

        /// <summary>The same message in another language: the text stands between the first line, which ends with the number of the part („… (1 din 1):”), and the line with the id of the block, a GUID.</summary>
        private static ScriptFact? TranslatedScript(string message)
        {
            var lines = message.Trim().ReplaceLineEndings("\n").Split('\n');
            var first = lines[0].TrimEnd();
            int open = first.LastIndexOf('(');
            if (open < 1 || !first.EndsWith("):", StringComparison.Ordinal)) return null;
            var part = first[(open + 1)..^2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (part.Length != 3 || !int.TryParse(part[0], out var number) || !int.TryParse(part[2], out _)) return null;
            int end = Array.FindLastIndex(lines, l => l.LastIndexOf(':') is > 0 and var colon && Guid.TryParse(l.AsSpan(colon + 1).Trim(), out _));
            var body = string.Join('\n', lines[1..(end < 1 ? lines.Length : end)]).Trim();
            return body.Length > 0 ? new ScriptFact(body, number > 1) : null;
        }

        // ---------------------------------------------------------------- services and drivers

        /// <summary>An installed service: System 7045 (never says who installed it) or Security 4697.</summary>
        public sealed record ServiceInstall(string Name, string File, bool IsDriver, string Where)
        {
            /// <summary>The service file as a command: many services start with arguments.</summary>
            public CommandFact Command { get; } = new(File);
            /// <summary>The event came without its XML and its message is in a language whose labels this class does not know: the file can stand there, unread.</summary>
            public bool Unread { get; init; }
        }

        public static ServiceInstall? Service(ParsedEvent e)
        {
            string? name, file, type;
            if (e.EventId == 7045 && From(e, "Service Control Manager"))
                (name, file, type) = (Field(e, "ServiceName", "Service Name"), Field(e, "ImagePath", "Service File Name"), Field(e, "ServiceType", "Service Type"));
            else if (e.EventId == 4697 && From(e, "Security"))
                (name, file, type) = (Field(e, "ServiceName", "Service Name"), Field(e, "ServiceFileName", "Service File Name"), Field(e, "ServiceType", "Service Type"));
            else return null;
            // the type is a translated text in 7045 and a number in 4697 (1 = kernel driver, 2 = file system driver): the .sys file says the same in every language
            bool driver = type is "0x1" or "0x2" || FileName(ProgramOf(file ?? "")).EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
            return new ServiceInstall(name ?? "", file ?? "", driver, e.EventId == 7045 ? "System 7045" : "Security 4697") { Unread = file is null && !EventFields.HasXml(e) };
        }

        /// <summary>The file of a driver Windows loaded (Sysmon 6).</summary>
        public static string? LoadedDriver(ParsedEvent e) => e.EventId == 6 && From(e, "Sysmon") ? Field(e, "ImageLoaded", "ImageLoaded") : null;

        // ---------------------------------------------------------------- one process opening another

        /// <summary>A process that opened another one, with the rights it got or asked for.</summary>
        public sealed record ProcessAccess(string Source, string Target, uint Mask, string CallTrace, string Where)
        {
            /// <summary>PROCESS_VM_READ: without it the memory of the other process cannot be read.</summary>
            public bool ReadsMemory => (Mask & 0x10) != 0;
        }

        /// <summary>Sysmon 10, or Security 4656 / 4663 when the object is a process.</summary>
        public static ProcessAccess? Access(ParsedEvent e)
        {
            if (e.EventId == 10 && From(e, "Sysmon"))
            {
                // the Sysmon message is English everywhere; the fields may stand on one line, separated by commas (exported lists)
                string? F(string name) => EventFields.HasXml(e) ? EventFields.Xml(e.XmlData, name)
                    : Regex.Match(e.Message ?? "", @"(?:^|[\r\n,])[ \t]*" + name + @":[ \t]*([^\s,][^\r\n,]*)") is { Success: true } m ? m.Groups[1].Value.Trim() : null;
                return F("SourceImage") is { } source && F("TargetImage") is { } target && Hex(F("GrantedAccess")) is { } mask
                    ? new ProcessAccess(source, target, mask, F("CallTrace") ?? "", "Sysmon 10") : null;
            }
            if (e.EventId is 4656 or 4663 && From(e, "Security") && Field(e, "ObjectType", "Object Type") is { } type && type.Equals("Process", StringComparison.OrdinalIgnoreCase))
                return Field(e, "ObjectName", "Object Name") is { } target && Field(e, "ProcessName", "Process Name") is { } source && Hex(Field(e, "AccessMask", "Access Mask")) is { } mask
                    ? new ProcessAccess(source, target, mask, "", $"Security {e.EventId}") : null;
            return null;
        }

        /// <summary>An access mask as Windows writes it („0x1010”).</summary>
        public static uint? Hex(string? value) =>
            value is { Length: > 2 } && value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : null;

        // ---------------------------------------------------------------- files and shares

        /// <summary>A file, a folder or a path of a share that an account used or asked for; <see cref="Mask"/> holds the rights, null when the event does not show them.</summary>
        public sealed record FileUse(string Path, uint? Mask)
        {
            /// <summary>To write (0x2), to append (0x4), to delete something from a folder (0x40), or DELETE (0x10000), which a rename needs too.</summary>
            public bool Changes => (Mask & 0x10046) is > 0;
        }

        /// <summary>Security 4656 / 4663 when the object is a file, or 5145: the share with the path under it.</summary>
        public static FileUse? FileUsed(ParsedEvent e)
        {
            if (e.EventId is not (4656 or 4663 or 5145) || !From(e, "Security")) return null;
            string? path;
            if (e.EventId == 5145)
            {
                path = Field(e, "ShareName", "Share Name");
                if (path is not null && Field(e, "RelativeTargetName", "Relative Target Name")?.Trim('\\') is { Length: > 0 } under) path = path.TrimEnd('\\') + "\\" + under;
            }
            else path = "File".Equals(Field(e, "ObjectType", "Object Type"), StringComparison.OrdinalIgnoreCase) ? Field(e, "ObjectName", "Object Name") : null;
            return path is null ? null : new FileUse(path, Hex(Field(e, "AccessMask", "Access Mask")));
        }

        // ---------------------------------------------------------------- groups

        public const string AdministratorsSid = "S-1-5-32-544";

        /// <summary>
        /// An account put in or taken out of a security group: 4728/4729 (global), 4732/4733 (local), 4756/4757 (universal). The group is <c>TargetUserName</c> /
        /// <c>TargetSid</c>, the account <c>MemberName</c> / <c>MemberSid</c> („-” for local accounts), and the subject is who made the change.
        /// </summary>
        public sealed record GroupChange(bool Added, string? Group, string GroupSid, string? Member, string MemberSid, string? By)
        {
            /// <summary>The local group whose members rule the computer. Its name is translated („Administratori”, „Administratoren”), its SID is not.</summary>
            public bool IsAdministrators => GroupSid == AdministratorsSid;
            /// <summary>Domain Admins, Schema Admins, Enterprise Admins.</summary>
            public bool IsDomainAdministrators => DomainAdministratorGroup.IsMatch(GroupSid);
        }

        private static readonly Regex DomainAdministratorGroup = new(@"^S-1-5-21-\d+-\d+-\d+-(?:512|518|519)$", RegexOptions.CultureInvariant);

        public static GroupChange? Membership(ParsedEvent e)
        {
            if (e.EventId is not (4728 or 4729 or 4732 or 4733 or 4756 or 4757) || !From(e, "Security")) return null;
            var member = Field(e, "MemberName", "Account Name", "Member");
            var memberSid = Field(e, "MemberSid", "Security ID", "Member") ?? "";
            // a rendered message shows the name instead of the SID („LAB-PC\ana”, „BUILTIN\Administrators”)
            if (!AccountResolver.IsSid(memberSid)) { member ??= memberSid.Length > 0 ? memberSid : null; memberSid = ""; }
            var groupSid = Field(e, "TargetSid", "Security ID", "Group") ?? "";
            if (groupSid.Equals(@"BUILTIN\Administrators", StringComparison.OrdinalIgnoreCase)) groupSid = AdministratorsSid;
            return new GroupChange(e.EventId is 4728 or 4732 or 4756, Field(e, "TargetUserName", "Group Name", "Group"), AccountResolver.IsSid(groupSid) ? groupSid : "",
                member is null || AccountResolver.IsSid(member) ? null : CommonName(member), memberSid, Actor(e));
        }

        /// <summary>„CN=ana,CN=Users,DC=lab” → „ana”.</summary>
        private static string CommonName(string member) => Regex.Match(member, "^CN=((?:[^,\\\\]|\\\\.)+)", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value.Replace("\\", "") : member;

        /// <summary>
        /// The account name the same events give a SID (4720/4722/4738 and the logons name both). Only account SIDs, and only when all events agree on one name:
        /// a group event often carries the SID alone.
        /// </summary>
        public static Func<string, string?> NamesOfAccounts(IEnumerable<ParsedEvent> events)
        {
            var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in events)
            {
                var (sidName, nameName) = e.EventId switch
                {
                    4720 or 4722 or 4738 => ("TargetSid", "TargetUserName"),
                    4624 => ("TargetUserSid", "TargetUserName"),
                    4672 or 4688 => ("SubjectUserSid", "SubjectUserName"),
                    _ => ("", ""),
                };
                if (sidName.Length == 0 || !From(e, "Security") || EventFields.Xml(e.XmlData, sidName) is not { } sid || !AccountResolver.IsAccountSid(sid)) continue;
                if (EventFields.Xml(e.XmlData, nameName) is not { } name) continue;
                if (!map.TryGetValue(sid, out var names)) map[sid] = names = new(StringComparer.OrdinalIgnoreCase);
                names.Add(name);
            }
            return sid => map.TryGetValue(sid, out var names) && names.Count == 1 ? names.First() : null;
        }

        // ---------------------------------------------------------------- logons

        /// <summary>A logon (4624) or a refused one (4625): the account, how it logged on (null when the event does not say) and from where.</summary>
        public sealed record LogonFact(string User, string? Domain, int? Type, string? Address)
        {
            public string? Sid { get; init; }

            /// <summary>Not one of Windows' own accounts (SYSTEM, DWM-1, UMFD-0, a service's) and not a computer's.</summary>
            public bool IsPerson => !User.EndsWith('$') && !IsSystemAccount(Sid, Account(User, Domain));
            /// <summary>Somebody at the keyboard, through Remote Desktop or unlocking the screen. A network logon (3), a task (4) or a service (5) needs nobody at the computer.</summary>
            public bool IsInteractive => Type is 2 or 7 or 10 or 11 or 12 or 13;
            public string How => Type switch
            {
                2 => "la tastatură", 7 => "deblocarea ecranului", 10 => "prin Remote Desktop", 11 => "la tastatură, cu parola păstrată pe stație", 12 => "prin Remote Desktop, cu parola păstrată pe stație",
                13 => "deblocarea ecranului, cu parola păstrată pe stație", 3 => "prin rețea", 4 => "o activitate planificată", 5 => "un serviciu", 9 => "cu alte date de conectare pentru rețea", { } n => $"tip {n}",
                _ => "felul conectării nu apare în eveniment",
            };
        }

        public static LogonFact? Logon(ParsedEvent e)
        {
            if (e.EventId is not (4624 or 4625) || !From(e, "Security")) return null;
            var section = e.EventId == 4624 ? "New Logon" : "Account For Which Logon Failed";
            // some exports write the XML names as the labels of the message
            string? F(string name, string label, string? under = null) => Field(e, name, label, under) ?? (EventFields.HasXml(e) ? null : EventFields.Line(e.Message, name));
            return F("TargetUserName", "Account Name", section) is not { } user ? null
                : new LogonFact(user, F("TargetDomainName", "Account Domain", section), int.TryParse(F("LogonType", "Logon Type"), out var type) ? type : null, F("IpAddress", "Source Network Address")) { Sid = Field(e, "TargetUserSid") };
        }

        // ---------------------------------------------------------------- what a domain controller writes

        /// <summary>A Kerberos ticket a domain controller was asked for: 4769 for a service, 4768 for the logon itself.</summary>
        public sealed record TicketRequest(string Account, string Service, uint? Encryption, bool Issued, string? PreAuthentication, string? Address)
        {
            /// <summary>The old encryption, with which a password can be tried quickly outside the network.</summary>
            public bool IsRc4 => Encryption is 0x17 or 0x18;
            /// <summary>„ana@LAB.LOCAL” without the realm.</summary>
            public string AccountName => Account.Split('@')[0];
        }

        public static TicketRequest? Ticket(ParsedEvent e)
        {
            if (e.EventId is not (4768 or 4769) || !From(e, "Security")) return null;
            if (Field(e, "TargetUserName", "Account Name", "Account Information") is not { } account || Field(e, "ServiceName", "Service Name", "Service Information") is not { } service) return null;
            var address = Field(e, "IpAddress", "Client Address");
            if (address?.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) is true) address = address[7..];
            return new TicketRequest(account, service, Hex(Field(e, "TicketEncryptionType", "Ticket Encryption Type")), Hex(Field(e, "Status", e.EventId == 4769 ? "Failure Code" : "Result Code")) == 0,
                Field(e, "PreAuthType", "Pre-Authentication Type"), address);
        }

        /// <summary>The class of the directory object a 5136, 5137 or 5141 is about („user”, „groupPolicyContainer”).</summary>
        public static string? ObjectClass(ParsedEvent e) =>
            e.EventId is 5136 or 5137 or 5141 && From(e, "Security") ? Field(e, "ObjectClass", "Class", "Object") ?? (EventFields.HasXml(e) ? null : EventFields.Line(e.Message, "ObjectClass")) : null;

        // ---------------------------------------------------------------- connected devices

        /// <summary>A device Windows recognised (Security 6416, Kernel-PnP 400 / 410), installed a driver or a service for (UserPnp 20001 / 20003) or remembers (the USB history of a triage).</summary>
        public sealed record ConnectedDevice(string Id, string Name, string ClassName, string ClassId, string CompatibleIds, string Service, string Where)
        {
            /// <summary>USB mass storage or a portable device (phone, camera), as the event itself shows it.</summary>
            public bool IsUsbStorage =>
                Id.StartsWith(@"USBSTOR\", StringComparison.OrdinalIgnoreCase) || Id.Contains("USBSTOR#", StringComparison.OrdinalIgnoreCase)
                || UsbMassStorage.IsMatch(CompatibleIds) || Service.Equals("USBSTOR", StringComparison.OrdinalIgnoreCase) || Service.Equals("UASPStor", StringComparison.OrdinalIgnoreCase)
                || Id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) && IsPortable;

            /// <summary>A disk without a sign in the event that it is on USB: it can be the internal one.</summary>
            public bool IsOtherStorage => !IsUsbStorage && (ClassName.Equals("DiskDrive", StringComparison.OrdinalIgnoreCase) || SameClass("4d36e967-e325-11ce-bfc1-08002be10318"));

            /// <summary>The class of phones and cameras; Windows also gives it to the volumes of a stick.</summary>
            public bool IsPortable => ClassName.Equals("WPD", StringComparison.OrdinalIgnoreCase) || SameClass("eec5ad98-8080-425f-922a-dabf3de3f69a");
            private bool SameClass(string guid) => ClassId.Trim('{', '}', ' ').Equals(guid, StringComparison.OrdinalIgnoreCase);
        }

        // class 08 = mass storage; „USB\Class_08&SubClass_06&Prot_50”
        private static readonly Regex UsbMassStorage = new(@"USB\\Class_08(?![0-9a-f])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex InstanceInMessage = new(@"Device Instance ID\s+(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Where the rows of the station's USB history come from; they do not carry the time of the connection.</summary>
        public const string UsbHistory = "istoricul USB din registrul Windows";

        public static ConnectedDevice? Device(ParsedEvent e)
        {
            if (e.EventId == 6416 && From(e, "Security"))
                return Field(e, "DeviceId", "Device ID") is { } id
                    ? new ConnectedDevice(id, Field(e, "DeviceDescription", "Device Name") ?? "", Field(e, "ClassName", "Class Name") ?? "", Field(e, "ClassId", "Class ID") ?? "", Field(e, "CompatibleIds", "Compatible IDs") ?? "", "", "Security 6416") : null;
            if (e.EventId is 20001 or 20003 && From(e, "UserPnp"))
            {
                var instance = Field(e, "DeviceInstanceID")
                               ?? (!EventFields.HasXml(e) && InstanceInMessage.Match(e.Message ?? "") is { Success: true } m ? m.Groups[1].Value : null);
                return instance is null ? null
                    : new ConnectedDevice(instance, Field(e, "DriverDescription") ?? "", "", Field(e, "SetupClass") ?? "", "", e.EventId == 20003 ? Field(e, "ServiceName") ?? "" : "", $"UserPnp {e.EventId}");
            }
            if (e.EventId is 400 or 410 && From(e, "Kernel-PnP") && Field(e, "DeviceInstanceId") is { } node)
                return new ConnectedDevice(node, "", "", Field(e, "ClassGuid") ?? "", "", Field(e, "ServiceName") ?? "", $"Kernel-PnP {e.EventId}");
            if (e.EventId is 2003 or 2100 or 2102 && From(e, "DriverFrameworks-UserMode") && Field(e, "InstanceId") is { } hosted)
                return new ConnectedDevice(hosted, "", "", "", "", "", $"DriverFrameworks-UserMode {e.EventId}");
            // a row this application made from the USB history of a triage table: the key and the serial under HKLM\…\Enum\USBSTOR
            if (e.EventId == 20110 && EventFields.Xml(e.XmlData, "Device") is { } key)
                return new ConnectedDevice($@"USBSTOR\{key}\{EventFields.Xml(e.XmlData, "Serial")}", EventFields.Xml(e.XmlData, "FriendlyName") ?? "", "", "", "", "", UsbHistory);
            return null;
        }

        // ---------------------------------------------------------------- paths

        /// <summary>The name after the last separator („C:\Windows\explorer.exe” → „explorer.exe”), the same on every system the analysis runs on.</summary>
        public static string FileName(string? path) => WinPath.GetFileName(path?.Trim().Trim('"') ?? "");

        /// <summary>
        /// The folder of a file without the drive or volume, in capitals and without prefixes: „C:\Windows\System32\a.exe”, „\Device\HarddiskVolume3\Windows\System32\a.exe”,
        /// „\SystemRoot\System32\a.exe” and „%windir%\System32\a.exe” are all „\WINDOWS\SYSTEM32”. "" when the path has no folder.
        /// </summary>
        public static string Folder(string? path)
        {
            var p = (path ?? "").Trim().Trim('"').Replace('/', '\\');
            foreach (var prefix in new[] { @"\\?\", @"\\.\", @"\??\" })
                if (p.StartsWith(prefix, StringComparison.Ordinal)) { p = p[prefix.Length..]; break; }
            p = p.ToUpperInvariant();
            if (p.StartsWith(@"\DEVICE\MUP\", StringComparison.Ordinal)) p = @"\\" + p[12..];   // a network share
            else if (p.StartsWith(@"\DEVICE\", StringComparison.Ordinal)) { int i = p.IndexOf('\\', 8); p = i < 0 ? "" : p[i..]; }   // HarddiskVolume3, or VhdHardDisk{…} inside a container
            else if (p.Length > 1 && p[1] == ':') p = p[2..];
            foreach (var root in new[] { @"\SYSTEMROOT\", @"%SYSTEMROOT%\", @"%WINDIR%\" })
                if (p.StartsWith(root, StringComparison.Ordinal)) { p = @"\WINDOWS\" + p[root.Length..]; break; }
            if (p.StartsWith(@"SYSTEM32\", StringComparison.Ordinal)) p = @"\WINDOWS\" + p;   // „system32\DRIVERS\x.sys” of a service
            int cut = p.LastIndexOf('\\');
            return cut <= 0 ? "" : p[..cut];
        }

        /// <summary>A folder any user can write to: AppData, Temp, Downloads, Users\Public, ProgramData (without the parts Windows keeps for itself).</summary>
        public static bool IsUserFolder(string? path) => !string.IsNullOrEmpty(path) && Correlation.IsUserWritable(path.Replace('/', '\\'));

        /// <summary>The program part of a command line or a service file.</summary>
        public static string ProgramOf(string commandLine) => CommandFact.Split(commandLine.Trim()).Program;

        // ---------------------------------------------------------------- text for the screen

        /// <summary>
        /// Text written by whoever ran a command, made safe to show: line breaks become spaces, control, direction and invisible characters become visible, the word after a
        /// password option is hidden, and a long text is cut with „…”.
        /// </summary>
        public static string Shown(string? text, int max = 300)
        {
            // masked before the lines are joined (the first word of the next line is no password) and before anything is cut
            var s = Masked((text ?? "").Trim()).ReplaceLineEndings(" ");
            var sb = new StringBuilder(Math.Min(s.Length, max) + 16);
            foreach (var r in s.EnumerateRunes())
            {
                if (sb.Length >= max) { sb.Append('…'); break; }
                if (r.Value == '\t') sb.Append(' ');
                else if (Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) sb.Append($"⟨U+{r.Value:X4}⟩");
                else sb.Append(r.ToString());
            }
            return sb.ToString();
        }

        private static string Masked(string text)
        {
            // every form below needs a space, „:”, „=” or „|”: a name or an address alone is not searched (this runs for every live alert)
            if (!text.AsSpan().ContainsAny(MayHoldSecret) && !text.Any(char.IsWhiteSpace)) return text;
            return SecretMask.Apply(text);
        }

        /// <summary>
        /// A fragment of a long text from <paramref name="from"/> on, shown like <see cref="Shown"/>. The passwords are hidden first and the fragment is cut after, so that a cut
        /// between a command and its password cannot leave the password in clear.
        /// </summary>
        public static string ShownFrom(string text, int from, int max)
        {
            int start = Math.Max(0, from - 2000);
            var window = Masked(text[start..Math.Min(text.Length, from + max + 2000)]);
            int at = Math.Min(Masked(text[start..from]).Length, window.Length);
            return Shown(window[at..], max);
        }

        private static readonly System.Buffers.SearchValues<char> MayHoldSecret = System.Buffers.SearchValues.Create(":=|(");
    }

    /// <summary>One command: the program by its file name and its arguments as whole words, without quotation marks.</summary>
    public sealed class CommandFact
    {
        public CommandFact(string? commandLine, string? image = null, string? originalName = null)
        {
            Text = commandLine?.Trim() ?? "";
            var (first, rest) = Split(ComSpec.Replace(Text, "cmd.exe"));
            Image = string.IsNullOrWhiteSpace(image) ? first : image.Trim();
            Program = WithExtension(EventFacts.FileName(Image));
            OriginalName = originalName is null ? "" : WithExtension(originalName.Trim());
            Rest = rest.Trim();
            Args = Words(Rest);
        }

        /// <summary>The command line as the event gives it; "" when the event has none.</summary>
        public string Text { get; }
        /// <summary>The program's file, with its folder when the event gives it.</summary>
        public string Image { get; }
        /// <summary>The program's file name („vssadmin.exe”).</summary>
        public string Program { get; }
        /// <summary>The name the program was built with (Sysmon): the same after somebody renames the file.</summary>
        public string OriginalName { get; }
        /// <summary>The command line after the program, as written.</summary>
        public string Rest { get; }
        public IReadOnlyList<string> Args { get; }

        /// <summary>The program is one of these, by its whole file name or by the name it was built with.</summary>
        public bool Is(params string[] programs) =>
            programs.Contains(Program, StringComparer.OrdinalIgnoreCase) || OriginalName.Length > 0 && programs.Contains(OriginalName, StringComparer.OrdinalIgnoreCase);

        /// <summary>The same as <see cref="Is"/>, for one program given without its extension.</summary>
        public bool IsNamed(string program) => Is(WithExtension(program));

        /// <summary>An argument is exactly one of these words.</summary>
        public bool Has(params string[] words) => Args.Any(a => words.Contains(a, StringComparer.OrdinalIgnoreCase));

        /// <summary>An option /x or -x, alone or with a value („/for=C:”, „/quiet”).</summary>
        public bool HasOption(params string[] names) => names.Any(n => Option(n) is not null);

        /// <summary>The value written with an option („/maxsize=401MB” → „401MB”), "" for an option without one, null when the option is not there.</summary>
        public string? Option(string name)
        {
            foreach (var a in Args)
                if (a.Length > name.Length && a[0] is '/' or '-' && a.TrimStart('-', '/') is var word && word.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                {
                    if (word.Length == name.Length) return "";
                    if (word[name.Length] is '=' or ':') return word[(name.Length + 1)..];
                }
            return null;
        }

        // start "title" /b /min program …: what counts is the program
        private static readonly Regex StartCommand = new(@"^start(?:\.exe)?\s+(?:""[^""]*""\s+)?(?:/\w+\s+)*(?=\S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex QuotedProgram = new(@"^""[^""]+\.(?:exe|com|bat|cmd)""$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ShellSwitch = new(@"(?:^|\s)/[ckr](?=[\s""]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The commands given to cmd.exe after /c or /k, split at &amp; and |; empty for another program.</summary>
        public IEnumerable<CommandFact> Nested()
        {
            if (!Is("cmd.exe") || ShellSwitch.Match(Rest) is not { Success: true } m) yield break;
            var text = Rest[(m.Index + m.Length)..].Trim();
            // cmd /c "a & b": cmd takes off the first and the last quotation mark, unless they hold only the path of a program
            if (text.Length > 1 && text[0] == '"' && !QuotedProgram.IsMatch(text)) text = text.LastIndexOf('"') is > 0 and var last ? text[1..last] + text[(last + 1)..] : text[1..];
            foreach (var part in SplitOutsideQuotes(text.Replace("^", ""), "&|"))
                if (StartCommand.Replace(part.Trim().TrimStart('@'), "") is { Length: > 0 } command) yield return new CommandFact(command);
        }

        /// <summary>The program (quoted, or up to the first program extension that ends a word when an unquoted path has spaces) and what follows it.</summary>
        internal static (string Program, string After) Split(string text)
        {
            if (text.Length == 0) return ("", "");
            if (text[0] == '"')
            {
                int end = text.IndexOf('"', 1);
                return end < 0 ? (text[1..], "") : (text[1..end], text[(end + 1)..]);
            }
            int cut = text.AsSpan().IndexOfAny(' ', '\t', '\n');
            if (cut < 0) return (text, "");
            if (text.AsSpan(0, cut).IndexOf('\\') >= 0 && !ProgramExtension.IsMatch(text[..cut]) && ProgramPath.Match(text) is { Success: true } m)
                return (m.Value, text[m.Length..]);
            return (text[..cut], text[cut..]);
        }

        private static readonly Regex ComSpec = new("%comspec%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ProgramExtension = new(@"\.(?:exe|com|sys|scr|bat|cmd|ps1|dll)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ProgramPath = new(@"^[^""\r\n]+?\.(?:exe|com|sys|scr|bat|cmd|ps1|dll)(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static string WithExtension(string name) => name.Length == 0 || name.Contains('.') ? name : name + ".exe";

        /// <summary>The words of a command line as Windows splits them: a space inside quotation marks does not end a word, \" is a quotation mark.</summary>
        internal static List<string> Words(string text)
        {
            var words = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false, any = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; any = true; }
                else if (c == '"') { quoted = !quoted; any = true; }
                else if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (any) words.Add(sb.ToString());
                    sb.Clear();
                    any = false;
                }
                else { sb.Append(c); any = true; }
            }
            if (any) words.Add(sb.ToString());
            return words;
        }

        internal static IEnumerable<string> SplitOutsideQuotes(string text, string separators)
        {
            char quote = '\0';
            int from = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c == '"') quote = c;
                else if (separators.Contains(c))
                {
                    if (i > from) yield return text[from..i];
                    from = i + 1;
                }
            }
            if (from < text.Length) yield return text[from..];
        }
    }

    /// <summary>
    /// The text of a PowerShell script: <see cref="Code"/> is what runs, without the comments, so that a word in a comment is never taken for something the script does.
    /// </summary>
    public sealed class ScriptFact
    {
        public ScriptFact(string text, bool continued = false)
        {
            (Text, Continued) = (text, continued);
            (Code, var literals) = Read(text, continued);
            Acting = WithoutSearchedWords(Code, literals);
        }

        public string Text { get; }
        /// <summary>A later part of a long script: it can start inside a comment opened in the part before.</summary>
        public bool Continued { get; }
        public string Code { get; }
        /// <summary>
        /// The code with the texts blanked that the script only looks for, so that the script of somebody who hunts for an attack is not taken for the attack: what stands after -match, -like,
        /// -contains, -in, -eq, -Pattern, -SimpleMatch or .Contains(, a pattern of alternatives („a|b|c”) and a list of at least three words. Every character keeps its place.
        /// </summary>
        public string Acting { get; }

        /// <summary>
        /// The programs the script starts, one per statement whose first word is one of <paramref name="programs"/> (names without extension): „vssadmin delete shadows /all”,
        /// „&amp; "C:\Windows\System32\vssadmin.exe" …”, „Start-Process vssadmin -ArgumentList '…'”. A name inside a text the script only writes or compares is not a start.
        /// </summary>
        public IEnumerable<CommandFact> Commands(IReadOnlySet<string> programs)
        {
            if (!programs.Any(p => Code.Contains(p, StringComparison.OrdinalIgnoreCase))) yield break;
            foreach (var start in Starts())
            {
                var statement = start;
                if (statement[0] == '\'') statement = "\"" + (statement.IndexOf('\'', 1) is > 0 and var q ? statement[1..q] + "\"" + statement[(q + 1)..] : statement[1..]);
                var (first, rest) = CommandFact.Split(statement);
                var name = EventFacts.FileName(first);
                if (name.Equals("Start-Process", StringComparison.OrdinalIgnoreCase) || name.Equals("saps", StringComparison.OrdinalIgnoreCase) || name.Equals("start", StringComparison.OrdinalIgnoreCase))
                {
                    var words = CommandFact.Words(StartOptions.Replace(rest.Replace('\'', '"'), " ").Replace(',', ' ')).SelectMany(w => w.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();
                    if (words.Count == 0) continue;
                    name = EventFacts.FileName(words[0]);
                    statement = string.Join(' ', words);
                }
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                if (programs.Contains(name)) yield return new CommandFact(statement);
            }
        }

        /// <summary>
        /// The statements that can start something, from their first word on: without „$x = ” and the call operators &amp; and . Left out are a text in quotation marks that no
        /// operator calls and the „name = value” lines of a table: PowerShell runs neither.
        /// </summary>
        public IEnumerable<string> Starts()
        {
            foreach (var raw in Statements(Code))
            {
                var bare = Assignment.Replace(raw.Trim(), "");
                var called = bare.TrimStart('&', '.', ' ', '\t');
                if (called.Length == 0 || called[0] is '"' or '\'' && called.Length == bare.Length || TableLine.IsMatch(called)) continue;
                yield return called;
            }
        }

        private static readonly Regex TableLine = new(@"^[\w.-]+\s*=", RegexOptions.CultureInvariant);

        private static readonly Regex Assignment = new(@"^(?:\[[\w.\[\]]+\]\s*)?\$[\w:]+\s*\+?=\s*", RegexOptions.CultureInvariant);
        // the options of Start-Process itself, with the value of those that take one; -FilePath and -ArgumentList only lose their name
        private static readonly Regex StartOptions = new(@"-(?:Verb|WindowStyle|WorkingDirectory|Credential|RedirectStandard\w+)\s+(?:""[^""]*""|\S+)|-[A-Za-z]+(?=\s|$)(?<=-(?:FilePath|ArgumentList|Args|NoNewWindow|Wait|PassThru|LoadUserProfile|UseNewEnvironment))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The statements of the code: split at line ends, ; | and brackets, never inside quotation marks; a line that ends in ` goes on.</summary>
        internal static IEnumerable<string> Statements(string code)
        {
            char quote = '\0';
            int from = 0;
            for (int i = 0; i < code.Length; i++)
            {
                char c = code[i];
                if (c == '`' && quote != '\'') { i++; continue; }
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c is '"' or '\'') { quote = c; continue; }
                if (c is '\n' or ';' or '|' or '{' or '}' or '(' or ')')
                {
                    if (i > from) yield return code[from..i].Replace("`\r", " ").Replace("`", "");
                    from = i + 1;
                }
            }
            if (from < code.Length) yield return code[from..];
        }

        /// <summary>
        /// The script without „# …” and „&lt;# … #&gt;”. A # inside a text or a word (a color, „C#”) is not a comment. The later part of a long script can start inside a
        /// comment that was opened in the part before: up to its end it is a comment too.
        /// </summary>
        internal static string WithoutComments(string text, bool continued = false) => Read(text, continued).Code;

        /// <summary>The code without its comments, and where the texts in quotation marks stand in it (without the marks).</summary>
        private static (string Code, List<(int From, int To)> Literals) Read(string text, bool continued)
        {
            var literals = new List<(int From, int To)>();
            int i = 0, opened = 0;
            if (continued && text.IndexOf("#>", StringComparison.Ordinal) is >= 0 and var close && (text.IndexOf("<#", StringComparison.Ordinal) is var open && (open < 0 || open > close))) i = close + 2;
            var sb = new StringBuilder(text.Length);
            char quote = '\0';
            bool here = false;   // inside @" … "@ or @' … '@
            for (; i < text.Length; i++)
            {
                char c = text[i];
                if (here)
                {
                    if (c == quote && i + 1 < text.Length && text[i + 1] == '@' && (i == 0 || text[i - 1] == '\n')) { here = false; quote = '\0'; literals.Add((opened, sb.Length)); }
                }
                else if (quote != '\0')
                {
                    if (c == '`' && quote == '"' && i + 1 < text.Length) { sb.Append(c); c = text[++i]; }
                    else if (c == quote) { quote = '\0'; literals.Add((opened, sb.Length)); }
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                    opened = sb.Length + 1;
                    here = i > 0 && text[i - 1] == '@' && i + 1 < text.Length && text[i + 1] is '\r' or '\n';
                }
                else if (c == '<' && i + 1 < text.Length && text[i + 1] == '#')
                {
                    int end = text.IndexOf("#>", i + 2, StringComparison.Ordinal);
                    if (end < 0) break;
                    i = end + 1;
                    c = ' ';
                }
                else if (c == '#' && (i == 0 || char.IsWhiteSpace(text[i - 1]) || text[i - 1] is ';' or '(' or ')' or '{' or '}' or '|' or ','))
                {
                    int end = text.IndexOf('\n', i);
                    if (end < 0) break;
                    i = end;
                    c = '\n';
                }
                sb.Append(c);
            }
            return (sb.ToString(), literals);
        }

        private static readonly Regex LooksFor = new(@"(?:\s-(?:[ic]?(?:not)?(?:match|like|contains|in|eq|ne)|Pattern|SimpleMatch)|\.(?:Contains|IndexOf|StartsWith|EndsWith)\s*\()[\s(@]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ListSeparator = new(@"^(?=[^,\n]*[,\n])[\s,]*$", RegexOptions.CultureInvariant);
        // one word or one pattern: no space, no address, no variable and no second statement, so nothing that PowerShell could run
        private static readonly Regex OnlyAPattern = new(@"^(?!.*\$[\w(])[^\s/'"";=,&{}]+$", RegexOptions.CultureInvariant);
        // & $words[2] … runs a word that was hidden in a list
        private static readonly Regex RunsFromList = new(@"[&.]\s*(?:\(\s*)?\$\w+\s*\[", RegexOptions.CultureInvariant);

        private static string WithoutSearchedWords(string code, List<(int From, int To)> literals)
        {
            if (literals.Count == 0) return code;
            char[]? acting = null;
            bool runsFromList = RunsFromList.IsMatch(code);
            for (int first = 0, next; first < literals.Count; first = next)
            {
                for (next = first + 1; next < literals.Count && ListSeparator.IsMatch(code[(literals[next - 1].To + 1)..(literals[next].From - 1)]);) next++;
                int start = literals[first].From - 1, end = literals[next - 1].To + 1;
                bool searched = LooksFor.IsMatch(code[Math.Max(0, start - 40)..start]);
                // ('x','y','iex')[2] picks a word of the list to run it
                bool list = next - first >= 3 && !code[end..Math.Min(code.Length, end + 12)].TrimStart(' ', '\r', '\n', ')').StartsWith('[');
                for (int i = first; i < next; i++)
                {
                    var (from, to) = literals[i];
                    var word = code[from..to];
                    if (searched ? code[from - 1] == '"' && word.Contains("$(", StringComparison.Ordinal) : !(!runsFromList && (list || word.Contains('|')) && OnlyAPattern.IsMatch(word))) continue;
                    acting ??= code.ToCharArray();
                    Array.Fill(acting, ' ', from, to - from);
                }
            }
            return acting is null ? code : new string(acting);
        }
    }
}
