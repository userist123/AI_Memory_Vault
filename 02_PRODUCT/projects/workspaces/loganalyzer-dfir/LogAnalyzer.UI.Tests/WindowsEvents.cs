using System;
using System.Linq;
using System.Net;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// Events exactly as Windows writes them: the XML of EventRecord.ToXml (apostrophes, the System part with its own Channel and Computer, every named field of the event)
    /// and the English message. <see cref="Translated"/> gives the message in another language, <see cref="MessageOnly"/> drops the XML.
    /// </summary>
    internal static class WindowsEvents
    {
        public const string Host = "LAB-PC";
        public static readonly DateTime T0 = new(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc);
        private const string Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

        private static string Xml(int id, string provider, string channel, string data) =>
            $"<Event xmlns='{Ns}'><System><Provider Name='{provider}'/><EventID>{id}</EventID><Channel>{channel}</Channel><Computer>{Host}</Computer><Security/></System>{data}</Event>";

        public static string Data(params (string Name, string? Value)[] fields) =>
            "<EventData>" + string.Concat(fields.Select(f => f.Value is null ? $"<Data Name='{f.Name}'/>" : $"<Data Name='{f.Name}'>{WebUtility.HtmlEncode(f.Value).Replace("&quot;", "\"").Replace("&#39;", "'")}</Data>")) + "</EventData>";

        public static ParsedEvent Event(int id, string provider, string channel, string message, string data, int minute = 0) => new()
        {
            EventId = id, ProviderName = provider, MachineName = Host, TimeCreated = T0.AddMinutes(minute), Message = message, XmlData = Xml(id, provider, channel, data), Level = "Information",
        };

        public const string Security = "Microsoft-Windows-Security-Auditing", Sysmon = "Microsoft-Windows-Sysmon", PowerShell = "Microsoft-Windows-PowerShell", Scm = "Service Control Manager";

        private static string Subject(string user, string heading = "Subject") =>
            $"{heading}:\r\n\tSecurity ID:\t\tLAB\\{user}\r\n\tAccount Name:\t\t{user}\r\n\tAccount Domain:\t\tLAB\r\n\tLogon ID:\t\t0x4C2B1\r\n\r\n";

        private static (string, string?)[] SubjectData(string user) =>
            [("SubjectUserSid", user is "SYSTEM" or "LAB-PC$" ? "S-1-5-18" : "S-1-5-21-1-2-3-1104"), ("SubjectUserName", user), ("SubjectDomainName", "LAB"), ("SubjectLogonId", "0x4c2b1")];

        /// <summary>Security 4688. A null command line is a station whose audit of command lines is off.</summary>
        public static ParsedEvent Started(string program, string? commandLine, string parent = @"C:\Windows\explorer.exe", string user = "ana", int minute = 0) =>
            Event(4688, Security, "Security",
                "A new process has been created.\r\n\r\n" + Subject(user, "Creator Subject") +
                "Target Subject:\r\n\tSecurity ID:\t\tNULL SID\r\n\tAccount Name:\t\t-\r\n\tAccount Domain:\t\t-\r\n\tLogon ID:\t\t0x0\r\n\r\n" +
                $"Process Information:\r\n\tNew Process ID:\t\t0x1a2c\r\n\tNew Process Name:\t{program}\r\n\tToken Elevation Type:\t%%1936\r\n\tMandatory Label:\t\tMandatory Label\\Medium Mandatory Level\r\n" +
                $"\tCreator Process ID:\t0xf10\r\n\tCreator Process Name:\t{parent}\r\n\tProcess Command Line:\t{commandLine}\r\n\r\n" +
                "Token Elevation Type indicates the type of token that was assigned to the new process in accordance with User Account Control policy.\r\n\r\n" +
                "Type 1 is a full token with no privileges removed or groups disabled.  A full token is only used if User Account Control is disabled or if the user is the built-in Administrator account or a service account.",
                Data([.. SubjectData(user), ("NewProcessId", "0x1a2c"), ("NewProcessName", program), ("TokenElevationType", "%%1936"), ("ProcessId", "0xf10"), ("CommandLine", commandLine),
                      ("TargetUserSid", "S-1-0-0"), ("TargetUserName", "-"), ("TargetDomainName", "-"), ("TargetLogonId", "0x0"), ("ParentProcessName", parent), ("MandatoryLabel", "S-1-16-8192")]), minute);

        /// <summary>Sysmon 1.</summary>
        public static ParsedEvent SysmonStarted(string program, string commandLine, string parent = @"C:\Windows\explorer.exe", string? originalName = null, string user = "ana") =>
            Event(1, Sysmon, "Microsoft-Windows-Sysmon/Operational",
                $"Process Create:\r\nRuleName: -\r\nUtcTime: 2026-11-20 09:00:00.000\r\nProcessGuid: {{0}}\r\nProcessId: 6700\r\nImage: {program}\r\nFileVersion: 1.0\r\nDescription: -\r\nProduct: -\r\nCompany: -\r\n" +
                $"OriginalFileName: {originalName ?? "-"}\r\nCommandLine: {commandLine}\r\nCurrentDirectory: C:\\\r\nUser: LAB\\{user}\r\nParentImage: {parent}\r\nParentCommandLine: {parent}",
                Data(("RuleName", "-"), ("UtcTime", "2026-11-20 09:00:00.000"), ("ProcessGuid", "{0}"), ("ProcessId", "6700"), ("Image", program), ("FileVersion", "1.0"), ("Description", "-"),
                     ("OriginalFileName", originalName ?? "-"), ("CommandLine", commandLine), ("CurrentDirectory", @"C:\"), ("User", $@"LAB\{user}"), ("ParentImage", parent), ("ParentCommandLine", parent)));

        /// <summary>PowerShell 4104.</summary>
        public static ParsedEvent Script(string text, string path = "", int part = 1, int of = 1) =>
            Event(4104, PowerShell, "Microsoft-Windows-PowerShell/Operational", $"Creating Scriptblock text ({part} of {of}):\r\n{text}\r\n\r\nScriptBlock ID: 00000000-0000-0000-0000-000000000001\r\nPath: {path}",
                Data(("MessageNumber", part.ToString()), ("MessageTotal", of.ToString()), ("ScriptBlockText", text), ("ScriptBlockId", "00000000-0000-0000-0000-000000000001"), ("Path", path)));

        /// <summary>Windows PowerShell 400: an engine starts; its lines have no names, only „HostApplication=”.</summary>
        public static ParsedEvent EngineStarted(string hostApplication)
        {
            var text = $"\tNewEngineState=Available\r\n\tPreviousEngineState=None\r\n\r\n\tSequenceNumber=13\r\n\r\n\tHostName=ConsoleHost\r\n\tHostVersion=5.1.22621.4391\r\n\tHostApplication={hostApplication}\r\n\tEngineVersion=5.1.22621.4391\r\n\tCommandLine=";
            return Event(400, "PowerShell", "Windows PowerShell", "Engine state is changed from None to Available. \r\n\r\nDetails: \r\n" + text,
                $"<EventData><Data>Available</Data><Data>None</Data><Data>{WebUtility.HtmlEncode(text)}</Data></EventData>");
        }

        /// <summary>System 7045: names the account the service runs as, never who installed it.</summary>
        public static ParsedEvent ServiceInstalled(string name, string file, string type = "user mode service", string start = "auto start", string account = "LocalSystem") =>
            Event(7045, Scm, "System", $"A service was installed in the system.\r\n\r\nService Name:  {name}\r\nService File Name:  {file}\r\nService Type:  {type}\r\nService Start Type:  {start}\r\nService Account:  {account}",
                Data(("ServiceName", name), ("ImagePath", file), ("ServiceType", type), ("StartType", start), ("AccountName", account)));

        /// <summary>Security 4697.</summary>
        public static ParsedEvent ServiceInstalledAudit(string name, string file, string user = "ana", string type = "0x10", string start = "2") =>
            Event(4697, Security, "Security", "A service was installed in the system.\r\n\r\n" + Subject(user) +
                $"Service Information:\r\n\tService Name: \t\t{name}\r\n\tService File Name:\t{file}\r\n\tService Type: \t\t{type}\r\n\tService Start Type:\t{start}\r\n\tService Account: \t\tLocalSystem",
                Data([.. SubjectData(user), ("ServiceName", name), ("ServiceFileName", file), ("ServiceType", type), ("ServiceStartType", start), ("ServiceAccount", "LocalSystem")]));

        /// <summary>Sysmon 6.</summary>
        public static ParsedEvent DriverLoaded(string file) =>
            Event(6, Sysmon, "Microsoft-Windows-Sysmon/Operational", $"Driver loaded:\r\nRuleName: -\r\nUtcTime: 2026-11-20 09:00:00.000\r\nImageLoaded: {file}\r\nHashes: SHA256=00\r\nSigned: true\r\nSignature: x\r\nSignatureStatus: Valid",
                Data(("RuleName", "-"), ("ImageLoaded", file), ("Hashes", "SHA256=00"), ("Signed", "true"), ("Signature", "x"), ("SignatureStatus", "Valid")));

        /// <summary>Sysmon 10.</summary>
        public static ParsedEvent ProcessOpened(string source, string target, string mask, string callTrace = @"C:\Windows\SYSTEM32\ntdll.dll+9d4e4|C:\Windows\System32\KERNELBASE.dll+2c0fe") =>
            Event(10, Sysmon, "Microsoft-Windows-Sysmon/Operational", $"Process accessed:\r\nRuleName: -\r\nSourceImage: {source}\r\nTargetImage: {target}\r\nGrantedAccess: {mask}\r\nCallTrace: {callTrace}\r\nSourceUser: LAB\\ana\r\nTargetUser: NT AUTHORITY\\SYSTEM",
                Data(("RuleName", "-"), ("SourceProcessId", "6700"), ("SourceImage", source), ("TargetProcessId", "780"), ("TargetImage", target), ("GrantedAccess", mask), ("CallTrace", callTrace), ("SourceUser", @"LAB\ana"), ("TargetUser", @"NT AUTHORITY\SYSTEM")));

        private static readonly (int Id, string Message, string Group)[] Memberships =
        [
            (4728, "A member was added to a security-enabled global group.", "Group"), (4729, "A member was removed from a security-enabled global group.", "Group"),
            (4732, "A member was added to a security-enabled local group.", "Group"), (4733, "A member was removed from a security-enabled local group.", "Group"),
            (4756, "A member was added to a security-enabled universal group.", "Group"), (4757, "A member was removed from a security-enabled universal group.", "Group"),
        ];

        /// <summary>
        /// Security 4728 … 4757. For a local account Windows writes „-” as the member's name and only the SID; the rendered message shows the name instead of the SID.
        /// </summary>
        public static ParsedEvent GroupChanged(int id, string memberName, string memberSid, string group, string groupSid, string by = "admin.lab", string groupDomain = "Builtin", string shownMember = @"LAB-PC\ana") =>
            Event(id, Security, "Security", Memberships.Single(m => m.Id == id).Message + "\r\n\r\n" + Subject(by) +
                $"Member:\r\n\tSecurity ID:\t\t{shownMember}\r\n\tAccount Name:\t\t{memberName}\r\n\r\nGroup:\r\n\tSecurity ID:\t\t{(groupDomain == "Builtin" ? "BUILTIN" : groupDomain)}\\{group}\r\n\tGroup Name:\t\t{group}\r\n\tGroup Domain:\t\t{groupDomain}\r\n\r\nAdditional Information:\r\n\tPrivileges:\t\t-",
                Data([("MemberName", memberName), ("MemberSid", memberSid), ("TargetUserName", group), ("TargetDomainName", groupDomain), ("TargetSid", groupSid), .. SubjectData(by), ("PrivilegeList", "-")]));

        /// <summary>Security 4720.</summary>
        public static ParsedEvent AccountCreated(string name, string by = "admin.lab", string domain = Host) =>
            Event(4720, Security, "Security", "A user account was created.\r\n\r\n" + Subject(by) + $"New Account:\r\n\tSecurity ID:\t\t{domain}\\{name}\r\n\tAccount Name:\t\t{name}\r\n\tAccount Domain:\t\t{domain}\r\n\r\nAttributes:\r\n\tSAM Account Name:\t{name}",
                Data([("TargetUserName", name), ("TargetDomainName", domain), ("TargetSid", "S-1-5-21-1-2-3-1105"), .. SubjectData(by), ("PrivilegeList", "-"), ("SamAccountName", name)]));

        /// <summary>Security 4726.</summary>
        public static ParsedEvent AccountDeleted(string name, string by = "admin.lab", string domain = Host) =>
            Event(4726, Security, "Security", "A user account was deleted.\r\n\r\n" + Subject(by) + $"Target Account:\r\n\tSecurity ID:\t\tS-1-5-21-1-2-3-1105\r\n\tAccount Name:\t\t{name}\r\n\tAccount Domain:\t\t{domain}\r\n\r\nAdditional Information:\r\n\tPrivileges\t-",
                Data([("TargetUserName", name), ("TargetDomainName", domain), ("TargetSid", "S-1-5-21-1-2-3-1105"), .. SubjectData(by), ("PrivilegeList", "-")]));

        /// <summary>Security 4719: %%8448 / %%8450 = success / failure removed, %%8449 / %%8451 = added.</summary>
        public static ParsedEvent AuditPolicyChanged(string by, string changes, string subcategory = "{0cce922b-69ae-11d9-bed3-505054503030}", int minute = 0) =>
            Event(4719, Security, "Security", "System audit policy was changed.\r\n\r\n" + Subject(by) +
                $"Audit Policy Change:\r\n\tCategory:\t\tDetailed Tracking\r\n\tSubcategory:\t\tProcess Creation\r\n\tSubcategory GUID:\t{subcategory}\r\n\tChanges:\t\t" +
                changes.Replace("%%8448", "Success removed").Replace("%%8449", "Success Added").Replace("%%8450", "Failure removed").Replace("%%8451", "Failure added"),
                Data([.. SubjectData(by), ("CategoryId", "%%8276"), ("SubcategoryId", "%%13312"), ("SubcategoryGuid", subcategory), ("AuditPolicyChanges", changes)]), minute);

        /// <summary>System 104 / Security 1102: their fields are in UserData.</summary>
        public static ParsedEvent LogCleared(int id, string channel, string by = "ana") =>
            Event(id, "Microsoft-Windows-Eventlog", id == 104 ? "System" : "Security", id == 104 ? $"The {channel} log file was cleared." : "The audit log was cleared.\r\n" + Subject(by),
                $"<UserData><LogFileCleared xmlns='http://manifests.microsoft.com/win/2004/08/windows/eventlog'><SubjectUserSid>S-1-5-21-1-2-3-1104</SubjectUserSid><SubjectUserName>{by}</SubjectUserName><SubjectDomainName>LAB</SubjectDomainName><SubjectLogonId>0x4c2b1</SubjectLogonId>" +
                (id == 104 ? $"<Channel>{channel}</Channel><BackupPath></BackupPath>" : "") + "</LogFileCleared></UserData>");

        /// <summary>Security 6416.</summary>
        public static ParsedEvent DeviceRecognised(string deviceId, string name, string className, string classId, string compatibleIds, int minute = 0) =>
            Event(6416, Security, "Security", "A new external device was recognized by the system.\r\n\r\n" + Subject("LAB-PC$") +
                $"Device ID:\t{deviceId}\r\n\r\nDevice Name:\t{name}\r\n\r\nClass ID:\t\t{classId}\r\n\r\nClass Name:\t{className}\r\n\r\nVendor IDs:\t-\r\n\r\nCompatible IDs:\t{compatibleIds}\r\n\r\nLocation Information:\t-",
                Data([.. SubjectData("LAB-PC$"), ("DeviceId", deviceId), ("DeviceDescription", name), ("ClassId", classId), ("ClassName", className), ("VendorIds", "-"), ("CompatibleIds", compatibleIds), ("LocationInformation", "-")]), minute);

        /// <summary>UserPnp 20001: a driver was installed for a device.</summary>
        public static ParsedEvent DriverInstalled(string instanceId, string setupClass, string description) =>
            Event(20001, "Microsoft-Windows-UserPnp", "System", $"Driver Management concluded the process to install driver disk.inf for Device Instance ID {instanceId} with the following status: 0x0.",
                $"<UserData><InstallDeviceID xmlns='http://manifests.microsoft.com/win/2004/08/windows/userpnp'><DriverName>disk.inf</DriverName><DriverVersion>10.0.22621.1</DriverVersion><DriverProvider>Microsoft</DriverProvider><DeviceInstanceID>{WebUtility.HtmlEncode(instanceId)}</DeviceInstanceID>" +
                $"<SetupClass>{setupClass}</SetupClass><RebootOption>false</RebootOption><UpgradeDevice>false</UpgradeDevice><IsDriverOEM>false</IsDriverOEM><InstallStatus>0x0</InstallStatus><DriverDescription>{description}</DriverDescription></InstallDeviceID></UserData>");

        /// <summary>UserPnp 20003: a service was added for a device.</summary>
        public static ParsedEvent DeviceServiceAdded(string instanceId, string service) =>
            Event(20003, "Microsoft-Windows-UserPnp", "System", $"Driver Management has concluded the process to add Service {service} for Device Instance ID {instanceId} with the following status: 0.",
                $"<UserData><AddServiceID xmlns='http://manifests.microsoft.com/win/2004/08/windows/userpnp'><ServiceName>{service}</ServiceName><DriverFileName>\\SystemRoot\\System32\\drivers\\{service}.sys</DriverFileName><DeviceInstanceID>{WebUtility.HtmlEncode(instanceId)}</DeviceInstanceID>" +
                "<PrimaryService>true</PrimaryService><UpdateService>true</UpdateService><AddServiceStatus>0</AddServiceStatus></AddServiceID></UserData>");

        /// <summary>Kernel-PnP 400 / 410: a device was configured / started.</summary>
        public static ParsedEvent DeviceConfigured(string instanceId, string classGuid, string service = "", int id = 410, int minute = 0) =>
            Event(id, "Microsoft-Windows-Kernel-PnP", "Microsoft-Windows-Kernel-PnP/Configuration", $"Device {instanceId} was {(id == 400 ? "configured" : "started")}.",
                Data(("DeviceInstanceId", instanceId), ("DriverName", "disk.inf"), ("ClassGuid", classGuid), ("ServiceName", service), ("LowerFilters", null), ("UpperFilters", null), ("Problem", "0x0"), ("Status", "0x0")), minute);

        /// <summary>A row this application makes from the USB history of a triage table.</summary>
        public static ParsedEvent UsbHistoryRow(string key, string serial, string name) => new()
        {
            EventId = 20110, ProviderName = "Triage-UsbHistory", MachineName = Host, TimeCreated = T0.AddDays(3), Level = "Info", Message = $"[USB Stor] Dispozitiv: {name} | ID: {key} | Serial: {serial}",
            XmlData = $"<UsbDevice><Device>{key}</Device><Serial>{serial}</Serial><FriendlyName>{name}</FriendlyName></UsbDevice>",
        };

        /// <summary>Security 4672: what Windows writes at every logon with administrator rights, SYSTEM included.</summary>
        public static ParsedEvent PrivilegesAssigned(string user, int minute = 0) =>
            Event(4672, Security, "Security", "Special privileges assigned to new logon.\r\n\r\n" + Subject(user) +
                "Privileges:\t\tSeSecurityPrivilege\r\n\t\t\tSeTakeOwnershipPrivilege\r\n\t\t\tSeLoadDriverPrivilege\r\n\t\t\tSeBackupPrivilege\r\n\t\t\tSeRestorePrivilege\r\n\t\t\tSeDebugPrivilege\r\n\t\t\tSeSystemEnvironmentPrivilege\r\n\t\t\tSeImpersonatePrivilege",
                Data([.. SubjectData(user), ("PrivilegeList", "SeSecurityPrivilege\r\n\t\t\tSeTakeOwnershipPrivilege\r\n\t\t\tSeLoadDriverPrivilege\r\n\t\t\tSeBackupPrivilege\r\n\t\t\tSeRestorePrivilege\r\n\t\t\tSeDebugPrivilege\r\n\t\t\tSeSystemEnvironmentPrivilege\r\n\t\t\tSeImpersonatePrivilege")]), minute);

        /// <summary>Security 4624.</summary>
        public static ParsedEvent LoggedOn(string user, int logonType, string ip = "-", int minute = 0, string? station = null)
        {
            var e = Event(4624, Security, "Security", "An account was successfully logged on.\r\n\r\n" + Subject("LAB-PC$") + $"Logon Information:\r\n\tLogon Type:\t\t{logonType}\r\n\tElevated Token:\t\tYes\r\n\r\n" +
                $"New Logon:\r\n\tSecurity ID:\t\tLAB\\{user}\r\n\tAccount Name:\t\t{user}\r\n\tAccount Domain:\t\tLAB\r\n\r\nNetwork Information:\r\n\tWorkstation Name:\t-\r\n\tSource Network Address:\t{ip}\r\n\tSource Port:\t\t0",
                Data([.. SubjectData("LAB-PC$"), ("TargetUserSid", "S-1-5-21-1-2-3-1104"), ("TargetUserName", user), ("TargetDomainName", "LAB"), ("TargetLogonId", "0x5"), ("LogonType", logonType.ToString()), ("LogonProcessName", "User32"),
                      ("AuthenticationPackageName", "Negotiate"), ("WorkstationName", "-"), ("LogonGuid", "{0}"), ("IpAddress", ip), ("IpPort", "0"), ("ElevatedToken", "%%1842")]), minute);
            if (station is not null) e.MachineName = station;
            return e;
        }

        /// <summary>Security 4625; the reason is in SubStatus: 0xc000006a = wrong password.</summary>
        public static ParsedEvent LogonFailed(string user, string ip, int minute = 0, string subStatus = "0xc000006a", int logonType = 3) =>
            Event(4625, Security, "Security", "An account failed to log on.\r\n\r\n" + Subject("LAB-PC$") + $"Logon Type:\t\t\t{logonType}\r\n\r\nAccount For Which Logon Failed:\r\n\tSecurity ID:\t\tNULL SID\r\n\tAccount Name:\t\t{user}\r\n\tAccount Domain:\t\tLAB\r\n\r\n" +
                $"Failure Information:\r\n\tFailure Reason:\t\tUnknown user name or bad password.\r\n\tStatus:\t\t\t0xC000006D\r\n\tSub Status:\t\t{subStatus}\r\n\r\nNetwork Information:\r\n\tWorkstation Name:\t-\r\n\tSource Network Address:\t{ip}\r\n\tSource Port:\t\t0",
                Data([.. SubjectData("LAB-PC$"), ("TargetUserSid", "S-1-0-0"), ("TargetUserName", user), ("TargetDomainName", "LAB"), ("Status", "0xc000006d"), ("FailureReason", "%%2313"), ("SubStatus", subStatus), ("LogonType", logonType.ToString()),
                      ("LogonProcessName", "NtLmSsp"), ("AuthenticationPackageName", "NTLM"), ("WorkstationName", "-"), ("IpAddress", ip), ("IpPort", "0")]), minute);

        /// <summary>Security 4663 (a right was used on an object) or 4656 (a handle was asked for). File rights: 0x1 read, 0x2 write, 0x4 append, 0x10000 delete or rename.</summary>
        public static ParsedEvent FileAccessed(string path, string mask, string user = "ana", int minute = 0, int id = 4663, string process = @"C:\Windows\explorer.exe", string type = "File") =>
            Event(id, Security, "Security", (id == 4656 ? "A handle to an object was requested." : "An attempt was made to access an object.") + "\r\n\r\n" + Subject(user) +
                $"Object:\r\n\tObject Server:\t\tSecurity\r\n\tObject Type:\t\t{type}\r\n\tObject Name:\t\t{path}\r\n\tHandle ID:\t\t0x1bc\r\n\tResource Attributes:\t-\r\n\r\n" +
                $"Process Information:\r\n\tProcess ID:\t\t0x458\r\n\tProcess Name:\t\t{process}\r\n\r\nAccess Request Information:\r\n\tAccesses:\t\tWriteData (or AddFile)\r\n\t\t\t\t\r\n\tAccess Mask:\t\t{mask}",
                Data([.. SubjectData(user), ("ObjectServer", "Security"), ("ObjectType", type), ("ObjectName", path), ("HandleId", "0x1bc"), ("AccessList", "%%4417\r\n\t\t\t\t"), ("AccessMask", mask), ("ProcessId", "0x458"), ("ProcessName", process), ("ResourceAttributes", "-")]), minute);

        /// <summary>Security 5145: a client asked for a file of a share.</summary>
        public static ParsedEvent ShareAccessed(string share, string file, string mask, string user = "ana", int minute = 0) =>
            Event(5145, Security, "Security", "A network share object was checked to see whether client can be granted desired access.\r\n\t\r\n" + Subject(user) +
                $"Network Information:\t\r\n\tObject Type:\t\tFile\r\n\tSource Address:\t\t192.0.2.20\r\n\tSource Port:\t\t56926\r\n\t\r\nShare Information:\r\n\tShare Name:\t\t{share}\r\n\tShare Path:\t\t\\??\\D:\\Date\r\n\tRelative Target Name:\t{file}\r\n\r\nAccess Request Information:\r\n\tAccess Mask:\t\t{mask}\r\n\tAccesses:\t\tWriteData (or AddFile)\r\n\t\t\t\t",
                Data([.. SubjectData(user), ("ObjectType", "File"), ("IpAddress", "192.0.2.20"), ("IpPort", "56926"), ("ShareName", share), ("ShareLocalPath", @"\??\D:\Date"), ("RelativeTargetName", file), ("AccessMask", mask), ("AccessList", "%%4417\r\n\t\t\t\t"), ("AccessReason", "-")]), minute);

        // ---- what a domain controller writes

        private static ParsedEvent OnController(ParsedEvent e, string controller = "SRV-AD01")
        {
            e.MachineName = controller + ".lab.local";
            e.XmlData = e.XmlData!.Replace($"<Computer>{Host}</Computer>", $"<Computer>{controller}.lab.local</Computer>");
            return e;
        }

        /// <summary>Security 4769: a service ticket was asked for. Encryption 0x17 = RC4, 0x12 = AES-256.</summary>
        public static ParsedEvent ServiceTicket(string account, string service, string encryption = "0x17", string ip = "::ffff:192.0.2.31", int minute = 0, string status = "0x0") =>
            OnController(Event(4769, Security, "Security", "A Kerberos service ticket was requested.\r\n\r\n" +
                $"Account Information:\r\n\tAccount Name:\t\t{account}@LAB.LOCAL\r\n\tAccount Domain:\t\tLAB.LOCAL\r\n\tLogon GUID:\t\t{{0}}\r\n\r\nService Information:\r\n\tService Name:\t\t{service}\r\n\tService ID:\t\tLAB\\{service}\r\n\r\n" +
                $"Network Information:\r\n\tClient Address:\t\t{ip}\r\n\tClient Port:\t\t49272\r\n\r\nAdditional Information:\r\n\tTicket Options:\t\t0x40810000\r\n\tTicket Encryption Type:\t{encryption}\r\n\tFailure Code:\t\t{status}\r\n\tTransited Services:\t-\r\n\r\n" +
                "This event is generated every time access is requested to a resource such as a computer or a Windows service.",
                Data(("TargetUserName", account + "@LAB.LOCAL"), ("TargetDomainName", "LAB.LOCAL"), ("ServiceName", service), ("ServiceSid", "S-1-5-21-1-2-3-1108"), ("TicketOptions", "0x40810000"), ("TicketEncryptionType", encryption),
                     ("IpAddress", ip), ("IpPort", "49272"), ("Status", status), ("LogonGuid", "{0}"), ("TransmittedServices", "-")), minute));

        /// <summary>Security 4768: a TGT was asked for. Pre-authentication 2 = a password, 15 = a smart card, 0 = none.</summary>
        public static ParsedEvent LogonTicket(string account, string preAuthentication = "2", string encryption = "0x12", string ip = "::ffff:192.0.2.31", int minute = 0, string status = "0x0") =>
            OnController(Event(4768, Security, "Security", "A Kerberos authentication ticket (TGT) was requested.\r\n\r\n" +
                $"Account Information:\r\n\tAccount Name:\t\t{account}\r\n\tSupplied Realm Name:\tLAB\r\n\tUser ID:\t\t\tLAB\\{account}\r\n\r\nService Information:\r\n\tService Name:\t\tkrbtgt\r\n\tService ID:\t\tLAB\\krbtgt\r\n\r\n" +
                $"Network Information:\r\n\tClient Address:\t\t{ip}\r\n\tClient Port:\t\t49273\r\n\r\nAdditional Information:\r\n\tTicket Options:\t\t0x40810010\r\n\tResult Code:\t\t{status}\r\n\tTicket Encryption Type:\t{encryption}\r\n\tPre-Authentication Type:\t{preAuthentication}\r\n\r\n" +
                "Certificate Information:\r\n\tCertificate Issuer Name:\t\t\r\n\tCertificate Serial Number:\t\r\n\tCertificate Thumbprint:\t\t",
                Data(("TargetUserName", account), ("TargetDomainName", "LAB"), ("TargetSid", "S-1-5-21-1-2-3-1104"), ("ServiceName", "krbtgt"), ("ServiceSid", "S-1-5-21-1-2-3-502"), ("TicketOptions", "0x40810010"), ("Status", status),
                     ("TicketEncryptionType", encryption), ("PreAuthType", preAuthentication), ("IpAddress", ip), ("IpPort", "49273"), ("CertIssuerName", null), ("CertSerialNumber", null), ("CertThumbprint", null)), minute));

        public const string GetChanges = "{1131f6aa-9c07-11d1-f79f-00c04fc2dcd2}", GetChangesAll = "{1131f6ad-9c07-11d1-f79f-00c04fc2dcd2}";

        /// <summary>Security 4662: an account used extended rights on the domain object; the message has „Subject :” with a space.</summary>
        public static ParsedEvent DirectoryObjectUsed(string by, string right, int minute = 0) =>
            OnController(Event(4662, Security, "Security", "An operation was performed on an object.\r\n\r\n" + Subject(by, "Subject ") +
                "Object:\r\n\tObject Server:\t\tDS\r\n\tObject Type:\t\tdomainDNS\r\n\tObject Name:\t\tDC=lab,DC=local\r\n\tHandle ID:\t\t0x0\r\n\r\nOperation:\r\n\tOperation Type:\t\tObject Access\r\n\tAccesses:\t\tControl Access\r\n\t\t\t\t\r\n" +
                $"\tAccess Mask:\t\t0x100\r\n\tProperties:\t\tControl Access\r\n\t\t\t\t{right}\r\n\t{{19195a5b-6da0-11d0-afd3-00c04fd930c9}}\r\n\r\n\r\nAdditional Information:\r\n\tParameter 1:\t\t-\r\n\tParameter 2:\t\t",
                Data([.. SubjectData(by), ("ObjectServer", "DS"), ("ObjectType", "%{19195a5b-6da0-11d0-afd3-00c04fd930c9}"), ("ObjectName", "%{00000000-0000-0000-0000-000000000001}"), ("OperationType", "Object Access"), ("HandleId", "0x0"),
                      ("AccessList", "%%7688\r\n\t\t\t\t"), ("AccessMask", "0x100"), ("Properties", $"%%7688\r\n\t\t\t\t{right}\r\n\t{{19195a5b-6da0-11d0-afd3-00c04fd930c9}}\r\n"), ("AdditionalInfo", "-"), ("AdditionalInfo2", null)]), minute));

        /// <summary>Security 4742: a computer account was changed; every service name stands on its own line.</summary>
        public static ParsedEvent ComputerChanged(string computer, string by, params string[] servicePrincipalNames)
        {
            var names = servicePrincipalNames.Length == 0 ? "-" : string.Concat(servicePrincipalNames.Select(n => "\r\n\t\t" + n));
            return OnController(Event(4742, Security, "Security", "A computer account was changed.\r\n\r\n" + Subject(by) +
                $"Computer Account That Was Changed:\r\n\tSecurity ID:\t\tLAB\\{computer}\r\n\tAccount Name:\t\t{computer}\r\n\tAccount Domain:\t\tLAB\r\n\r\nChanged Attributes:\r\n\tSAM Account Name:\t-\r\n\tDisplay Name:\t\t-\r\n\tDNS Host Name:\t\t-\r\n\tService Principal Names:\t{names}\r\n\r\nAdditional Information:\r\n\tPrivileges:\t\t-",
                Data([("ComputerAccountChange", "-"), ("TargetUserName", computer), ("TargetDomainName", "LAB"), ("TargetSid", "S-1-5-21-1-2-3-1120"), .. SubjectData(by), ("PrivilegeList", "-"), ("SamAccountName", "-"), ("DisplayName", "-"), ("DnsHostName", "-"), ("ServicePrincipalNames", names)])));
        }

        /// <summary>Security 5136 (changed), 5137 (created) or 5141 (deleted): an object of the directory.</summary>
        public static ParsedEvent DirectoryObject(int id, string dn, string objectClass, string by) =>
            OnController(Event(id, Security, "Security", $"A directory service object was {(id == 5136 ? "modified" : id == 5137 ? "created" : "deleted")}.\r\n\t\r\n" + Subject(by) +
                $"Directory Service:\r\n\tName:\tlab.local\r\n\tType:\tActive Directory Domain Services\r\n\t\r\nObject:\r\n\tDN:\t{dn}\r\n\tGUID:\t{{0}}\r\n\tClass:\t{objectClass}\r\n\t\r\nOperation:\r\n\tCorrelation ID:\t{{0}}\r\n\tApplication Correlation ID:\t-",
                Data([("OpCorrelationID", "{0}"), ("AppCorrelationID", "-"), .. SubjectData(by), ("DSName", "lab.local"), ("DSType", "%%14676"), ("ObjectDN", dn), ("ObjectGUID", "{0}"), ("ObjectClass", objectClass)])));

        /// <summary>The same event on a Windows in another language: the message is translated, the XML is not.</summary>
        public static ParsedEvent Translated(ParsedEvent e)
        {
            e.Message = "Ein Ereignis wurde protokolliert.\r\n\r\nAntragsteller:\r\n\tKontoname:\t\tana\r\n\r\nProzessinformationen:\r\n\tNeuer Prozessname:\t…";
            return e;
        }

        /// <summary>The same event exported without its XML.</summary>
        public static ParsedEvent MessageOnly(ParsedEvent e)
        {
            e.XmlData = "";
            return e;
        }

        /// <summary>The same event exported with quotation marks around the attribute values.</summary>
        public static ParsedEvent Quoted(ParsedEvent e)
        {
            e.XmlData = e.XmlData!.Replace("<Data Name='", "<Data Name=\"").Replace("'>", "\">").Replace("'/>", "\"/>");
            return e;
        }
    }
}
