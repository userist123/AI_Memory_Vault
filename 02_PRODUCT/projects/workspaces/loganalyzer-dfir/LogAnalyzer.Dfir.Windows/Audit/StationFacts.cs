using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Native;
using Microsoft.Win32;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Windows.Audit;

public sealed record LocalAccount(string Name, string Sid, bool Disabled, bool PasswordRequired, bool PasswordExpires, bool LockedOut,
                                  DateTimeOffset? LastLogonUtc, bool IsAdministrator, bool IsRemoteDesktopUser, string Description,
                                  bool? PasswordChangeable = null);

/// <summary>One log record reduced to what the evaluation needs. Data holds EventData/UserData by name.</summary>
public sealed record LogFact(string Channel, int Id, DateTimeOffset TimeUtc, long RecordId, string UserSid, IReadOnlyDictionary<string, string> Data)
{
    /// <summary>The event's source as Windows names it. The same id means something else from another source; empty = not recorded (facts built by hand).</summary>
    public string Provider { get; init; } = "";
}

public sealed record NetworkProfileFact(string Name, string Kind, DateTime? CreatedLocal, DateTime? LastConnectedLocal, string Description);

public sealed record UsbDeviceFact(string Device, string Serial, string FriendlyName, string Source);

public sealed record ChannelCoverage(string Channel, DateTimeOffset? OldestUtc, long Records, bool Readable, string Note);

/// <summary>An archived Security log Windows left on the station (Archive-Security-*.evtx, „archive when full”): the span of its events (check A18).</summary>
public sealed record SecurityArchiveFact(string File, DateTimeOffset? OldestUtc, DateTimeOffset? NewestUtc, string Error, string Computer = "");

public enum VolumeKind { Sistem, Fix, Amovibil }

/// <summary>
/// One volume as BitLocker reports it (Win32_EncryptableVolume). ProtectionStatus: 0 = neprotejat, 1 = protejat, 2 = necunoscut (for example an
/// encrypted medium that is still locked); null = Windows reported nothing for this drive. Protectors: KeyProtectorType codes (1 = TPM, 4 = TPM + PIN,
/// 3 = recovery password, ...); null = they could not be read.
/// </summary>
public sealed record VolumeFact(string Drive, VolumeKind Kind, int? ProtectionStatus, int? ConversionStatus, IReadOnlyList<int>? Protectors, string Note = "");

/// <summary>An antivirus registered in Windows Security Center (root\SecurityCenter2 AntiVirusProduct); ProductState is the raw bit field.</summary>
public sealed record AntivirusProductFact(string Name, uint? ProductState);

/// <summary>A shared folder or device (Win32_Share). Type 0x80000000 and above = the default administrative shares (C$, ADMIN$, IPC$).</summary>
public sealed record ShareFact(string Name, string Path, uint Type)
{
    public bool IsDefaultAdminShare => Type >= 0x80000000u;
}

/// <summary>The audit rules (SACL) of one classified folder from the procedure profile. AuditRules null = not read (see Error).</summary>
public sealed record FolderAuditFact(string Path, bool Exists, int? AuditRules, string Rules, string Error,
                                     IReadOnlyList<AuditRuleFact>? RuleList = null, string LinkTarget = "", string ShortPath = "");

/// <summary>One audit rule (SACL entry) of a classified folder: whose access is recorded, which rights, on success and / or failure, and whether files inherit it.</summary>
public sealed record AuditRuleFact(string Sid, string Account, int Rights, bool Success, bool Failure, bool InheritsToFiles);

/// <summary>A shortcut in a profile's Recent folder: the file it points to, the kind of drive and the volume serial (weaker evidence: the file was opened).</summary>
public sealed record ShellTraceFact(string Profile, string LnkPath, string Target, string DriveType, string VolumeSerial, DateTimeOffset? LnkModifiedUtc);

/// <summary>One installed Windows update (Win32_QuickFixEngineering).</summary>
public sealed record InstalledUpdateFact(string HotFixId, DateTime? InstalledOn, string Description);

/// <summary>Everything collected from the station for a control audit. Collection never changes the station.</summary>
public sealed class StationFacts
{
    public string Host { get; init; } = Environment.MachineName;
    public DateTimeOffset CollectedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PeriodStartUtc { get; init; }
    public DateTimeOffset PeriodEndUtc { get; init; }
    public bool IsAdministrator { get; init; }
    /// <summary>The edition's compile-time posture; decides which checks apply (see ControlApplicability). Default: the strictest, so a forgotten value never relaxes a rule.</summary>
    public LogAnalyzer.Core.Services.Edition.StationPosture Posture { get; init; } = LogAnalyzer.Core.Services.Edition.StationPosture.Standalone;
    /// <summary>The station's classification level from the procedure profile (checks A18, N14); empty = not defined, never guessed.</summary>
    public string StationLevel { get; set; } = "";
    /// <summary>The hashes of the profile's approved software read on the station (check S07); null = not collected (NEDETERMINAT).</summary>
    public ApprovedSoftwareIntegrity? SoftwareIntegrity { get; set; }
    /// <summary>
    /// The media of the transfer channels the procedure profile approves (check P14); null = the profile is unreadable or defines no channel, never guessed.
    /// </summary>
    public List<string>? ApprovedTransferMedia { get; set; }
    public List<LocalAccount> Accounts { get; init; } = [];
    public PasswordPolicy? PasswordPolicy { get; set; }
    public Dictionary<string, AuditSetting>? AuditPolicy { get; set; }
    public Dictionary<string, string> Settings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> DefenderExclusions { get; init; } = [];
    public List<NetworkProfileFact> NetworkProfiles { get; init; } = [];
    public List<string> ConnectedInterfacesNow { get; init; } = [];
    /// <summary>Configured or present ways out of the station, read passively (check N11); null = not collected.</summary>
    public List<EgressPathFact>? EgressPaths { get; set; }
    /// <summary>The sources of check N11 that could not be read ("name (reason)"): with any of them N11 is never CONFORM.</summary>
    public List<string> EgressUnread { get; init; } = [];
    /// <summary>What Windows Recall has left in the profiles of the station (check P20), with the profiles that could not be looked at; null = not looked at.</summary>
    public RecallFacts? Recall { get; set; }
    /// <summary>Result of the active N13 probe (Network edition only); null = not probed.</summary>
    public DomainControllerProbeResult? DomainController { get; set; }
    public List<UsbDeviceFact> UsbDevices { get; init; } = [];
    public List<LogFact> Logs { get; init; } = [];
    public List<ChannelCoverage> Coverage { get; init; } = [];
    public List<SecurityArchiveFact> SecurityArchives { get; init; } = [];
    /// <summary>Older archives left unread because of the read limit (check A18 says so; they never count as read or unreadable archives).</summary>
    public int SecurityArchivesNotRead { get; set; }
    public List<EvidenceGap> Gaps { get; init; } = [];

    // Air-gap station requirements (comparison 2026-10-12, rows A2-A16, B8, C8). For every list, null = the source could not be read.
    /// <summary>Every volume with a drive letter and its BitLocker state; null = BitLocker could not be queried (administrator).</summary>
    public List<VolumeFact>? Volumes { get; set; }
    /// <summary>Drive letters of the removable volumes connected now (readable without administrator rights).</summary>
    public List<string> RemovableDrivesNow { get; init; } = [];
    public List<AntivirusProductFact>? AntivirusProducts { get; set; }
    public List<ShareFact>? Shares { get; set; }
    /// <summary>One entry per classified folder of the procedure profile; an empty list = the profile lists no folder; null = not collected.</summary>
    public List<FolderAuditFact>? FolderAudits { get; set; }
    public List<InstalledUpdateFact>? InstalledUpdates { get; set; }
    /// <summary>Volume device / GUID names → drive letter (QueryDosDevice, MountedDevices); null = not read.</summary>
    public Dictionary<string, string>? VolumeMap { get; set; }
    /// <summary>Shortcuts of every profile's Recent folder that point into a classified folder or to a removable drive; null = not read.</summary>
    public List<ShellTraceFact>? ShellTraces { get; set; }
    /// <summary>Files present now in the classified folders (full paths, capped) and the SHA-256 of those small enough to hash; null = not read.</summary>
    public List<string>? ClassifiedFiles { get; set; }
    public Dictionary<string, string>? ClassifiedHashes { get; set; }
    /// <summary>The organisation's transfer register (approved exits); null = not given.</summary>
    public LogAnalyzer.Dfir.Registers.TransferRegister? Transfers { get; set; }
    /// <summary>When this control read the classified files to hash them (the reads appear in the folders' audit at later controls); null = no hashing.</summary>
    public LogAnalyzer.Dfir.Analysis.SelfActivityWindow? SelfWindow { get; set; }
    /// <summary>The hashing windows of this and earlier controls (from the sealed audit): their records are the application's own, not someone's access.</summary>
    public List<LogAnalyzer.Dfir.Analysis.SelfActivityWindow> SelfWindows { get; init; } = [];
    /// <summary>
    /// Check A17: the programs the application started ("collector.exec" records of the sealed audit, validated against their control run); null = the audit
    /// was not read (nothing is recognised, every event stays with the other checks).
    /// </summary>
    public LogAnalyzer.Dfir.Auth.OperationAudit.CollectorExecs? CollectorExecs { get; set; }
    /// <summary>Events that match a valid "collector.exec" record exactly, moved out of <see cref="Logs"/> by the evaluator (never a finding).</summary>
    public List<LogFact> OwnActivity { get; } = [];
    /// <summary>Events that match only a refused "collector.exec" record (with the reason): they stay in <see cref="Logs"/>; A17 reports them DE VERIFICAT.</summary>
    public List<(LogFact Log, string Why)> ClaimedActivity { get; } = [];
    /// <summary>Hashing windows of the sealed audit that failed validation (reported by A15, never used to hide records).</summary>
    public List<string> InvalidSelfWindows { get; init; } = [];
    /// <summary>The running application's executable and its SHA-256: a hashing window is accepted only when it names this file with this fingerprint.</summary>
    public string AppImagePath { get; set; } = "";
    public string AppImageSha256 { get; set; } = "";
    /// <summary>SHA-256 of the file now at each image path named by a hashing window.</summary>
    public Dictionary<string, string> ImageSha256 { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The register of offline updates kept by the organisation; an empty list = the register is not filled in; null = not given.</summary>
    public List<LogAnalyzer.Dfir.Registers.UpdateRow>? OfflineUpdateRegister { get; set; }
    /// <summary>The register of hardware / software interventions (check S08); null = not given or unreadable (see <see cref="InterventionRegisterProblem"/>), an empty list = not filled in.</summary>
    public List<LogAnalyzer.Dfir.Registers.InterventionRow>? InterventionRegister { get; set; }
    /// <summary>Why the interventions register could not be read ("" = no problem); S08 then says so.</summary>
    public string InterventionRegisterProblem { get; set; } = "";
    /// <summary>The register of backup copies (check S09); null = not given or unreadable (see <see cref="BackupRegisterProblem"/>), an empty list = not filled in.</summary>
    public List<LogAnalyzer.Dfir.Registers.BackupRow>? BackupRegister { get; set; }
    /// <summary>Why the backups register could not be read ("" = no problem); S09 then says so.</summary>
    public string BackupRegisterProblem { get; set; } = "";
    /// <summary>Most days the newest backup may be old (procedure profile; 0 = default 30).</summary>
    public int BackupMaxAgeDays { get; set; }
    /// <summary>Most days the newest restore test may be old (procedure profile; 0 = default 180).</summary>
    public int BackupRestoreTestMaxAgeDays { get; set; }
    /// <summary>The users register (check U07: local accounts, clearance validity, training and pledge); null = not given or unreadable (see <see cref="UsersRegisterProblem"/>), a register without rows is not defined.</summary>
    public LogAnalyzer.Dfir.Registers.UsersRegister? UsersRegister { get; set; }
    /// <summary>Why the users register could not be read ("" = no problem); U07 then says so.</summary>
    public string UsersRegisterProblem { get; set; } = "";
    /// <summary>Most days the last training of a person may be old (procedure profile; 0 = default 365).</summary>
    public int TrainingMaxAgeDays { get; set; }
    /// <summary>The latest time the application itself recorded in its chained audit logs ("time memory", check S05); null = no earlier record.</summary>
    public DateTimeOffset? LatestAppRecordUtc { get; set; }
    /// <summary>Set when a recorded time was made under a wrong clock and the correction is not yet confirmed (check S05).</summary>
    public string ClockSuspectNote { get; set; } = "";
    /// <summary>"corectat de ... la ..., motiv: ..." when the operator confirmed a clock correction (check S05); empty otherwise.</summary>
    public string ClockAckText { get; set; } = "";
    /// <summary>
    /// Installation date of the application on this station: the time of the first chained record of its audit chain (owner directive 2026-10-16).
    /// On a Standalone station every network connection after it is NECONFORM; earlier ones are history (DE VERIFICAT). Null = unknown, see <see cref="AppInstallBasis"/>.
    /// </summary>
    public DateTimeOffset? AppInstalledUtc { get; set; }
    public string AppInstallBasis { get; set; } = "";
    /// <summary>What contradicts the installation date (see <see cref="LogAnalyzer.Dfir.Case.AppInstall.Violations"/>); NECONFORM on Standalone.</summary>
    public List<string> AppInstallViolations { get; set; } = [];
    /// <summary>DE VERIFICAT notes about the installation date (see <see cref="LogAnalyzer.Dfir.Case.AppInstall.ToVerify"/>).</summary>
    public List<string> AppInstallToVerify { get; set; } = [];
    /// <summary>What the application's audit says about earlier audits of this station that are gone (<see cref="LogAnalyzer.Dfir.Auth.EarlierAudit.WrittenIn"/>); check A16.</summary>
    public List<string> EarlierAudits { get; } = [];
    /// <summary>Time of the first chained record of the application's audit chain; printed in the report next to the computed date.</summary>
    public DateTimeOffset? AppInstallChainFirstUtc { get; set; }
    /// <summary>Check A11: the previous anchor code checked against the application's audit log; null = not checked (the check is NEDETERMINAT).</summary>
    public LogAnalyzer.Dfir.Case.AnchorContinuity? PreviousAnchor { get; set; }
    /// <summary>True when the previous code checked in A11 is the one the station proposed (unsafe), false when it was typed from the paper.</summary>
    public bool PreviousAnchorFromStation { get; set; }
    /// <summary>Check A13: the officer list and trust folder against the state at the paper anchor; null = the audit log was not available.</summary>
    public LogAnalyzer.Dfir.Reporting.OfficerStateAssessment? OfficerAssessment { get; set; }
    /// <summary>Check A16: the install date recorded with the anchor typed from the paper; null = the audit log was not available.</summary>
    public LogAnalyzer.Dfir.Case.AnchoredInstall? InstallAtPaperAnchor { get; set; }
    /// <summary>Check A16: the identity of the application audit chain now (its first record); null = not readable.</summary>
    public LogAnalyzer.Dfir.Case.ChainIdentity? CurrentChain { get; set; }
    /// <summary>Check D04: the removable media the station has seen (connected now and history) with their identifying attributes; null = not read.</summary>
    public List<LogAnalyzer.Dfir.Registers.SeenMedium>? ObservedMedia { get; set; }
    /// <summary>Check D04 and the transfer register: the signed media register in force on the station (or why there is none); null = not checked.</summary>
    public LogAnalyzer.Dfir.Registers.ActiveMediaRegister? SignedMedia { get; set; }
    /// <summary>Check D04: the relative capacity tolerance of the media recognition (setting of the station, default 0.02; out of range = default).</summary>
    public double MediaCapacityTolerance { get; set; } = LogAnalyzer.Dfir.Registers.SignedMediaMatcher.DefaultCapacityTolerance;
    /// <summary>Check D04: why the configured tolerance was not used (out of range or unreadable); empty = none.</summary>
    public string MediaCapacityToleranceWarning { get; set; } = "";
    /// <summary>
    /// Check D04: whether the officer-signed media register is used on this station. The collector sets it from <see cref="LogAnalyzer.Dfir.Registers.MediaRegisterFeature"/>
    /// (switched off by the owner decision of 2026-10-16); false makes D04 "Nu se aplică". True by default so facts built elsewhere keep evaluating D04.
    /// </summary>
    public bool SignedMediaRegisterInUse { get; set; } = true;
    /// <summary>Check D05: the journal of the real-time device monitor (every device seen, its driver, connections, registration number, alerts); null = not available.</summary>
    public LogAnalyzer.Dfir.Devices.DeviceJournal? DeviceMonitor { get; set; }
    /// <summary>Check D05: why the journal could not be used as it was (damaged, unreadable); empty = none.</summary>
    public string DeviceMonitorProblem { get; set; } = "";
    /// <summary>
    /// Check D05: what the sealed audit says about the device monitor (last registration number per device, critical alerts); the application fills it from the
    /// audit it keeps. Null = the sealed audit could not be read, so the journal cannot be checked against it.
    /// </summary>
    public LogAnalyzer.Dfir.Devices.DeviceAuditReading? DeviceAudit { get; set; }
    /// <summary>Check D05: the journal folder or file belongs to an account other than SYSTEM or Administrators (the journal is then not trusted); empty = trusted.</summary>
    public string DeviceJournalUntrusted { get; set; } = "";
}

public static class StationFactCollector
{
    /// <summary>The audit policy could not be read: the reason follows the rights the application really has (T13-6).</summary>
    public static EvidenceGap AuditPolicyGap(bool isAdministrator) => new("Politica de audit", EvidenceStatus.NotAvailable,
        isAdministrator ? "nu a putut fi citită, deși aplicația rulează cu drepturi de administrator" : "nu poate fi citită fără drepturi de administrator",
        "Nu se poate spune ce activitate înregistrează stația", "auditpol /get /category:* (administrator)",
        isAdministrator ? "Citirea politicii de audit cu auditpol, pe stație" : "Cu drepturi de administrator");

    // Channel → event IDs read for the control audit.
    public static readonly IReadOnlyDictionary<string, int[]> Queries = new Dictionary<string, int[]>
    {
        ["Security"] = [4624, 4625, 4648, 4672, 4720, 4722, 4723, 4724, 4725, 4726, 4738, 4740, 4732, 4733, 4728, 4729, 4756, 4757,
                        4719, 1102, 1100, 4616, 4697, 4698, 4702, 6416,
                        // classified folders: handle requested, access, object deleted, permissions / audit rules changed, process creation, share access.
                        // 4658 (handle closed) is not read live: on a station with handle auditing it floods the log and adds only the closing time.
                        4656, 4660, 4663, 4670, 4907, 4688, 5145],
        ["System"] = [104, 7045, 6005, 6006, 6008, 1074],
        ["Application"] = [11707, 11724, 1033, 1034],
        ["Microsoft-Windows-Partition/Diagnostic"] = [1006],
        ["Microsoft-Windows-PowerShell/Operational"] = [4104],
        ["Microsoft-Windows-TerminalServices-LocalSessionManager/Operational"] = [21, 24, 25],
        ["Microsoft-Windows-WLAN-AutoConfig/Operational"] = [8001, 8003],
        ["Microsoft-Windows-NetworkProfile/Operational"] = [10000, 10001],
        // Application allow-listing: AppLocker would-block (8003, 8006) / blocked (8004, 8007); App Control (WDAC) audit (3076) / blocked (3077).
        [AppLockerExeChannel] = [8003, 8004],
        [AppLockerMsiChannel] = [8006, 8007],
        [CodeIntegrityChannel] = [3076, 3077],
        // Defender scans (1000 started, 1001 finished) and detections (1116, 1117): was a medium scanned right after it was connected?
        // Signature updates (2000): compared with the offline update register (S06).
        [DefenderChannel] = [1000, 1001, 1116, 1117, 2000],
        // Printed documents (307: document name, user, printer); the log is off by default.
        [PrintServiceChannel] = [307],
    };

    public const string AppLockerExeChannel = "Microsoft-Windows-AppLocker/EXE and DLL";
    public const string AppLockerMsiChannel = "Microsoft-Windows-AppLocker/MSI and Script";
    public const string CodeIntegrityChannel = "Microsoft-Windows-CodeIntegrity/Operational";
    public const string DefenderChannel = "Microsoft-Windows-Windows Defender/Operational";
    public const string PrintServiceChannel = "Microsoft-Windows-PrintService/Operational";

    /// <param name="transfers">The organisation's transfer register (classified exits are compared with it); null = not given.</param>
    /// <param name="classifiedFolders">The classified folders of the procedure profile (their audit rules are read); null = not collected.</param>
    /// <param name="offlineUpdates">The organisation's register of offline updates (compared with the installed updates); null = not given.</param>
    /// <param name="interventions">The organisation's register of hardware / software interventions (check S08); null = not given or unreadable, so S08 is NEDETERMINAT.</param>
    /// <param name="backups">The organisation's register of backup copies (check S09); null = not given or unreadable, so S09 is NEDETERMINAT.</param>
    /// <param name="approvedSoftware">The approved-software rows of the procedure profile (their files are hashed, check S07); null = not given, so S07 is NEDETERMINAT.</param>
    /// <param name="dcProbe">The ACTIVE domain-controller probe (check N13); only the Network edition has one. Used only on the IsolatedNetwork posture and
    /// only on a domain-joined station; null = not probed.</param>
    public static StationFacts Collect(DateTimeOffset periodStartUtc, LogAnalyzer.Core.Services.Edition.StationPosture posture, int maxPerId = 5000, CancellationToken ct = default,
                                       IReadOnlyList<string>? classifiedFolders = null, IReadOnlyList<LogAnalyzer.Dfir.Registers.UpdateRow>? offlineUpdates = null,
                                       IDomainControllerProbe? dcProbe = null, LogAnalyzer.Dfir.Registers.TransferRegister? transfers = null,
                                       string? auditPath = null, bool auditChainValid = false, byte[]? auditBytes = null,
                                       IReadOnlyList<LogAnalyzer.Dfir.Profile.ApprovedSoftwareRow>? approvedSoftware = null,
                                       IReadOnlyList<LogAnalyzer.Dfir.Registers.InterventionRow>? interventions = null, string interventionsProblem = "",
                                       IReadOnlyList<LogAnalyzer.Dfir.Registers.BackupRow>? backups = null, string backupsProblem = "")
    {
        using var id = WindowsIdentity.GetCurrent();
        var facts = new StationFacts
        {
            PeriodStartUtc = periodStartUtc,
            PeriodEndUtc = DateTimeOffset.UtcNow,
            IsAdministrator = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator),
            Posture = posture,
        };
        Try(facts, "Data instalării aplicației", () =>
        {
            var install = LogAnalyzer.Dfir.Windows.Acquisition.AppInstallTraces.ReadInstall();
            facts.AppInstalledUtc = install.Utc; facts.AppInstallBasis = install.Basis; facts.AppInstallViolations.AddRange(install.Violations);
            facts.AppInstallToVerify.AddRange(install.ToVerify); facts.AppInstallChainFirstUtc = install.ChainFirstUtc;
        });
        Try(facts, "Jurnalele de audit anterioare", () =>
            facts.EarlierAudits.AddRange(LogAnalyzer.Dfir.Auth.EarlierAudit.WrittenIn(LogAnalyzer.Dfir.Case.AppInstallDate.DefaultAuditPath)));
        if (approvedSoftware is not null)
            Try(facts, "Programe aprobate (amprente SHA-256)", () => facts.SoftwareIntegrity = ApprovedSoftwareHasher.Collect(approvedSoftware, ct));
        Try(facts, "Conturi locale", () => facts.Accounts.AddRange(ReadAccounts()));
        Try(facts, "Politica de parole", () => facts.PasswordPolicy = LocalPasswordPolicy.Query());
        Try(facts, "Politica de audit", () => facts.AuditPolicy = AuditPolicy.Query() is { } ap ? new Dictionary<string, AuditSetting>(ap) : null);
        if (facts.AuditPolicy is null && !facts.Gaps.Any(g => g.Artifact == "Politica de audit"))
            facts.Gaps.Add(AuditPolicyGap(facts.IsAdministrator));
        Try(facts, "Setări de securitate", () => ReadSettings(facts));
        Try(facts, "Setări de securitate (extinse)", () => ReadSettingsWave2(facts));
        Try(facts, "Folderul Windows Recall din profiluri", () => facts.Recall = RecallSnapshots.Collect(ct));
        Try(facts, "Setări de securitate (stație izolată)", () => ReadSettingsWave3(facts));
        Try(facts, "Setări de securitate (reguli STIG)", () => ReadStigSettings(facts));
        Try(facts, "Drepturi de utilizator (LSA)", () => ReadUserRights(facts));
        Try(facts, "Volume și BitLocker", () => ReadVolumes(facts));
        Try(facts, "Arhivele jurnalului Security", () => ReadSecurityArchives(facts));
        Try(facts, "Căi spre internet (configurație locală)", () => facts.EgressPaths = EgressPathCollector.Collect(facts.EgressUnread));
        Try(facts, "Apartenența la domeniu", () => ReadDomainMembership(facts));
        if (dcProbe is not null && posture == LogAnalyzer.Core.Services.Edition.StationPosture.IsolatedNetwork
            && facts.Settings.TryGetValue("Domain.PartOfDomain", out var joined) && joined == "da" && facts.Settings.TryGetValue("Domain.Name", out var domain))
            Try(facts, "Controlerul de domeniu (verificare activă)", () => facts.DomainController = dcProbe.Probe(domain, ct));
        if (classifiedFolders is not null)
        {
            Try(facts, "Regulile de audit ale folderelor clasificate", () => facts.FolderAudits = ReadFolderAudits(classifiedFolders));
            facts.Transfers = transfers;
            Try(facts, "Volume (nume de dispozitiv și litere)", () => facts.VolumeMap = ClassifiedFactCollector.VolumeMap());
        }
        // A14: the sources that let classified exits be seen (read always; the check names what is missing)
        Try(facts, "Linia de comandă în 4688 și jurnalul de tipărire", () =>
        {
            facts.Settings["Audit.ProcessCreationIncludeCmdLine"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit", "ProcessCreationIncludeCmdLine_Enabled");
            facts.Settings["PrintService.OperationalEnabled"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WINEVT\Channels\" + PrintServiceChannel, "Enabled");
        });
        if (offlineUpdates is not null) facts.OfflineUpdateRegister = [.. offlineUpdates];
        if (interventions is not null) facts.InterventionRegister = [.. interventions];
        facts.InterventionRegisterProblem = interventionsProblem;
        if (backups is not null) facts.BackupRegister = [.. backups];
        facts.BackupRegisterProblem = backupsProblem;
        Try(facts, "Profiluri de rețea", () => facts.NetworkProfiles.AddRange(ReadNetworkProfiles()));
        Try(facts, "Interfețe de rețea", () => facts.ConnectedInterfacesNow.AddRange(ReadConnectedInterfaces()));
        Try(facts, "Dispozitive USB (USBSTOR)", () => facts.UsbDevices.AddRange(ReadUsbStor()));
        Try(facts, "Medii amovibile (registrul semnat)", () => facts.ObservedMedia = LogAnalyzer.Dfir.Registers.SignedMediaEnrollment.Observed(LogAnalyzer.Dfir.Windows.Devices.DeviceInventory.Collect().Devices));
        facts.SignedMediaRegisterInUse = LogAnalyzer.Dfir.Registers.MediaRegisterFeature.Enabled;
        // D05: the device monitor's machine-wide journal (written by the application while it runs); no file = the monitor never ran on this station.
        // Read-only: the collector never renames, moves or writes the journal (a damaged file is only reported; the running monitor sets it aside and seals it)
        var journalPath = LogAnalyzer.Dfir.Devices.DeviceJournalStore.DefaultPath;
        // review finding 3 (2026-10-22): through Try, so a journal the reader cannot handle is a gap of this source, never the end of the whole control run
        if (File.Exists(journalPath))
            Try(facts, "Jurnalul monitorului de dispozitive", () =>
            {
                // until the reading succeeds the journal is an empty one with a problem (D05 says the journal could not be read, not „the monitor never ran”)
                facts.DeviceMonitor = new LogAnalyzer.Dfir.Devices.DeviceJournal();
                facts.DeviceMonitorProblem = "Jurnalul monitorului de dispozitive nu a putut fi citit.";
                facts.DeviceMonitor = LogAnalyzer.Dfir.Devices.DeviceJournalStore.Load(journalPath, out var journalProblem);
                facts.DeviceMonitorProblem = journalProblem;
                // a folder or file owned by another account than SYSTEM / Administrators: the journal is shown but not trusted (the sealed audit wins)
                facts.DeviceJournalUntrusted = LogAnalyzer.Dfir.Devices.DeviceJournalStore.EnsureSecure(journalPath, create: false).Warning;
            });
        // D05: what the sealed audit says (registration numbers, critical alerts, the monitor's running windows); without it the journal cannot be checked
        // the records come from the same bytes the chain was verified on when the caller passes them (m5)
        if (auditBytes is not null)
            Try(facts, "Jurnalul sigilat (monitorul de dispozitive)", () => facts.DeviceAudit = LogAnalyzer.Dfir.Auth.OperationAudit.ReadDeviceMonitor(auditBytes, auditChainValid));
        else if (auditPath is not null)
            Try(facts, "Jurnalul sigilat (monitorul de dispozitive)", () => facts.DeviceAudit = LogAnalyzer.Dfir.Auth.OperationAudit.ReadDeviceMonitor(auditPath, auditChainValid));
        // classified folders: their access records have their own budget, so the general cap of 4663 cannot push them out
        Func<int, IReadOnlyDictionary<string, string>, bool>? classified = null;
        if (classifiedFolders is not null)
        {
            Try(facts, "Filtrul evenimentelor din folderele clasificate", () =>
            {
                var removable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var v in facts.Volumes ?? []) if (v.Kind == VolumeKind.Amovibil && v.Drive.Length >= 2) removable.Add(v.Drive[..2].ToUpperInvariant());
                classified = ClassifiedFactCollector.ClassifiedEventFilter(classifiedFolders,
                    (facts.FolderAudits ?? []).SelectMany(x => new[] { x.LinkTarget, x.ShortPath }).Where(x => x.Length > 0), removable, facts.VolumeMap);
            });
        }
        foreach (var (channel, ids) in Queries)
        {
            ct.ThrowIfCancellationRequested();
            ReadChannel(facts, channel, ids, periodStartUtc, maxPerId, channel == "Security" ? classified : null);
        }
        // AFTER the logs: hashing reads the classified files, and with their audit rules every read is recorded by Windows; read now, those records are not in
        // this control's evidence (the window goes to the sealed audit and later controls list them apart)
        if (classifiedFolders is not null)
        {
            Try(facts, "Fișierele din folderele clasificate", () => ClassifiedFactCollector.ReadFiles(facts, classifiedFolders));
            Try(facts, "Scurtături recente (LNK) ale profilurilor", () => facts.ShellTraces = ClassifiedFactCollector.ShellTraces(classifiedFolders));
        }
        return facts;
    }

    /// <summary>
    /// Runs one source. A source that cannot be read, or whose content cannot be parsed (a malformed registry value, a truncated blob), becomes a
    /// gap and the checks that depend on it NEDETERMINATE; it never aborts the whole control run.
    /// </summary>
    public static void Try(StationFacts f, string what, Action a)
    {
        try { a(); }
        catch (Exception ex) when (IsSourceFailure(ex)) { Failed(f, what, ex); }
    }

    /// <summary>Whatever a source throws stays with that source (a stopped WMI service, a refused registry branch, a missing component): only a
    /// cancellation and an exhausted memory end the control.</summary>
    internal static bool IsSourceFailure(Exception ex) => ex is not (OperationCanceledException or OutOfMemoryException);

    private static void Failed(StationFacts f, string what, Exception ex) =>
        f.Gaps.Add(new EvidenceGap(what, EvidenceStatus.Failed, LogAnalyzer.Dfir.Language.ErrorText.Of(ex), "Verificările care depind de această sursă sunt NEDETERMINATE", "Rulare ca administrator", "Posibil"));

    /// <summary>One registry value of the security settings. A refused branch leaves only its own setting unread (no key: the check is NEDETERMINAT),
    /// never the settings read after it.</summary>
    internal static void Setting(StationFacts f, string setting, string what, Func<string?> read, Func<string?, string>? map = null)
    {
        try { var v = read(); f.Settings[setting] = map is null ? v ?? "" : map(v); }
        catch (Exception ex) when (IsSourceFailure(ex)) { Failed(f, "Registru: " + what, ex); }
    }

    // ---- accounts ---------------------------------------------------------------------------------------------

    internal static IEnumerable<LocalAccount> ReadAccounts()
    {
        var admins = GroupMembers("S-1-5-32-544");
        var rdp = GroupMembers("S-1-5-32-555");
        var lastLogon = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        using (var s = new ManagementObjectSearcher("SELECT Name, LastLogon FROM Win32_NetworkLoginProfile"))
            foreach (ManagementObject mo in s.Get())
                if (mo["Name"] is string n && mo["LastLogon"] is string ll && ll.Length >= 14)
                    try { lastLogon[n.Split('\\').Last()] = ManagementDateTimeConverter.ToDateTime(ll).ToUniversalTime(); } catch (ArgumentOutOfRangeException) { }

        using var searcher = new ManagementObjectSearcher($"SELECT Name, SID, Disabled, PasswordRequired, PasswordExpires, PasswordChangeable, Lockout, Description FROM Win32_UserAccount WHERE LocalAccount = TRUE");
        foreach (ManagementObject mo in searcher.Get())
        {
            var name = mo["Name"] as string ?? "";
            yield return new LocalAccount(name, mo["SID"] as string ?? "", mo["Disabled"] is true, mo["PasswordRequired"] is true,
                mo["PasswordExpires"] is true, mo["Lockout"] is true, lastLogon.TryGetValue(name, out var l) ? l : null,
                admins.Contains(name), rdp.Contains(name), mo["Description"] as string ?? "", mo["PasswordChangeable"] as bool?);
        }
    }

    /// <summary>
    /// The WQL query for the members of a local group (security audit #16). The domain and name come from WMI but a group can be renamed to
    /// contain a quote or a backslash, so both are escaped twice: as key values of the object path (single quotes: \ and ') and then as the
    /// WQL string that holds the path (double quotes: \ and "). Without it a renamed group breaks the query and its members come back empty.
    /// </summary>
    public static string GroupUserQuery(string domain, string name)
    {
        static string Key(string v) => v.Replace("\\", "\\\\").Replace("'", "\\'");
        var path = $"Win32_Group.Domain='{Key(domain)}',Name='{Key(name)}'";
        return $"SELECT PartComponent FROM Win32_GroupUser WHERE GroupComponent = \"{path.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
    }

    /// <summary>Members (user and group names) of the local group with the given well-known SID; the group name is localized.</summary>
    private static HashSet<string> GroupMembers(string groupSid)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var g = new ManagementObjectSearcher($"SELECT Name, Domain FROM Win32_Group WHERE LocalAccount = TRUE AND SID = '{groupSid}'");
        foreach (ManagementObject grp in g.Get())
        {
            using var m = new ManagementObjectSearcher(GroupUserQuery(grp["Domain"]?.ToString() ?? "", grp["Name"]?.ToString() ?? ""));
            foreach (ManagementObject gu in m.Get())
            {
                var part = gu["PartComponent"] as string ?? "";
                var idx = part.LastIndexOf("Name=\"", StringComparison.Ordinal);
                if (idx >= 0) set.Add(part[(idx + 6)..].TrimEnd('"'));
            }
        }
        return set;
    }

    // ---- settings ---------------------------------------------------------------------------------------------

    private static void ReadSettings(StationFacts f)
    {
        var s = f.Settings;
        void Value(string setting, string key, string name, Func<string?, string>? map = null) =>
            Setting(f, setting, key + "\\" + name, () => Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + key, name, null)?.ToString(), map);
        Value("UAC.EnableLUA", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA");
        Value("UAC.ConsentPromptBehaviorAdmin", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin");
        Value("UAC.PromptOnSecureDesktop", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "PromptOnSecureDesktop");
        Value("Winlogon.AutoAdminLogon", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "AutoAdminLogon");
        // Only the presence of a stored autologon password is recorded, never its value.
        Value("Winlogon.DefaultPasswordPresent", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "DefaultPassword", v => v is { Length: > 0 } ? "da" : "nu");
        Value("Winlogon.DefaultUserName", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "DefaultUserName");
        Value("RDP.fDenyTSConnections", @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections");
        ReadPolicyOverrides(s, Hklm);
        Value("SMB1.Server", @"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1");
        Value("SMB1.ClientDriverStart", @"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start");
        Value("USBSTOR.Start", @"SYSTEM\CurrentControlSet\Services\USBSTOR", "Start");
        Value("RemovableStorage.DenyAll", @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices", "Deny_All");
        Value("WDigest.UseLogonCredential", @"SYSTEM\CurrentControlSet\Control\SecurityProviders\WDigest", "UseLogonCredential");
        Value("LSA.RunAsPPL", @"SYSTEM\CurrentControlSet\Control\Lsa", "RunAsPPL");

        try
        {
            using var cfg = new EventLogConfiguration("Security");
            s["SecurityLog.MaxSizeMB"] = (cfg.MaximumSizeInBytes / 1024 / 1024).ToString();
            s["SecurityLog.Mode"] = cfg.LogMode.ToString();
        }
        catch (Exception ex) when (IsSourceFailure(ex)) { s["SecurityLog.MaxSizeMB"] = ""; }

        try
        {
            dynamic fw = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
            s["Firewall.Domain"] = ((bool)fw.FirewallEnabled[1]) ? "activ" : "inactiv";
            s["Firewall.Private"] = ((bool)fw.FirewallEnabled[2]) ? "activ" : "inactiv";
            s["Firewall.Public"] = ((bool)fw.FirewallEnabled[4]) ? "activ" : "inactiv";
        }
        catch (Exception ex) when (IsSourceFailure(ex)) { Failed(f, "Starea paravanului de protecție", ex); }   // a COM call that the published app cannot bind (lab VM 2026-11-07, AD) must not stop the collection

        try
        {
            using var mp = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureLastUpdated, AntivirusSignatureVersion, IsTamperProtected FROM MSFT_MpComputerStatus");
            foreach (ManagementObject o in mp.Get())
            {
                s["Defender.AntivirusEnabled"] = o["AntivirusEnabled"]?.ToString() ?? "";
                s["Defender.RealTime"] = o["RealTimeProtectionEnabled"]?.ToString() ?? "";
                s["Defender.TamperProtected"] = o["IsTamperProtected"]?.ToString() ?? "";
                s["Defender.SignatureVersion"] = o["AntivirusSignatureVersion"]?.ToString() ?? "";
                if (o["AntivirusSignatureLastUpdated"] is string d)
                    s["Defender.SignaturesUtc"] = ManagementDateTimeConverter.ToDateTime(d).ToUniversalTime().ToString("o");
            }
            using var pref = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT ExclusionPath, ExclusionProcess, ExclusionExtension FROM MSFT_MpPreference");
            foreach (ManagementObject o in pref.Get())
                foreach (var prop in new[] { "ExclusionPath", "ExclusionProcess", "ExclusionExtension" })
                    if (o[prop] is string[] arr)
                        foreach (var v in arr.Where(v => !v.StartsWith("N/A", StringComparison.OrdinalIgnoreCase)))
                            f.DefenderExclusions.Add($"{prop}: {v}");
        }
        catch (Exception ex) when (IsSourceFailure(ex))
        {
            // the status may have been read before the exclusions failed: what was read stays
            if (!s.ContainsKey("Defender.AntivirusEnabled")) s["Defender.AntivirusEnabled"] = "";
            Failed(f, "Microsoft Defender (stare și excluderi)", ex);
        }

        try
        {
            var sysDrive = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
            using var bl = new ManagementObjectSearcher(@"root\cimv2\Security\MicrosoftVolumeEncryption", $"SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = '{sysDrive}'");
            foreach (ManagementObject o in bl.Get()) s["BitLocker.SystemDrive"] = o["ProtectionStatus"]?.ToString() ?? "";
        }
        // "Invalid namespace": the BitLocker feature is not installed (optional on Windows Server), so no volume can be encrypted: a fact, not a failed read
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace) { s[BitLockerNotInstalledKey] = "1"; }
        catch (Exception ex) when (IsSourceFailure(ex)) { s["BitLocker.SystemDrive.Error"] = LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
    }

    /// <summary>
    /// The keys under SOFTWARE\Policies\Microsoft\WindowsFirewall. The policy of a private network is in PrivateProfile (Windows Defender Firewall); StandardProfile
    /// is the key of the old administrative template („Standard Profile”). Both are read: a firewall switched off in either must be seen.
    /// </summary>
    internal static readonly (string Profile, string Key)[] FirewallPolicyKeys =
        [("Domain", "DomainProfile"), ("Private", "PrivateProfile"), ("Standard", "StandardProfile"), ("Public", "PublicProfile")];

    /// <summary>
    /// The policy values that win over a local setting read elsewhere, kept raw (<see cref="Absent"/> = no policy, "" = not readable); the evaluator chooses
    /// (ControlEvaluator.Effective). The reader is a parameter so the exact keys can be tested.
    /// </summary>
    internal static void ReadPolicyOverrides(Dictionary<string, string> s, Func<string, string, string> hklm)
    {
        s["RDP.PolicyDenyTSConnections"] = hklm(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "fDenyTSConnections");
        foreach (var (profile, key) in FirewallPolicyKeys)
            s["Firewall.Policy." + profile] = hklm(@"SOFTWARE\Policies\Microsoft\WindowsFirewall\" + key, "EnableFirewall");
        const string log = @"SOFTWARE\Policies\Microsoft\Windows\EventLog\Security";
        s["SecurityLog.PolicyMaxSizeKB"] = hklm(log, "MaxSize");
        s["SecurityLog.PolicyRetention"] = hklm(log, "Retention");
        s["SecurityLog.PolicyAutoBackup"] = hklm(log, "AutoBackupLogFiles");
        s["Time.PolicyType"] = hklm(@"SOFTWARE\Policies\Microsoft\W32Time\Parameters", "Type");
        s["Time.PolicyNtpServer"] = hklm(@"SOFTWARE\Policies\Microsoft\W32Time\Parameters", "NtpServer");
        const string privacy = @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy";
        s["Privacy.PolicyCamera"] = hklm(privacy, "LetAppsAccessCamera");
        s["Privacy.PolicyMicrophone"] = hklm(privacy, "LetAppsAccessMicrophone");
    }

    // ---- settings, second wave (read-only) ---------------------------------------------------------------------

    /// <summary>Set to "1" when the BitLocker WMI namespace does not exist: the feature is not installed (Windows Server without the BitLocker feature).</summary>
    public const string BitLockerNotInstalledKey = "BitLocker.NotInstalled";

    /// <summary>The value is not there (key or value missing). Different from "" (empty string) = the read itself failed, so nothing is known.</summary>
    public const string Absent = "lipsă";
    /// <summary>A value that exists but is an empty string.</summary>
    public const string EmptyValue = "(gol)";

    /// <summary>Reads one registry value: its text, <see cref="Absent"/> when key or value does not exist, "" when access failed.</summary>
    private static string RegRead(RegistryKey hive, string key, string name)
    {
        try
        {
            using var k = hive.OpenSubKey(key);
            if (k is null) return Absent;
            return k.GetValue(name) switch
            {
                null => Absent,
                string { Length: 0 } => EmptyValue,
                string[] sa => string.Join(", ", sa),
                byte[] b => Convert.ToHexString(b),
                var v => v.ToString() ?? "",
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return ""; }
    }

    private static string Hklm(string key, string name) => RegRead(Registry.LocalMachine, key, name);

    /// <summary>„Telefonul lui X (AA:BB:CC:DD:EE:FF)” from a BTHPORT\Parameters\Devices subkey: the name is UTF-8 bytes ended by a zero. Pure.</summary>
    public static string BluetoothPairedText(string macKey, byte[]? name)
    {
        var mac = macKey.Length == 12 && macKey.All(char.IsAsciiHexDigit)
            ? string.Join(":", Enumerable.Range(0, 6).Select(i => macKey.Substring(i * 2, 2).ToUpperInvariant())) : macKey;
        var n = name is null ? "" : System.Text.Encoding.UTF8.GetString(name).Split('\0')[0].Trim();
        n = new string(n.Where(ch => !char.IsControl(ch)).ToArray());
        return n.Length > 0 ? $"{n} ({mac})" : mac;
    }

    /// <summary>Windows install date (HKLM\...\CurrentVersion\InstallDate, Unix seconds); null when it cannot be read.</summary>
    public static DateTimeOffset? ReadInstallDate() =>
        long.TryParse(Hklm(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallDate"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var secs) && secs > 0
            ? DateTimeOffset.FromUnixTimeSeconds(secs) : null;

    private static void Guard(Action a)
    {
        try { a(); }
        catch (Exception ex) when (IsSourceFailure(ex)) { }
    }

    /// <summary>
    /// Configuration facts behind the air-gap channel checks: CD/DVD burning (N-series P28), printing (P29), clipboard and activity history (P30),
    /// camera / microphone / speaker devices (P31) and the kind of every network adapter (N05). A value that cannot be read stays "" (unread), never a default.
    /// </summary>
    private static void ReadAirGapChannelSettings(StationFacts f)
    {
        var s = f.Settings;
        const string Rs = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices";
        s["Optical.NoCDBurningMachine"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoCDBurning");
        s["Optical.NoCDBurningUser"] = RegRead(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoCDBurning");
        s["Optical.DenyWrite"] = Hklm(Rs + @"\{53f56308-b6bf-11d0-94f2-00a0c91efb8b}", "Deny_Write");
        s["Optical.DenyAll"] = Hklm(Rs, "Deny_All");
        Guard(() =>
        {
            using var cd = new ManagementObjectSearcher("SELECT Name, Drive, Capabilities FROM Win32_CDROMDrive");
            var writers = new List<string>();
            var writerDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int drives = 0;
            foreach (ManagementObject mo in cd.Get())
            {
                drives++;
                if (mo["Capabilities"] is ushort[] caps && caps.Contains((ushort)4))
                {
                    writers.Add(mo["Name"] as string ?? "unitate");
                    if (mo["Drive"] is string dl && dl.Length > 0) writerDrives.Add(dl);
                }
            }
            // D7: the drive's own profile list through IMAPI2, for drives whose WMI capabilities do not say "Supports Writing"
            var (imapi, imapiProblem) = LogAnalyzer.Dfir.Windows.Devices.ImapiRecorders.ReadCached(TimeSpan.FromSeconds(15));
            foreach (var rec in imapi ?? [])
                if (rec.CanWrite && !rec.Drives.Any(writerDrives.Contains))
                    writers.Add($"{(rec.Product.Length > 0 ? rec.Product : "unitate")} {string.Join(" ", rec.Drives)} (IMAPI2: {string.Join(", ", rec.WritableProfiles)})".Trim());
            s["Optical.WriterSource"] = imapi is null ? "WMI; " + imapiProblem : "WMI și IMAPI2";
            s["Optical.DriveCount"] = Math.Max(drives, imapi?.Count ?? 0).ToString();
            s["Optical.WriterCount"] = writers.Count.ToString();
            s["Optical.WriterNames"] = string.Join("; ", writers);
        });

        Guard(() =>
        {
            using var cfg = new System.Diagnostics.Eventing.Reader.EventLogConfiguration("Microsoft-Windows-PrintService/Operational");
            s["Print.LogEnabled"] = cfg.IsEnabled ? "1" : "0";
        });
        // A20: the logs that record a device being connected (Partition/Diagnostic is on by default, DriverFrameworks-UserMode off)
        Guard(() =>
        {
            using var cfg = new System.Diagnostics.Eventing.Reader.EventLogConfiguration("Microsoft-Windows-Partition/Diagnostic");
            s["DeviceLog.PartitionEnabled"] = cfg.IsEnabled ? "1" : "0";
        });
        Guard(() =>
        {
            using var cfg = new System.Diagnostics.Eventing.Reader.EventLogConfiguration("Microsoft-Windows-DriverFrameworks-UserMode/Operational");
            s["DeviceLog.DriverFrameworksEnabled"] = cfg.IsEnabled ? "1" : "0";
        });
        Guard(() =>
        {
            using var pr = new ManagementObjectSearcher("SELECT Name, PortName, Network FROM Win32_Printer");
            var all = new List<string>(); var net = new List<string>();
            foreach (ManagementObject mo in pr.Get())
            {
                var name = mo["Name"] as string ?? ""; var port = mo["PortName"] as string ?? "";
                all.Add(name);
                if (mo["Network"] is true || port.StartsWith("\\\\", StringComparison.Ordinal) || port.StartsWith("IP_", StringComparison.OrdinalIgnoreCase) || port.StartsWith("WSD", StringComparison.OrdinalIgnoreCase)) net.Add(name);
            }
            s["Print.PrinterCount"] = all.Count.ToString();
            s["Print.PrinterNames"] = string.Join("; ", all.Take(8));
            s["Print.NetworkPrinters"] = string.Join("; ", net.Take(8));
        });

        s["Clipboard.HistoryUser"] = RegRead(Registry.CurrentUser, @"Software\Microsoft\Clipboard", "EnableClipboardHistory");
        s["Clipboard.HistoryPolicy"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\System", "AllowClipboardHistory");
        s["Activity.FeedPolicy"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed");
        Guard(() =>
        {
            var cdp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ConnectedDevicesPlatform");
            s["Activity.CachePresent"] = Directory.Exists(cdp) && Directory.EnumerateFiles(cdp, "ActivitiesCache.db", StationPath.WithoutLinks).Any() ? "da" : "nu";
        });

        Guard(() =>
        {
            var hw = Acquisition.AirGapFactsCollector.ReadHardware().Where(h => h.Enabled).ToList();
            List<string> Names(LogAnalyzer.Dfir.Analysis.HardwareKind k) => hw.Where(h => LogAnalyzer.Dfir.Analysis.HardwareKinds.Of(h) == k).Select(h => h.Name).Distinct().ToList();
            var cams = Names(LogAnalyzer.Dfir.Analysis.HardwareKind.Camera); var mics = Names(LogAnalyzer.Dfir.Analysis.HardwareKind.Microphone); var spk = Names(LogAnalyzer.Dfir.Analysis.HardwareKind.Speaker);
            s["Hardware.Cameras"] = cams.Count.ToString(); s["Hardware.CameraNames"] = string.Join("; ", cams.Take(5));
            s["Hardware.Microphones"] = mics.Count.ToString(); s["Hardware.MicrophoneNames"] = string.Join("; ", mics.Take(5));
            s["Hardware.Speakers"] = spk.Count.ToString(); s["Hardware.SpeakerNames"] = string.Join("; ", spk.Take(5));
        });

        Guard(() =>
        {
            var virt = LogAnalyzer.Dfir.Analysis.Wp14Data.Default.Network.VirtualAdapterWords;
            var byKind = Acquisition.AirGapFactsCollector.ReadAdapters().Where(a => a.Enabled)
                .Select(a => (A: a, K: LogAnalyzer.Dfir.Analysis.AdapterKinds.Classify(a.Name, a.InstanceId, a.CompatibleIds, a.Service, a.PnpClass, virt).Kind)).ToList();
            string Of(LogAnalyzer.Dfir.Analysis.AdapterKind k) => string.Join("; ", byKind.Where(x => x.K == k).Select(x => x.A.Name).Take(5));
            s["Net.AdapterCount"] = byKind.Count.ToString();
            s["Net.PhoneAdapters"] = Of(LogAnalyzer.Dfir.Analysis.AdapterKind.PhoneTethering);
            s["Net.CellularAdapters"] = Of(LogAnalyzer.Dfir.Analysis.AdapterKind.Cellular);
            s["Net.UsbEthernetAdapters"] = Of(LogAnalyzer.Dfir.Analysis.AdapterKind.UsbEthernet);
        });
        // a phone linked through Windows is not an adapter: N05 tells it beside its result
        Guard(() => s["Phone.Linked"] = Acquisition.PhoneLinkCollector.InWords(Acquisition.PhoneLinkCollector.Read(Acquisition.UserArtifactsCollector.ReadProfileList())));
    }

    private static void ReadSettingsWave2(StationFacts f)
    {
        var s = f.Settings;

        // Wireless radios. Facts only: presence and configuration, never a change.
        Guard(() =>
        {
            var wifi = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211).ToList();
            s["Wifi.AdapterCount"] = wifi.Count.ToString();
            s["Wifi.UpCount"] = wifi.Count(n => n.OperationalStatus == OperationalStatus.Up).ToString();
            s["Wifi.Adapters"] = string.Join("; ", wifi.Select(n => $"{n.Description} ({(n.OperationalStatus == OperationalStatus.Up ? "pornit" : "oprit sau neconectat")})"));
        });
        s["Wlan.ServiceStart"] = Hklm(@"SYSTEM\CurrentControlSet\Services\WlanSvc", "Start");
        Guard(() =>
        {
            // Only the number of saved Wi-Fi profiles (the files are named by GUID); the profile contents are never opened.
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Wlansvc", "Profiles", "Interfaces");
            // Directory.Exists says false on "access denied": a folder is "0 profiles" only when confirmed missing, otherwise the count stays unread.
            if (EgressPathCollector.CountWifiProfiles(dir, out var why) is { } n) s["Wlan.ProfileCount"] = n.ToString();
            else s["Wlan.ProfileUnread"] = why;
        });
        Guard(() =>
        {
            using var bt = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE PNPClass = 'Bluetooth'");
            var names = bt.Get().Cast<ManagementBaseObject>().Select(o => o["Name"]?.ToString() ?? "").Where(n => n.Length > 0).ToList();
            s["Bluetooth.ComponentCount"] = names.Count.ToString();
            s["Bluetooth.Components"] = string.Join("; ", names.Take(5));
        });
        s["Bluetooth.ServiceStart"] = Hklm(@"SYSTEM\CurrentControlSet\Services\bthserv", "Start");
        // research 2026-11-07 plan P2.2: the paired devices Windows remembers (address and name only; the link keys under Parameters\Keys are never read)
        Guard(() =>
        {
            using var devs = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices");
            if (devs is null) { s["Bluetooth.PairedCount"] = "0"; return; }
            var paired = new List<string>();
            foreach (var mac in devs.GetSubKeyNames())
            {
                using var d = devs.OpenSubKey(mac);
                paired.Add(BluetoothPairedText(mac, d?.GetValue("Name") as byte[]));
            }
            s["Bluetooth.PairedCount"] = paired.Count.ToString();
            s["Bluetooth.Paired"] = string.Join("; ", paired.Take(10)) + (paired.Count > 10 ? $"; … încă {paired.Count - 10}" : "");
        });

        // Boot.
        s["SecureBoot.Enabled"] = Hklm(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
        s["Firmware.Type"] = Hklm(@"SYSTEM\CurrentControlSet\Control", "PEFirmwareType");   // [NESIGUR] 1 = BIOS vechi, 2 = UEFI (known from Windows setup, no source cited in the research)

        // Session.
        s["ScreenLock.InactivityTimeoutSecs"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "InactivityTimeoutSecs");
        s["LegalNotice.Caption"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "LegalNoticeCaption");
        var legalText = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "LegalNoticeText");
        s["LegalNotice.Text"] = legalText.Length > 300 ? legalText[..300] + "…" : legalText;

        // Application control: presence and mode only (AppLocker rule collections; App Control / WDAC policies are not read).
        Guard(() =>
        {
            using var srp = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\SrpV2");
            if (srp is null) { s["AppLocker.Collections"] = Absent; return; }
            var parts = new List<string>();
            foreach (var col in srp.GetSubKeyNames().Order(StringComparer.OrdinalIgnoreCase))
            {
                using var c = srp.OpenSubKey(col);
                var mode = c?.GetValue("EnforcementMode")?.ToString() ?? "nesetat";
                var rules = c?.GetSubKeyNames().Length ?? 0;
                parts.Add($"{col}: mod {mode}, {LogAnalyzer.Dfir.Language.RoText.CountFem(rules, "regulă", "reguli")}");
            }
            s["AppLocker.Collections"] = parts.Count == 0 ? "(fără colecții)" : string.Join("; ", parts);
        });
        s["AppLocker.AppIDSvcStart"] = Hklm(@"SYSTEM\CurrentControlSet\Services\AppIDSvc", "Start");

        // AutoPlay / AutoRun (same keys as DevicePolicyCheck).
        s["AutoRun.NoDriveTypeAutoRun"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun");
        s["AutoRun.NoAutorun"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoAutorun");

        ReadAirGapChannelSettings(f);

        // Windows version and last installed update.
        const string cv = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        s["OS.ProductName"] = Hklm(cv, "ProductName");
        s["OS.EditionID"] = Hklm(cv, "EditionID");
        s["OS.InstallationType"] = Hklm(cv, "InstallationType");
        s["OS.DisplayVersion"] = Hklm(cv, "DisplayVersion");
        s["OS.Build"] = Hklm(cv, "CurrentBuild");
        s["OS.UBR"] = Hklm(cv, "UBR");
        // WinNT = workstation, ServerNT = member server, LanmanNT = domain controller (check A19)
        s["OS.ProductType"] = Hklm(@"SYSTEM\CurrentControlSet\Control\ProductOptions", "ProductType");
        s["OS.InstallDate"] = ReadInstallDate() is { } inst ? inst.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) : Absent;
        Guard(() =>
        {
            using var qfe = new ManagementObjectSearcher("SELECT InstalledOn FROM Win32_QuickFixEngineering");
            DateTime? max = null;
            foreach (ManagementBaseObject o in qfe.Get())
                if (ParseInstalledOn(o["InstalledOn"]?.ToString()) is { } d && (max is null || d > max)) max = d;
            s["OS.LastUpdateDate"] = max?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? Absent;
        });

        // Camera and microphone consent (machine level).
        s["Privacy.Webcam"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam", "Value");
        s["Privacy.Microphone"] = Hklm(@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone", "Value");   // [NESIGUR] by analogy with webcam

        // Recall / Copilot policies. [NESIGUR] The Copilot policy path comes from the control-station research without a cited source.
        s["AI.DisableAIDataAnalysis"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis");
        s["AI.AllowRecallEnablement"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "AllowRecallEnablement");
        s["AI.CopilotTurnOffHklm"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot");
        s["AI.CopilotTurnOffHkcu"] = RegRead(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot");   // current user only

        // Credential protection.
        s["LSA.KeyReadable"] = Hklm(@"SYSTEM\CurrentControlSet\Control\Lsa", "RunAsPPL") == "" ? "nu" : "da";
        Guard(() =>
        {
            using var dg = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard");
            foreach (ManagementBaseObject o in dg.Get())
                if (o["SecurityServicesRunning"] is Array arr)
                    s["DeviceGuard.ServicesRunning"] = arr.Length == 0 ? "niciunul" : string.Join(",", arr.Cast<object>().Select(x => x.ToString()));
        });

        // PowerShell.
        s["PS.ScriptBlockLogging"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\PowerShell\ScriptBlockLogging", "EnableScriptBlockLogging");
        s["PS.Transcription"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\PowerShell\Transcription", "EnableTranscripting");
        s["PS.V2Engine"] = Hklm(@"SOFTWARE\Microsoft\PowerShell\1\PowerShellEngine", "PowerShellVersion");   // [NESIGUR] detection by this value; confirm in the lab

        // Data left on disk.
        s["Disk.ClearPageFile"] = Hklm(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "ClearPageFileAtShutdown");
        s["Disk.HibernateEnabled"] = Hklm(@"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
        s["Disk.CrashDumpEnabled"] = Hklm(@"SYSTEM\CurrentControlSet\Control\CrashControl", "CrashDumpEnabled");

        // Removable storage auditing helper and time source.
        s["Storage.HotPlugSecureOpen"] = Hklm(@"SYSTEM\CurrentControlSet\Control\Storage", "HotPlugSecureOpen");
        s["Time.Type"] = Hklm(@"SYSTEM\CurrentControlSet\Services\W32Time\Parameters", "Type");
        s["Time.NtpServer"] = Hklm(@"SYSTEM\CurrentControlSet\Services\W32Time\Parameters", "NtpServer");
    }

    /// <summary>Win32_QuickFixEngineering.InstalledOn is text: a date in the machine's format or a hexadecimal FILETIME.</summary>
    public static DateTime? ParseInstalledOn(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(text[2..], System.Globalization.NumberStyles.HexNumber, null, out var ft))
        {
            try { return DateTime.FromFileTimeUtc(ft).Date; } catch (ArgumentOutOfRangeException) { return null; }
        }
        if (DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) return d.Date;
        if (DateTime.TryParse(text, System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.None, out d)) return d.Date;
        return null;
    }

    // ---- settings, third wave: air-gap station requirements (read-only) ---------------------------------------------

    private static readonly Guid SubNoneGuid = new("fea3413e-7e05-4911-9a71-700331f1c294");        // powercfg SUB_NONE
    private static readonly Guid ConsoleLockGuid = new("0e796bdb-100d-47d6-a2d5-f7d2daa51f51");    // powercfg CONSOLELOCK: password on wake

    /// <summary>Domain membership (check N12), read from WMI Win32_ComputerSystem: "da" / "nu" and the domain or workgroup name. Local read only.</summary>
    private static void ReadDomainMembership(StationFacts f)
    {
        using var cs = new ManagementObjectSearcher("SELECT PartOfDomain, Domain FROM Win32_ComputerSystem");
        foreach (ManagementObject o in cs.Get())
        {
            f.Settings["Domain.PartOfDomain"] = o["PartOfDomain"] is true ? "da" : "nu";
            f.Settings["Domain.Name"] = o["Domain"]?.ToString() ?? "";
            break;
        }
    }

    private static void ReadSettingsWave3(StationFacts f)
    {
        var s = f.Settings;

        // TPM (WMI class readable by administrators only; without rights the keys stay empty = not read).
        Guard(() =>
        {
            using var tpm = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftTpm", "SELECT * FROM Win32_Tpm");
            var list = tpm.Get().Cast<ManagementObject>().ToList();
            if (list.Count == 0) { s["TPM.Present"] = "nu"; return; }
            var o = list[0];
            s["TPM.Present"] = "da";
            s["TPM.Enabled"] = o["IsEnabled_InitialValue"]?.ToString() ?? "";
            s["TPM.Activated"] = o["IsActivated_InitialValue"]?.ToString() ?? "";
            s["TPM.SpecVersion"] = o["SpecVersion"]?.ToString() ?? "";
            try { using var ready = o.InvokeMethod("IsReady", null, null); s["TPM.Ready"] = ready?["IsReady"]?.ToString() ?? ""; }
            catch (ManagementException) { s["TPM.Ready"] = ""; }
        });

        // Kernel DMA protection (what msinfo32 shows) and the device enumeration policy.
        s["DMA.KernelProtection"] = KernelDmaProtection();
        s["DMA.EnumerationPolicy"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\Kernel DMA Protection", "DeviceEnumerationPolicy");

        // Virtualization-based security and App Control (WDAC) enforcement, from the same WMI class as Credential Guard.
        Guard(() =>
        {
            using var dg = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard",
                "SELECT VirtualizationBasedSecurityStatus, CodeIntegrityPolicyEnforcementStatus, UsermodeCodeIntegrityPolicyEnforcementStatus FROM Win32_DeviceGuard");
            foreach (ManagementBaseObject o in dg.Get())
            {
                s["DeviceGuard.VbsStatus"] = o["VirtualizationBasedSecurityStatus"]?.ToString() ?? "";
                s["CI.KernelEnforcement"] = o["CodeIntegrityPolicyEnforcementStatus"]?.ToString() ?? "";
                s["CI.UserModeEnforcement"] = o["UsermodeCodeIntegrityPolicyEnforcementStatus"]?.ToString() ?? "";
            }
        });
        Guard(() =>
        {
            // Only the number of active policy files; their content is never opened.
            var ci = Path.Combine(Environment.SystemDirectory, "CodeIntegrity");
            var active = Path.Combine(ci, "CiPolicies", "Active");
            s["WDAC.ActivePolicyFiles"] = Directory.Exists(active) ? Directory.EnumerateFiles(active, "*.cip").Count().ToString() : "0";
            s["WDAC.LegacyPolicy"] = File.Exists(Path.Combine(ci, "SIPolicy.p7b")) ? "da" : "nu";
        });

        // Password on wake: the policy (STIG WN11-CC-000145 / -000150), the value of the active power plan, and the current user's sign-in delay.
        const string wakePolicy = @"SOFTWARE\Policies\Microsoft\Power\PowerSettings\0e796bdb-100d-47d6-a2d5-f7d2daa51f51";
        s["Wake.PolicyAC"] = Hklm(wakePolicy, "ACSettingIndex");
        s["Wake.PolicyDC"] = Hklm(wakePolicy, "DCSettingIndex");
        (s["Wake.EffectiveAC"], s["Wake.EffectiveDC"]) = ActiveSchemeConsoleLock();
        s["Wake.DelayLockInterval"] = RegRead(Registry.CurrentUser, @"Control Panel\Desktop", "DelayLockInterval");   // current user only

        // Defender scans (a separate query: an old Defender without these properties must not hide the main status read above).
        Guard(() =>
        {
            using var mp = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT FullScanEndTime, QuickScanEndTime, AMProductVersion FROM MSFT_MpComputerStatus");
            foreach (ManagementBaseObject o in mp.Get())
            {
                s["Defender.FullScanEndUtc"] = WmiTime(o["FullScanEndTime"]);
                s["Defender.QuickScanEndUtc"] = WmiTime(o["QuickScanEndTime"]);
                s["Defender.ProductVersion"] = o["AMProductVersion"]?.ToString() ?? "";
            }
        });
        Guard(() =>
        {
            using var sc = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct");
            f.AntivirusProducts = sc.Get().Cast<ManagementBaseObject>()
                .Select(o => new AntivirusProductFact(o["displayName"]?.ToString() ?? "", o["productState"] is { } ps ? Convert.ToUInt32(ps, System.Globalization.CultureInfo.InvariantCulture) : null)).ToList();
        });

        // Other interconnection paths (STIG WN11-00-000060, WN11-CC-000155, WN11-00-000395, WN11-CC-000044).
        Guard(() =>
        {
            using var sh = new ManagementObjectSearcher("SELECT Name, Path, Type FROM Win32_Share");
            f.Shares = sh.Get().Cast<ManagementBaseObject>()
                .Select(o => new ShareFact(o["Name"]?.ToString() ?? "", o["Path"]?.ToString() ?? "", o["Type"] is { } t ? Convert.ToUInt32(t, System.Globalization.CultureInfo.InvariantCulture) : 0u)).ToList();
        });
        s["RA.AllowToGetHelp"] = Hklm(@"SYSTEM\CurrentControlSet\Control\Remote Assistance", "fAllowToGetHelp");
        s["RA.PolicyAllowToGetHelp"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "fAllowToGetHelp");
        s["WinRM.ServiceStart"] = Hklm(@"SYSTEM\CurrentControlSet\Services\WinRM", "Start");
        s["WinRM.Listeners"] = SubKeyNames(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WSMAN\Listener");   // [NESIGUR] listener location; confirm with „winrm enumerate” in the lab
        Guard(() =>
        {
            using var svc = new ManagementObjectSearcher("SELECT State FROM Win32_Service WHERE Name = 'WinRM'");
            foreach (ManagementBaseObject o in svc.Get()) s["WinRM.State"] = o["State"]?.ToString() ?? "";
        });
        s["PortProxy.Entries"] = PortProxyEntries();
        s["ICS.ServiceStart"] = Hklm(@"SYSTEM\CurrentControlSet\Services\SharedAccess", "Start");
        s["ICS.PolicyShowUI"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows\Network Connections", "NC_ShowSharedAccessUI");
        s["ICS.Shared"] = IcsSharedConnections();

        // BitLocker To Go: write access to unencrypted removable drives (same keys as DevicePolicyCheck).
        var rdv = Hklm(@"SYSTEM\CurrentControlSet\Policies\Microsoft\FVE", "RDVDenyWriteAccess");
        var rdvPolicy = Hklm(@"SOFTWARE\Policies\Microsoft\FVE", "RDVDenyWriteAccess");
        s["BitLocker.RDVDenyWriteAccess"] = rdv == Absent || (rdv == "" && rdvPolicy != Absent) ? rdvPolicy : rdv;

        // Installed Windows updates, compared with the register of offline updates.
        Guard(() => f.InstalledUpdates = ReadInstalledUpdates());
    }

    /// <summary>The user rights whose holders check P42 lists (STIG WN11-UR-000015, -000045, -000065).</summary>
    internal static readonly string[] DangerousRights = ["SeTcbPrivilege", "SeCreateTokenPrivilege", "SeDebugPrivilege"];

    /// <summary>Holders of the dangerous user rights (check P42): "UserRights.&lt;right&gt;" = "S-1-…;S-1-…", "(niciunul)", or "" when not readable; "UserRights.Names" = SID=name pairs.</summary>
    private static void ReadUserRights(StationFacts f)
    {
        var (holders, names) = UserRights.Read(DangerousRights);
        foreach (var (right, value) in holders) f.Settings["UserRights." + right] = value;
        f.Settings["UserRights.Names"] = names;
    }

    /// <summary>"da" / "nu" when the registry key exists / does not; "" when it cannot be read.</summary>
    private static string KeyExists(string key)
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(key); return k is null ? "nu" : "da"; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return ""; }
    }

    /// <summary>Settings behind checks P40, P41, P43-P47 (STIG rules): registry values and DEP from WMI. A value that cannot be read stays "".</summary>
    private static void ReadStigSettings(StationFacts f)
    {
        var s = f.Settings;
        const string lsa = @"SYSTEM\CurrentControlSet\Control\Lsa";
        s["Stig.RestrictAnonymousSAM"] = Hklm(lsa, "RestrictAnonymousSAM");
        s["Stig.RestrictAnonymous"] = Hklm(lsa, "RestrictAnonymous");
        s["Stig.EveryoneIncludesAnonymous"] = Hklm(lsa, "EveryoneIncludesAnonymous");
        s["Stig.RestrictNullSessAccess"] = Hklm(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "RestrictNullSessAccess");
        s["Stig.NoLMHash"] = Hklm(lsa, "NoLMHash");
        s["Stig.LmCompatibilityLevel"] = Hklm(lsa, "LmCompatibilityLevel");

        const string installer = @"SOFTWARE\Policies\Microsoft\Windows\Installer";
        s["Stig.AlwaysInstallElevatedHklm"] = Hklm(installer, "AlwaysInstallElevated");
        s["Stig.AlwaysInstallElevatedHkcu"] = RegRead(Registry.CurrentUser, installer, "AlwaysInstallElevated");   // current user only

        Guard(() =>
        {
            using var os = new ManagementObjectSearcher("SELECT DataExecutionPrevention_SupportPolicy FROM Win32_OperatingSystem");
            foreach (ManagementBaseObject o in os.Get()) s["Stig.DepSupportPolicy"] = o["DataExecutionPrevention_SupportPolicy"]?.ToString() ?? "";
        });
        s["Stig.DisableExceptionChainValidation"] = Hklm(@"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "DisableExceptionChainValidation");

        const string winrm = @"SOFTWARE\Policies\Microsoft\Windows\WinRM";
        s["Stig.WinRmClientAllowBasic"] = Hklm(winrm + @"\Client", "AllowBasic");
        s["Stig.WinRmClientAllowUnencrypted"] = Hklm(winrm + @"\Client", "AllowUnencryptedTraffic");
        s["Stig.WinRmServiceAllowBasic"] = Hklm(winrm + @"\Service", "AllowBasic");
        s["Stig.WinRmServiceAllowUnencrypted"] = Hklm(winrm + @"\Service", "AllowUnencryptedTraffic");

        s["Stig.LlmnrEnableMulticast"] = Hklm(@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "EnableMulticast");

        s["Stig.W3svcKey"] = KeyExists(@"SYSTEM\CurrentControlSet\Services\W3SVC");
        s["Stig.W3svcStart"] = Hklm(@"SYSTEM\CurrentControlSet\Services\W3SVC", "Start");
        // IIS components without the web service (Hostable Web Core, management tools) still leave the IIS setup key (review 2026-11-09)
        s["Stig.IisInetStpKey"] = KeyExists(@"SOFTWARE\Microsoft\InetStp");
    }

    /// <summary>The installed Windows updates (Win32_QuickFixEngineering), read-only. Throws ManagementException when WMI cannot be read.</summary>
    public static List<InstalledUpdateFact> ReadInstalledUpdates()
    {
        using var q = new ManagementObjectSearcher("SELECT HotFixID, InstalledOn, Description FROM Win32_QuickFixEngineering");
        return q.Get().Cast<ManagementBaseObject>()
            .Select(o => new InstalledUpdateFact(o["HotFixID"]?.ToString() ?? "", ParseInstalledOn(o["InstalledOn"]?.ToString()), o["Description"]?.ToString() ?? "")).ToList();
    }

    /// <summary>A WMI date as UTC ISO text; <see cref="Absent"/> when there is none (a scan that never ran is reported as empty or as the year 1601).</summary>
    private static string WmiTime(object? v)
    {
        if (v is not string d || d.Length < 14) return Absent;
        try { var t = ManagementDateTimeConverter.ToDateTime(d).ToUniversalTime(); return t.Year < 2000 ? Absent : t.ToString("o", System.Globalization.CultureInfo.InvariantCulture); }
        catch (ArgumentOutOfRangeException) { return Absent; }
    }

    /// <summary>Subkey names joined by "; ", "(niciuna)" when the key has none, <see cref="Absent"/> when the key does not exist, "" when it cannot be read.</summary>
    private static string SubKeyNames(string key)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            if (k is null) return Absent;
            var names = k.GetSubKeyNames();
            return names.Length == 0 ? "(niciuna)" : string.Join("; ", names);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return ""; }
    }

    /// <summary>netsh interface portproxy entries, read from the registry: "v4tov4/tcp: 0.0.0.0/8080 → 10.0.0.5/80"; <see cref="Absent"/> when there is none.</summary>
    private static string PortProxyEntries()
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PortProxy");
            if (root is null) return Absent;
            var list = new List<string>();
            foreach (var kind in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(kind);
                if (k is null) continue;
                foreach (var proto in k.GetSubKeyNames())
                {
                    using var p = k.OpenSubKey(proto);
                    if (p is null) continue;
                    foreach (var n in p.GetValueNames()) list.Add($"{kind}/{proto}: {n} → {p.GetValue(n)}");
                }
            }
            return list.Count == 0 ? Absent : string.Join("; ", list);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return ""; }
    }

    /// <summary>Connections with Internet Connection Sharing on, read through the Windows sharing interface (no change): "da: …", "nu", or "" when unreadable.</summary>
    private static string IcsSharedConnections()
    {
        try
        {
            var t = Type.GetTypeFromProgID("HNetCfg.HNetShare", false);
            if (t is null) return "";
            dynamic mgr = Activator.CreateInstance(t)!;
            var names = new List<string>();
            foreach (var conn in mgr.EnumEveryConnection)
            {
                dynamic cfg = mgr.INetSharingConfigurationForINetConnection[conn];
                if (!(bool)cfg.SharingEnabled) continue;
                dynamic props = mgr.NetConnectionProps[conn];
                names.Add($"{(string)props.Name} ({((int)cfg.SharingConnectionType == 0 ? "își partajează conexiunea" : "primește conexiunea partajată")})");
            }
            return names.Count == 0 ? "nu" : "da: " + string.Join("; ", names);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or UnauthorizedAccessException or NotImplementedException or NotSupportedException) { return ""; }
    }

    // [NESIGUR] SystemDmaGuardPolicyInformation = 202, from the public Windows headers (phnt); it is the value msinfo32 shows as „Kernel DMA Protection”. Confirm in the lab.
    private const int SystemDmaGuardPolicyInformation = 202;
    [System.Runtime.InteropServices.DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int infoClass, out byte info, int length, out int returnLength);

    /// <summary>"1" = on, "0" = off, "" = unknown (the call failed or the Windows version does not know the information class).</summary>
    private static string KernelDmaProtection()
    {
        try { return NtQuerySystemInformation(SystemDmaGuardPolicyInformation, out var on, 1, out _) == 0 ? (on != 0 ? "1" : "0") : ""; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return ""; }
    }

    [System.Runtime.InteropServices.DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);
    [System.Runtime.InteropServices.DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint value);
    [System.Runtime.InteropServices.DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint value);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    /// <summary>CONSOLELOCK of the active power plan, on mains (AC) and on battery (DC): "1" = password on wake, "0" = no password, "" = not read.</summary>
    private static (string Ac, string Dc) ActiveSchemeConsoleLock()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0 || p == IntPtr.Zero) return ("", "");
            try
            {
                var scheme = System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(p);
                Guid sub = SubNoneGuid, setting = ConsoleLockGuid;
                var ac = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out var a) == 0 ? a.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
                var dc = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out var d) == 0 ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
                return (ac, dc);
            }
            finally { LocalFree(p); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return ("", ""); }
    }

    // ---- volumes (BitLocker on every fixed volume, BitLocker To Go on connected media) -------------------------

    private static void ReadVolumes(StationFacts f)
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable).ToList();
        foreach (var d in drives.Where(d => d.DriveType == DriveType.Removable)) f.RemovableDrivesNow.Add(d.Name.TrimEnd('\\'));
        var sys = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        try
        {
            var list = new List<VolumeFact>();
            using var s = new ManagementObjectSearcher(@"root\cimv2\Security\MicrosoftVolumeEncryption", "SELECT * FROM Win32_EncryptableVolume");
            foreach (ManagementObject v in s.Get())
            {
                using (v)
                {
                    // Volumes without a letter (recovery or system partitions) hold no user data that can be opened directly; they are not evaluated.
                    if (v["DriveLetter"]?.ToString() is not { Length: > 0 } drive) continue;
                    int? type = Int(v.Properties.Cast<PropertyData>().Any(p => p.Name == "VolumeType") ? v["VolumeType"] : null);
                    var kind = drive.Equals(sys, StringComparison.OrdinalIgnoreCase) || type == 0 ? VolumeKind.Sistem
                        : type == 2 || f.RemovableDrivesNow.Contains(drive, StringComparer.OrdinalIgnoreCase) ? VolumeKind.Amovibil : VolumeKind.Fix;
                    list.Add(new VolumeFact(drive, kind, Int(v["ProtectionStatus"]), Int(v["ConversionStatus"]), Protectors(v)));
                }
            }
            foreach (var d in drives)
            {
                var letter = d.Name.TrimEnd('\\');
                if (!list.Any(x => x.Drive.Equals(letter, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new VolumeFact(letter, d.DriveType == DriveType.Removable ? VolumeKind.Amovibil : letter.Equals(sys, StringComparison.OrdinalIgnoreCase) ? VolumeKind.Sistem : VolumeKind.Fix,
                        null, null, null, "Windows nu raportează starea BitLocker pentru această unitate"));
            }
            f.Volumes = list;
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace) { f.Settings[BitLockerNotInstalledKey] = "1"; }
        catch (Exception ex) when (IsSourceFailure(ex))
        {
            f.Settings["BitLocker.Volumes.Error"] = LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
        }

        static int? Int(object? o) => o is null ? null : Convert.ToInt32(o, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The key protector types of a volume (read-only WMI methods GetKeyProtectors / GetKeyProtectorType); null when they cannot be read.</summary>
    private static IReadOnlyList<int>? Protectors(ManagementObject v)
    {
        try
        {
            using var input = v.GetMethodParameters("GetKeyProtectors");
            input["KeyProtectorType"] = 0u;
            using var output = v.InvokeMethod("GetKeyProtectors", input, null);
            if (output?["VolumeKeyProtectorID"] is not string[] ids) return [];
            var types = new List<int>();
            foreach (var id in ids)
            {
                using var ti = v.GetMethodParameters("GetKeyProtectorType");
                ti["VolumeKeyProtectorID"] = id;
                using var to = v.InvokeMethod("GetKeyProtectorType", ti, null);
                if (to?["KeyProtectorType"] is { } kt) types.Add(Convert.ToInt32(kt, System.Globalization.CultureInfo.InvariantCulture));
            }
            return types;
        }
        catch (ManagementException) { return null; }
    }

    // ---- classified folders: audit rules (SACL) -----------------------------------------------------------------

    /// <summary>
    /// The archived Security logs in winevt\Logs (Archive-Security-*.evtx) with the time of their first and last event and the computer that wrote them,
    /// read from the file only; the newest <paramref name="maxArchives"/> (the file names carry the date), the rest counted. Archives kept elsewhere
    /// (exported to media) are not seen; check A18 says so.
    /// </summary>
    internal static void ReadSecurityArchives(StationFacts f, int maxArchives = 200)
    {
        var logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "winevt", "Logs");
        if (!Directory.Exists(logs)) return;
        var all = Directory.EnumerateFiles(logs, "Archive-Security-*.evtx").OrderDescending(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var file in all.Take(maxArchives))
        {
            try
            {
                var (first, computer) = EdgeEvent(file, reverse: false);
                f.SecurityArchives.Add(new SecurityArchiveFact(Path.GetFileName(file), first, EdgeEvent(file, reverse: true).Time, "", computer));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or EventLogException or IOException)
            {
                f.SecurityArchives.Add(new SecurityArchiveFact(Path.GetFileName(file), null, null, ex is UnauthorizedAccessException ? "acces refuzat (necesită administrator)" : ErrorText.Of(ex)));
            }
        }
        f.SecurityArchivesNotRead = Math.Max(0, all.Count - maxArchives);
    }

    private static (DateTimeOffset? Time, string Computer) EdgeEvent(string file, bool reverse)
    {
        using var reader = new EventLogReader(new EventLogQuery(file, PathType.FilePath) { ReverseDirection = reverse });
        using var rec = reader.ReadEvent();
        return (rec?.TimeCreated is { } t ? new DateTimeOffset(t.ToUniversalTime(), TimeSpan.Zero) : null, rec?.MachineName ?? "");
    }

    /// <summary>
    /// Reads the audit rules of each folder. Reading a SACL needs the "Manage auditing and security log" right (administrators); the .NET call turns it
    /// on in this process only, for the read, and nothing on the folder changes. Without the right the folder is reported as not read.
    /// </summary>
    internal static List<FolderAuditFact> ReadFolderAudits(IEnumerable<string> folders)
    {
        var r = new List<FolderAuditFact>();
        foreach (var path in folders.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var di = new DirectoryInfo(path);
                if (!di.Exists) { r.Add(new FolderAuditFact(path, false, null, "", "")); continue; }
                var sec = di.GetAccessControl(System.Security.AccessControl.AccessControlSections.Audit);
                var rules = sec.GetAuditRules(true, true, typeof(SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAuditRule>().ToList();
                var list = rules.Select(x => new AuditRuleFact(x.IdentityReference.Value, Account(x.IdentityReference), (int)x.FileSystemRights,
                    x.AuditFlags.HasFlag(System.Security.AccessControl.AuditFlags.Success), x.AuditFlags.HasFlag(System.Security.AccessControl.AuditFlags.Failure),
                    x.InheritanceFlags.HasFlag(System.Security.AccessControl.InheritanceFlags.ObjectInherit))).ToList();
                r.Add(new FolderAuditFact(path, true, rules.Count, string.Join("; ", rules.Select(x => $"{Account(x.IdentityReference)}: {x.FileSystemRights} ({x.AuditFlags})")), "",
                    list, di.LinkTarget ?? "", ClassifiedFactCollector.ShortPath(di.FullName)));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                r.Add(new FolderAuditFact(path, true, null, "", ex is UnauthorizedAccessException ? "regulile de audit nu au putut fi citite (necesită administrator)" : ErrorText.Of(ex)));
            }
        }
        return r;

        static string Account(IdentityReference id)
        {
            try { return id.Translate(typeof(NTAccount)).Value; }
            catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return id.Value; }
        }
    }

    // ---- network ----------------------------------------------------------------------------------------------

    private static IEnumerable<NetworkProfileFact> ReadNetworkProfiles()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Profiles");
        if (root is null) yield break;
        foreach (var guid in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(guid);
            if (k is null) continue;
            var kind = (k.GetValue("NameType") as int?) switch { 71 => "Wi-Fi", 6 => "cablu (Ethernet)", 23 => "VPN", 243 => "bandă largă mobilă", var x => $"tip {x}" };
            yield return new NetworkProfileFact(k.GetValue("ProfileName")?.ToString() ?? guid, kind,
                SystemTime(k.GetValue("DateCreated") as byte[]), SystemTime(k.GetValue("DateLastConnected") as byte[]), k.GetValue("Description")?.ToString() ?? "");
        }
    }

    /// <summary>NetworkList dates are SYSTEMTIME structures in local time.</summary>
    public static DateTime? SystemTime(byte[]? b)
    {
        if (b is null || b.Length < 16) return null;
        int U(int i) => b[i] | (b[i + 1] << 8);
        try { return new DateTime(U(0), U(2), U(6), U(8), U(10), U(12), U(14), DateTimeKind.Local); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static IEnumerable<string> ReadConnectedInterfaces() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Where(n => n.GetIPProperties().UnicastAddresses.Any(a => !System.Net.IPAddress.IsLoopback(a.Address) && !a.Address.IsIPv6LinkLocal &&
                                                                   !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal)))
            .Select(n => $"{n.Name} ({n.NetworkInterfaceType}): {string.Join(", ", n.GetIPProperties().UnicastAddresses.Select(a => a.Address))}");

    internal static IEnumerable<UsbDeviceFact> ReadUsbStor()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USBSTOR");
        if (root is null) yield break;
        foreach (var dev in root.GetSubKeyNames())
        {
            using var d = root.OpenSubKey(dev);
            if (d is null) continue;
            foreach (var serial in d.GetSubKeyNames())
            {
                using var s = d.OpenSubKey(serial);
                yield return new UsbDeviceFact(dev, serial, s?.GetValue("FriendlyName")?.ToString() ?? "", @"HKLM\SYSTEM\CurrentControlSet\Enum\USBSTOR");
            }
        }
    }

    // ---- logs -------------------------------------------------------------------------------------------------

    /// <summary>Budget of 4656 / 4660 / 4663 records about the classified folders and removable media, separate from the general per-id cap.</summary>
    public const int ClassifiedBudget = 50000;

    private static void ReadChannel(StationFacts f, string channel, int[] ids, DateTimeOffset since, int maxPerId, Func<int, IReadOnlyDictionary<string, string>, bool>? classified = null)
    {
        var perClassified = new Dictionary<int, int>();
        DateTimeOffset? oldest = null;
        long count = 0;
        try
        {
            using (var r = new EventLogReader(new EventLogQuery(channel, PathType.LogName, "*")))
            using (var first = r.ReadEvent())
                oldest = first?.TimeCreated?.ToUniversalTime();

            var perId = new Dictionary<int, int>();
            // Windows rejects an event-log XPath with more than 22 OR-ed conditions ("The specified query is invalid"); Security asks for 25 IDs.
            foreach (var xpath in EventLogXPath.ForIds(ids, since))
            {
                var q = new EventLogQuery(channel, PathType.LogName, xpath) { ReverseDirection = true };
                using var reader = new EventLogReader(q);
                for (var rec = reader.ReadEvent(); rec is not null; rec = reader.ReadEvent())
                {
                    using (rec)
                    {
                        perId.TryGetValue(rec.Id, out var n);
                        Dictionary<string, string>? data = null;
                        if (classified is not null && rec.Id is 4656 or 4660 or 4663)
                        {
                            perClassified.TryGetValue(rec.Id, out var nc);
                            if (n >= maxPerId && nc >= ClassifiedBudget) { perClassified[rec.Id] = nc + 1; continue; }
                            data = ReadData(rec);
                            if (rec.Task is { } t0) data["_Task"] = t0.ToString(System.Globalization.CultureInfo.InvariantCulture);
                            if (classified(rec.Id, data))
                            {
                                perClassified[rec.Id] = nc + 1;
                                if (nc >= ClassifiedBudget) continue;
                            }
                            else
                            {
                                if (n >= maxPerId) continue;
                                perId[rec.Id] = n + 1;
                            }
                        }
                        else
                        {
                            if (n >= maxPerId) continue;
                            perId[rec.Id] = n + 1;
                        }
                        count++;
                        data ??= ReadData(rec);
                        // 4656 / 4663 of the "Removable Storage" subcategory (task 12802) are writes on removable media even when the volume is no longer mapped
                        if (rec.Id is 4656 or 4663 && channel == "Security" && rec.Task is { } task) data["_Task"] = task.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        f.Logs.Add(new LogFact(channel, rec.Id, rec.TimeCreated?.ToUniversalTime() ?? DateTime.MinValue, rec.RecordId ?? 0,
                            rec.UserId?.Value ?? "", data) { Provider = rec.ProviderName ?? "" });
                    }
                }
            }
            foreach (var (eid, n) in perClassified.Where(p => p.Value > ClassifiedBudget))
                f.Gaps.Add(new EvidenceGap($"{channel} {eid} (foldere clasificate)", EvidenceStatus.Partial, $"limitat la cele mai recente {LogAnalyzer.Dfir.Language.RoText.Count(ClassifiedBudget, "eveniment", "evenimente")}",
                    "Pot lipsi accese mai vechi la fișierele clasificate", "Analiză offline a jurnalului exportat", "Da"));
            foreach (var (eid, n) in perId.Where(p => p.Value >= maxPerId))
                f.Gaps.Add(new EvidenceGap($"{channel} {eid}", EvidenceStatus.Partial, $"limitat la cele mai recente {LogAnalyzer.Dfir.Language.RoText.Count(maxPerId, "eveniment", "evenimente")}",
                    "Numărătorile pentru acest eveniment sunt minime, nu totale", "Analiză offline a jurnalului exportat", "Da"));
            f.Coverage.Add(new ChannelCoverage(channel, oldest, count, true,
                oldest is { } o && o > since ? "jurnalul începe după începutul perioadei" : ""));
        }
        catch (EventLogNotFoundException)
        {
            f.Coverage.Add(new ChannelCoverage(channel, null, 0, false, "jurnalul nu există pe această stație"));
        }
        catch (Exception ex) when (IsSourceFailure(ex))
        {
            var why = ex is UnauthorizedAccessException ? "acces refuzat (necesită administrator)" : LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            f.Coverage.Add(new ChannelCoverage(channel, oldest, count, false, why));
            f.Gaps.Add(new EvidenceGap($"Jurnal {channel}", EvidenceStatus.NotAvailable, why,
                "Activitatea înregistrată în acest jurnal nu este evaluată", "Export wevtutil ca administrator", "Cu drepturi de administrator"));
        }
    }

    private static Dictionary<string, string> ReadData(EventRecord rec)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var x = LogAnalyzer.Dfir.IO.SafeXml.Parse(rec.ToXml());
            var root = x.Root!;
            int i = 0;
            foreach (var section in root.Elements().Where(e => e.Name.LocalName is "EventData" or "UserData"))
                foreach (var e in section.Descendants().Where(e => !e.HasElements))
                    d[e.Attribute("Name")?.Value ?? (e.Name.LocalName == "Data" ? $"Data{i++}" : e.Name.LocalName)] = e.Value;
        }
        catch (System.Xml.XmlException ex) { d["_XmlError"] = ex.Message; }
        return d;
    }
}

/// <summary>
/// Event-log XPath for a list of event IDs. The Windows event-log query engine refuses more than 22 OR-ed conditions in one expression
/// ("The specified query is invalid", measured on Windows 11), so the IDs are split into groups of at most <see cref="MaxIdsPerQuery"/>.
/// </summary>
public static class EventLogXPath
{
    public const int MaxIdsPerQuery = 20;

    public static IEnumerable<string> ForIds(IReadOnlyCollection<int> ids, DateTimeOffset since)
    {
        var time = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var chunk in ids.Distinct().Chunk(MaxIdsPerQuery))
            yield return $"*[System[({string.Join(" or ", chunk.Select(i => $"EventID={i}"))}) and TimeCreated[@SystemTime>='{time}']]]";
    }
}
