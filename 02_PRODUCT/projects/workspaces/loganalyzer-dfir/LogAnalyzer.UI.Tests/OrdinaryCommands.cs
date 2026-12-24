using System;
using System.Collections.Generic;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// The command lines of ordinary work from the tests of the shipped rules (<c>ShippedRulesTests.Ordinary</c>): Windows servicing, installers, Office, browsers, backup,
    /// the daily work of an administrator and what this application itself runs. None of them may give a High or Critical alert in any engine.
    /// </summary>
    internal static class OrdinaryCommands
    {
        public static readonly (string Parent, string Line)[] All =
        [
            // Windows servicing and installers
            ("services.exe", @"C:\Windows\servicing\TrustedInstaller.exe"),
            ("svchost.exe", @"C:\Windows\System32\wuauclt.exe /RunHandlerComServer"),
            ("svchost.exe", @"C:\Windows\System32\usoclient.exe StartScan"),
            ("TiWorker.exe", @"C:\Windows\System32\dism.exe /online /cleanup-image /startcomponentcleanup"),
            ("services.exe", @"C:\Windows\System32\msiexec.exe /V"),
            ("msiexec.exe", @"C:\Windows\syswow64\MsiExec.exe -Embedding 9A1B C"),
            ("explorer.exe", @"C:\Windows\System32\msiexec.exe /i C:\Users\user\Downloads\tool.msi"),
            ("setup.exe", @"C:\Windows\System32\msiexec.exe /qn /norestart /i ""C:\Users\user\AppData\Local\Temp\x\vc_runtime.msi"""),
            ("setup.exe", @"C:\Windows\System32\regsvr32.exe /s ""C:\Program Files\App\shellext.dll"""),
            ("setup.exe", @"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe ""C:\Program Files\App\addin.dll"" /codebase /silent"),
            ("setup.exe", @"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\InstallUtil.exe /LogToConsole=false ""C:\Program Files\App\svc.exe"""),
            ("setup.exe", @"C:\Windows\System32\cmd.exe /c del /q C:\Users\user\AppData\Local\Temp\setup.tmp"),
            ("setup.exe", @"C:\Windows\System32\cscript.exe //B //NoLogo C:\Users\user\AppData\Local\Temp\check.vbs"),
            ("setup.exe", @"C:\Windows\System32\rundll32.exe C:\Windows\Installer\MSI1.tmp,zzzzInvokeManagedCustomActionOutOfProc"),
            ("services.exe", @"""C:\Program Files (x86)\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe"" /svc"),
            ("svchost.exe", @"C:\Windows\System32\rundll32.exe C:\Windows\System32\Windows.StateRepositoryClient.dll,StateRepositoryDoMaintenanceTasks"),
            ("svchost.exe", @"C:\Windows\System32\rundll32.exe /d acproxy.dll,PerformAutochkOperations"),
            ("pcasvc", @"C:\Windows\System32\pcaui.exe /g {x} /x {y}"),
            ("MsMpEng.exe", @"""C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MpCmdRun.exe"" -SignaturesUpdateService -ScheduleJob"),
            ("svchost.exe", @"C:\Windows\System32\certutil.exe -f -generateSSTFromWU roots.sst"),
            ("setup.exe", @"C:\Windows\System32\msiexec.exe /i ""C:\Kit\agent.msi"" SERVER=https://mgmt.example.invalid:8443 /qn"),
            // Office, browsers, readers, printing
            ("explorer.exe", @"""C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE"" /n ""C:\Users\user\Documents\raport.docx"""),
            ("WINWORD.EXE", @"C:\Windows\splwow64.exe 12288"),
            ("WINWORD.EXE", @"""C:\Program Files\Microsoft Office\root\Office16\protocolhandler.exe"" ms-word:ofe"),
            ("OUTLOOK.EXE", @"""C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"" --single-argument https://example.invalid/"),
            ("explorer.exe", @"""C:\Program Files\Google\Chrome\Application\chrome.exe"" --type=renderer --lang=ro"),
            ("firefox.exe", @"""C:\Program Files\Mozilla Firefox\firefox.exe"" -contentproc -childID 2"),
            ("Acrobat.exe", @"""C:\Program Files\Adobe\Acrobat DC\Acrobat\AcroCEF\AcroCEF.exe"" --backgroundcolor=16514043"),
            ("spoolsv.exe", @"C:\Windows\System32\PrintIsolationHost.exe -Embedding"),
            ("explorer.exe", @"rundll32.exe printui.dll,PrintUIEntry /o /n ""Imprimanta"""),
            ("explorer.exe", @"C:\Windows\System32\control.exe printers"),
            // backup and maintenance
            ("svchost.exe", @"C:\Windows\System32\wbadmin.exe start backup -backupTarget:E: -include:C: -quiet"),
            ("taskeng.exe", @"C:\Windows\System32\robocopy.exe C:\Data \\server\backup /MIR /R:1"),
            ("taskeng.exe", @"C:\Windows\System32\forfiles.exe /p C:\Logs /d -30 /c ""cmd /c del @path"""),
            ("taskeng.exe", @"""C:\Program Files\7-Zip\7z.exe"" a D:\backup\logs.7z C:\Logs"),
            ("taskeng.exe", @"""C:\Program Files\7-Zip\7z.exe"" a -pParolaBackup D:\backup\docs.7z C:\Docs"),
            ("cmd.exe", @"vssadmin list shadows"),
            ("explorer.exe", @"C:\Windows\System32\cleanmgr.exe /sageset:1"),
            ("svchost.exe", @"C:\Windows\System32\defrag.exe -c -h -o"),
            // daily work of an administrator
            ("cmd.exe", "ipconfig /all"),
            ("cmd.exe", "whoami /groups"),
            ("cmd.exe", "net use Z: \\\\server\\share /persistent:yes"),
            ("cmd.exe", "net user"),
            ("cmd.exe", "gpupdate /force"),
            ("cmd.exe", "gpresult /r"),
            ("cmd.exe", "sfc /scannow"),
            ("cmd.exe", "chkdsk C: /scan"),
            ("cmd.exe", "sc query spooler"),
            ("cmd.exe", "schtasks /query /fo csv"),
            ("cmd.exe", "netsh wlan show profiles"),
            ("cmd.exe", "netsh interface ip show config"),
            ("cmd.exe", "reg query HKLM\\SOFTWARE\\Microsoft /s /f password"),
            ("cmd.exe", "reg add HKCU\\Software\\App /v x /d 1 /f"),
            ("cmd.exe", "findstr /s /i error C:\\Logs\\*.log"),
            ("cmd.exe", "certutil -store my"),
            ("cmd.exe", "certutil -hashfile C:\\Kit\\setup.exe SHA256"),
            ("cmd.exe", "cmdkey /add:fileserver /user:dom\\user"),
            ("cmd.exe", "ssh -i key admin@server"),
            ("cmd.exe", "curl -s -o out.json https://example.invalid/api"),
            ("cmd.exe", "mstsc /v:server01 /admin"),
            ("cmd.exe", "wmic logicaldisk get size,freespace,caption"),
            ("cmd.exe", "cscript //nologo C:\\Windows\\System32\\slmgr.vbs /xpr"),
            ("cmd.exe", "cmd /c dism /online /get-features"),
            ("explorer.exe", "powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\\Scripts\\inventory.ps1"),
            // what this application itself runs while collecting and containing
            ("LogAnalyzer.exe", @"C:\Windows\System32\reg.exe save HKLM\SYSTEM C:\Cases\C1\Raw\Registry\SYSTEM /y"),
            ("LogAnalyzer.exe", @"C:\Windows\System32\reg.exe save HKLM\SOFTWARE C:\Cases\C1\Raw\Registry\SOFTWARE /y"),
            ("LogAnalyzer.exe", @"C:\Windows\System32\reg.exe save HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System C:\Cases\C1\Raw\Registry\uac /y"),
            ("LogAnalyzer.exe", @"C:\Windows\System32\auditpol.exe /get /category:* /r"),
            ("LogAnalyzer.exe", @"C:\Windows\System32\bcdedit.exe /enum all /v"),
            ("LogAnalyzer.exe", @"C:\Windows\System32\netsh.exe advfirewall firewall add rule name=""LA block"" dir=out action=block remoteip=203.0.113.7"),
            ("powershell.exe", @"vssadmin.exe delete shadows ""/shadow={00000000-0000-0000-0000-000000000000}"" /quiet"),
            ("powershell.exe", @"wevtutil.exe epl Security C:\t\Security.evtx"),
            ("LogAnalyzer.exe", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""C:\Program Files\LogAnalyzer\Scripts\AuditCollector.ps1"""),
            ("LogAnalyzer.exe", @"C:\Windows\System32\esentutl.exe /y /vss C:\Windows\appcompat\Programs\Amcache.hve /d C:\Cases\C1\Raw\Amcache.hve"),
        ];

        /// <summary>The program of a line with its folder: the one it names, or System32.</summary>
        public static string ImageOf(string line)
        {
            var first = line.StartsWith('"') ? line[1..line.IndexOf('"', 1)] : line.Split(' ')[0];
            return Full(first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? first : first + ".exe");
        }

        public static string Full(string program) => program.Contains('\\') ? program : @"C:\Windows\System32\" + program;
    }
}
