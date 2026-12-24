<#
.SYNOPSIS
  Runs a published edition on a real Windows desktop the way a customer does and says what it saw.
.DESCRIPTION
  Activation with a licence issued by LogAnalyzer.KeyGen for the hardware ID shown by the application, the first administrator, the first-run
  guide, the lock of the session, every page of the menu, the station control with its PDF report, an investigation of this station with its report, the demonstration
  case when there is one, a very large log when asked, then a second start. Everything
  goes through the windows of the application (UI Automation for reading and typing, the real mouse for clicking), nothing through its code.
  Exit 0 = every step passed. A step that fails is an error annotation, a picture in the output folder and exit code 1; the later steps still run
  when they can. Runs under Windows PowerShell 5.1 (UI Automation is part of the .NET Framework there).
  On a desktop that takes no mouse (tried on a window of this script) the buttons are pressed the way a screen reader presses them, and the wheel is not
  tried; the output says so. The page of the Windows setup that covers the desktop of the Windows 11 machines of GitHub is closed first.
.EXAMPLE
  ./eng/e2e/Invoke-CustomerRun.ps1 -Exe $exe -KeyGen $keygen -PrivateKey $key -Module insula -OutputDirectory $out
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $KeyGen,
    [Parameter(Mandatory)] [string] $PrivateKey,
    [Parameter(Mandatory)] [ValidateSet('insula', 'arhipelag', 'continent')] [string] $Module,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $DemoFolder = '',      # the seller's demonstration folder (with the subfolder 'caz'), opened as a saved case
    [int] $ControlMinutes = 10,
    [int] $InvestigationMinutes = 15,
    [int] $LargeLogEvents = 0       # above 0: a log with that many events is written, imported on the log page and timed
)
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false) } catch { }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -IgnoreWarnings -ReferencedAssemblies System.Drawing, System.Core -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

public sealed class LaWindow { public IntPtr Handle; public string Title; public string Class; public Rectangle Bounds; }

public static class LaDesk
{
    delegate bool EnumProc(IntPtr window, IntPtr value);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public uint ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr value);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr value);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out RECT bounds);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr context, uint flags);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, UIntPtr w, IntPtr l, uint flags, uint milliseconds, out UIntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsW(ref DEVMODE value, uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window, uint message, UIntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr window, uint message, UIntPtr w, string l);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr window);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT at);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT at);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint which);

    public static string Screen { get { return GetSystemMetrics(0) + "x" + GetSystemMetrics(1); } }

    /// <summary>The largest mode up to the asked size; the runner starts at 1024x768.</summary>
    public static string Enlarge(int width, int height)
    {
        DEVMODE best = new DEVMODE(); bool found = false; string seen = "";
        for (int i = 0; ; i++)
        {
            DEVMODE m = new DEVMODE(); m.Size = (ushort)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettingsW(null, i, ref m)) break;
            string name = m.PelsWidth + "x" + m.PelsHeight;
            if (!seen.Contains(name + " ")) seen += name + " ";
            if (m.PelsWidth > width || m.PelsHeight > height) continue;
            if (!found || (long)m.PelsWidth * m.PelsHeight > (long)best.PelsWidth * best.PelsHeight) { best = m; found = true; }
        }
        int code = found ? ChangeDisplaySettingsW(ref best, 0) : -99;
        return "moduri: " + seen + "; ales " + best.PelsWidth + "x" + best.PelsHeight + " (cod " + code + ")";
    }

    static LaWindow Describe(IntPtr w)
    {
        var title = new StringBuilder(4096); GetWindowTextW(w, title, 4096);
        var name = new StringBuilder(256); GetClassNameW(w, name, 256);
        RECT r; GetWindowRect(w, out r);
        return new LaWindow { Handle = w, Title = title.ToString(), Class = name.ToString(), Bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) };
    }

    public static List<LaWindow> Windows(int process)
    {
        var list = new List<LaWindow>();
        EnumWindows(delegate(IntPtr w, IntPtr v)
        {
            uint pid; GetWindowThreadProcessId(w, out pid);
            if (pid != (uint)process || !IsWindowVisible(w)) return true;
            LaWindow found = Describe(w);
            if (found.Bounds.Width >= 40 && found.Bounds.Height >= 20) list.Add(found);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>The controls of a message box: they are windows of their own, which UI Automation does not describe to PowerShell.</summary>
    public static List<LaWindow> Children(IntPtr parent)
    {
        var list = new List<LaWindow>();
        EnumChildWindows(parent, delegate(IntPtr w, IntPtr v) { if (IsWindowVisible(w)) list.Add(Describe(w)); return true; }, IntPtr.Zero);
        return list;
    }

    public static bool Responds(IntPtr window, int milliseconds)
    {
        UIntPtr result;
        return SendMessageTimeoutW(window, 0, UIntPtr.Zero, IntPtr.Zero, 0x0002, (uint)milliseconds, out result) != IntPtr.Zero;
    }

    public static void Front(IntPtr window) { SetForegroundWindow(window); }

    /// <summary>The default answer of a native dialog (OK, Save), and the request to close any window.</summary>
    public static void Accept(IntPtr dialog) { PostMessageW(dialog, 0x0111, new UIntPtr(1), IntPtr.Zero); }
    public static void Close(IntPtr window) { PostMessageW(window, 0x0010, UIntPtr.Zero, IntPtr.Zero); }

    /// <summary>Types into the name box of a native file or folder dialog.</summary>
    public static bool Type(IntPtr dialog, string text)
    {
        LaWindow box = null;
        foreach (LaWindow child in Children(dialog))
            if (child.Class == "Edit" && (box == null || GetDlgCtrlID(child.Handle) == 1152 || GetDlgCtrlID(child.Handle) == 1148)) box = child;
        if (box == null) return false;
        SendMessageW(box.Handle, 0x000C, UIntPtr.Zero, text);
        return true;
    }

    public static void Click(int x, int y)
    {
        SetCursorPos(x, y); System.Threading.Thread.Sleep(60);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(40);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    }

    /// <summary>Presses a button of a native dialog without the mouse.</summary>
    public static void Press(IntPtr button) { PostMessageW(button, 0x00F5, UIntPtr.Zero, IntPtr.Zero); }

    static string Program(IntPtr window)
    {
        uint pid; GetWindowThreadProcessId(window, out pid);
        string name; try { name = Process.GetProcessById((int)pid).ProcessName; } catch (Exception) { name = "?"; }
        LaWindow w = Describe(window);
        return name + " (" + pid + ") [" + w.Class + "] '" + w.Title + "' " + w.Bounds.X + "," + w.Bounds.Y + " " + w.Bounds.Width + "x" + w.Bounds.Height;
    }

    /// <summary>What the mouse meets at this point of the screen: where the cursor really is and whose window is under it.</summary>
    public static string Under(int x, int y)
    {
        POINT at; bool moved = SetCursorPos(x, y), read = GetCursorPos(out at);
        return "cursorul cerut la " + x + "," + y + (moved ? "" : " (refuzat)") + (read ? ", este la " + at.X + "," + at.Y + "; sub el: " + Program(GetAncestor(WindowFromPoint(at), 2)) : ", nu se poate citi");
    }

    /// <summary>Every window that a person would see, with its program.</summary>
    public static List<string> OnScreen()
    {
        var list = new List<string>();
        EnumWindows(delegate(IntPtr w, IntPtr v) { if (IsWindowVisible(w) && Describe(w).Bounds.Width >= 40) list.Add(Program(w)); return true; }, IntPtr.Zero);
        return list;
    }

    /// <summary>One turn of the mouse wheel at a point of the screen: below zero = down.</summary>
    public static void Wheel(int x, int y, int delta)
    {
        SetCursorPos(x, y); System.Threading.Thread.Sleep(15);
        mouse_event(0x0800, 0, 0, unchecked((uint)delta), UIntPtr.Zero); System.Threading.Thread.Sleep(25);
    }

    public static Bitmap Picture(IntPtr window)
    {
        RECT r; GetWindowRect(window, out r);
        var bitmap = new Bitmap(Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top));
        using (var g = Graphics.FromImage(bitmap))
        {
            IntPtr dc = g.GetHdc();
            try { PrintWindow(window, dc, 2); } finally { g.ReleaseHdc(dc); }
        }
        return bitmap;
    }
}

public static class LaLog
{
    /// <summary>Fills a log the way a busy station does: a few kinds of events, texts with accounts, files and stations.</summary>
    public static void Fill(string log, int events, int threads)
    {
        var writers = new System.Threading.Thread[threads];
        Exception wrong = null;
        for (int t = 0; t < threads; t++)
        {
            int first = t;
            writers[t] = new System.Threading.Thread(delegate()
            {
                try
                {
                    using (var writer = new EventLog(log, ".", log))
                        for (int i = first; i < events; i += threads) Write(writer, i);
                }
                catch (Exception e) { wrong = e; }      // one that left the thread would end the whole script, without a line about it
            });
            writers[t].Start();
        }
        foreach (var writer in writers) writer.Join();
        if (wrong != null) throw new InvalidOperationException("jurnalul de probă nu s-a putut scrie: " + wrong.GetType().Name + ": " + wrong.Message);
    }

    // the service of a log made a moment ago refuses a write now and then: the same event is offered again, at most five times
    static void Write(EventLog writer, int i)
    {
        for (int tries = 1; ; tries++)
            try
            {
                writer.WriteEntry("Contul proba" + (i % 40) + " a deschis fișierul C:\\Lucru\\dosar" + (i % 500) + "\\document" + i + ".docx de pe stația LAB-PC" + (i % 25) +
                                  " în sesiunea 0x" + i.ToString("x"), i % 50 == 0 ? EventLogEntryType.Warning : EventLogEntryType.Information, 1000 + i % 20);
                return;
            }
            catch (Exception) { if (tries == 5) throw; System.Threading.Thread.Sleep(200 * tries); }
    }

    public static int Records;

    /// <summary>What the reader of Windows needs for the file: the records alone, with their XML, and going to the beginning of every part (cheap only while Windows does not walk there).</summary>
    public static string Cost(string path)
    {
        var said = new StringBuilder();
        for (int how = 0; how < 2; how++)
        {
            Stopwatch clock = Stopwatch.StartNew(); int records = 0;
            using (var reader = new EventLogReader(path, PathType.FilePath))
                for (EventRecord record; (record = reader.ReadEvent()) != null; records++)
                    using (record) if (how > 0) record.ToXml();
            Records = records;
            said.AppendFormat("{0} {1:0.0} s", how == 0 ? records + " înregistrări: numai citite" : ", cu XML", clock.Elapsed.TotalSeconds);
        }
        Stopwatch seeks = Stopwatch.StartNew(); int parts = 0;
        using (var reader = new EventLogReader(new EventLogQuery(path, PathType.FilePath)))
            for (long first = 0; first < Records && seeks.Elapsed.TotalSeconds < 20; first += 1000, parts++)
            {
                reader.Seek(System.IO.SeekOrigin.Begin, first);
                using (reader.ReadEvent()) { }
            }
        return said.AppendFormat(", {0} poziționări {1:0.00} s", parts, seeks.Elapsed.TotalSeconds).ToString();
    }

    /// <summary>
    /// The file read the way the import reads it (PartedLog, EventDescriptions): parts of 1,000 records taken in turn by the readers, every record with its XML and its description;
    /// once Windows has none for a kind of event, the next events of that kind do not ask again. A measurement that reaches the time limit stops there and says how far it came.
    /// </summary>
    public static string Readers(string path, int count, int seconds)
    {
        const int Part = 1000;
        var none = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        int parts = (Records + Part - 1) / Part, next = -1, read = 0, asked = 0, described = 0;
        Exception wrong = null;
        Stopwatch clock = Stopwatch.StartNew();
        var readers = new System.Threading.Thread[count];
        for (int t = 0; t < count; t++)
        {
            readers[t] = new System.Threading.Thread(delegate()
            {
                try
                {
                    long at = 0;
                    using (var reader = new EventLogReader(new EventLogQuery(path, PathType.FilePath)))
                        for (int part; clock.Elapsed.TotalSeconds < seconds && (part = System.Threading.Interlocked.Increment(ref next)) < parts; )
                        {
                            EventRecord record;
                            long first = (long)part * Part;
                            if (first != at) { reader.Seek(System.IO.SeekOrigin.Begin, first - 1); using (record = reader.ReadEvent()) record.ToXml(); }    // the record in front of the part
                            at = first + Part;
                            for (int here = 0; here < Part && (record = reader.ReadEvent()) != null; here++)
                                using (record)
                                {
                                    record.ToXml();
                                    System.Threading.Interlocked.Increment(ref read);
                                    string kind = record.ProviderName + "|" + record.Id + "|" + record.Version + "|" + record.Qualifiers, text = null;
                                    if (none.ContainsKey(kind)) continue;
                                    System.Threading.Interlocked.Increment(ref asked);
                                    try { text = record.FormatDescription(); } catch (EventLogNotFoundException) { } catch (EventLogProviderDisabledException) { }
                                    if (text == null) none[kind] = true; else System.Threading.Interlocked.Increment(ref described);
                                }
                        }
                }
                catch (Exception e) { wrong = e; }
            });
            readers[t].Start();
        }
        foreach (var reader in readers) reader.Join();
        double time = clock.Elapsed.TotalSeconds;
        return string.Format("{0} {1}: {2:0.0} s, {3} înregistrări{4}, {5:0} pe secundă, {6} cu descriere, {7} întrebări puse{8}", count, count == 1 ? "cititor" : "cititori", time, read,
            read < Records && wrong == null ? " din " + Records + " (oprit la limita de timp)" : "", read / Math.Max(time, 0.001), described, asked, wrong == null ? "" : ", EROARE: " + wrong.Message);
    }
}
'@

$AE = [Windows.Automation.AutomationElement]
$Type = [Windows.Automation.ControlType]
$Below = [Windows.Automation.TreeScope]::Descendants
$script:App = $null
$script:Problems = New-Object Collections.ArrayList
$script:Shots = 0

# ---- windows and elements -----------------------------------------------------------------------------------------------------------

function Get-AppWindows { if ($null -eq $script:App -or $script:App.HasExited) { return @() }; return @([LaDesk]::Windows($script:App.Id)) }

function Wait-Window([string] $Title, [int] $Seconds = 60) {
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        $w = Get-AppWindows | Where-Object { $_.Title -like $Title } | Select-Object -First 1
        if ($w) { return $w }
        if ($script:App.HasExited) { throw "aplicația s-a închis singură (cod $($script:App.ExitCode)) înainte de fereastra '$Title'" }
        Start-Sleep -Milliseconds 300
    }
    throw "fereastra '$Title' nu a apărut în $Seconds s; ferestre deschise: $((Get-AppWindows | ForEach-Object { "[$($_.Class)] $($_.Title)" }) -join ' | ')"
}

# 'LogAnalyzer DFIR · <the module>'; the sign-in window has a hyphen there and the splash window its own title.
function Wait-Main([int] $Seconds = 120) {
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        $w = Get-AppWindows | Where-Object { $_.Title -like 'LogAnalyzer DFIR ·*' -and $_.Bounds.Width -ge 900 } | Select-Object -First 1
        if ($w) { return $w }
        if ($script:App.HasExited) { throw "aplicația s-a închis singură (cod $($script:App.ExitCode)) înainte de fereastra principală" }
        Start-Sleep -Milliseconds 300
    }
    throw "fereastra principală nu a apărut în $Seconds s; ferestre deschise: $((Get-AppWindows | ForEach-Object { "[$($_.Class)] $($_.Title)" }) -join ' | ')"
}

function Wait-NoWindow([string] $Title, [int] $Seconds = 30) {
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        if (-not (Get-AppWindows | Where-Object { $_.Title -like $Title })) { return $true }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

function Get-Root($Window) { return $AE::FromHandle($Window.Handle) }

function New-Condition([string] $Name, $ControlType) {
    $byName = New-Object Windows.Automation.PropertyCondition($AE::NameProperty, $Name)
    if ($null -eq $ControlType) { return $byName }
    return New-Object Windows.Automation.AndCondition($byName, (New-Object Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $ControlType)))
}

function Find-Element($Window, [string] $Name, $ControlType = $null, [int] $Seconds = 15, [switch] $Optional) {
    $until = (Get-Date).AddSeconds($Seconds)
    do {
        try { $e = (Get-Root $Window).FindFirst($Below, (New-Condition $Name $ControlType)); if ($e) { return $e } } catch [Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $until)
    if ($Optional) { return $null }
    throw "elementul '$Name' nu a fost găsit în fereastra '$($Window.Title)'"
}

function Get-Texts($Window, [int] $Max = 400) {
    if ($Window.Class -eq '#32770') { return @([LaDesk]::Children($Window.Handle) | Where-Object { $_.Class -eq 'Static' -and $_.Title } | ForEach-Object { $_.Title -replace '\s+', ' ' }) }
    $found = (Get-Root $Window).FindAll($Below, (New-Object Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $Type::Text)))
    $texts = New-Object Collections.ArrayList
    foreach ($e in $found) {
        try { if (-not $e.Current.IsOffscreen -and $e.Current.Name) { [void]$texts.Add(($e.Current.Name -replace '\s+', ' ')) } } catch { }
        if ($texts.Count -ge $Max) { break }
    }
    return @($texts)
}

# Whether this desktop takes the mouse, seen on a window of this script: otherwise the application would be blamed for a button that never got the click.
function Test-Mouse {
    Add-Type -AssemblyName System.Windows.Forms
    $form = New-Object Windows.Forms.Form -Property @{ Text = 'Proba mausului'; TopMost = $true; StartPosition = 'Manual'; Left = 300; Top = 300; Width = 400; Height = 300 }
    $form.Tag = $false
    $form.Add_MouseDown({ $this.Tag = $true })
    try {
        $form.Show(); $form.Activate()
        for ($i = 0; $i -lt 5 -and -not $form.Tag; $i++) {
            for ($j = 0; $j -lt 10; $j++) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 30 }
            [LaDesk]::Click(500, 480)
            for ($j = 0; $j -lt 10; $j++) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 30 }
        }
        if (-not $form.Tag) {
            Write-Host "  mausul nu ajunge la ferestre: $([LaDesk]::Under(500, 480))"
            [LaDesk]::OnScreen() | ForEach-Object { Write-Host "    | $_" }
        }
        return [bool]$form.Tag
    } finally { $form.Close(); $form.Dispose() }
}

# A page of the Windows setup ('Microsoft account') lies over the whole desktop of the Windows 11 machines of GitHub, whose first sign-in nobody has finished. It is closed only there.
function Close-SetupPage {
    if ($env:GITHUB_ACTIONS -ne 'true') { return $false }
    foreach ($name in 'WWAHost', 'explorer') {       # Windows starts the second one again by itself, without its half of the page
        if (-not ([LaDesk]::OnScreen() | Where-Object { $_ -like 'WWAHost (*' -or $_ -like '*`[Shell_OOBEProxy`]*' })) { break }
        Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force
        Write-Host "  pagina de pregătire a Windows acoperă ecranul: $name oprit"
        Start-Sleep -Seconds 5
    }
    return $true
}

function Invoke-Click($Element) {
    try { $Element.SetFocus() } catch { }
    Start-Sleep -Milliseconds 120
    $r = $Element.Current.BoundingRectangle
    if ($r.IsEmpty -or $r.Width -lt 1) { throw "'$($Element.Current.Name)' nu este pe ecran" }
    if (-not $Element.Current.IsEnabled) { throw "'$($Element.Current.Name)' este dezactivat" }
    if ($script:Mouse) { [LaDesk]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) }
    else {
        $way = $null
        if ($Element.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$way)) { $way.Invoke() }
        elseif ($Element.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$way)) { $way.Select() }
        elseif ($Element.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$way)) { $way.Toggle() }
        else { throw "'$($Element.Current.Name)' nu se poate apăsa fără maus" }
    }
    Start-Sleep -Milliseconds 200
}

function Set-Value($Element, [string] $Value) { $Element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Value) }
# Picks an item of a drop-down list by its text.
function Set-Choice($Window, [string] $Name, [string] $Item) {
    $combo = Find-Element $Window $Name $Type::ComboBox
    $list = $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $list.Expand(); Start-Sleep -Milliseconds 300
    $choice = $combo.FindFirst($Below, (New-Condition $Item $Type::ListItem))
    if (-not $choice) { $list.Collapse(); throw "lista '$Name' nu are alegerea '$Item'" }
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 150
    $list.Collapse()
}
function Get-Value($Element) { return $Element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }

# ---- report -------------------------------------------------------------------------------------------------------------------------

function Save-Picture($Window, [string] $Name) {
    if ($null -eq $Window) { return }
    $script:Shots++
    $file = Join-Path $OutputDirectory ('{0:00}-{1}.png' -f $script:Shots, ($Name -replace '[^\w\-]+', '-'))
    try {
        $bitmap = [LaDesk]::Picture($Window.Handle)
        try {
            $bitmap.Save($file, [Drawing.Imaging.ImageFormat]::Png)
            if ($env:E2E_PRINT_PICTURES -eq 'true') { Write-Picture $bitmap ([IO.Path]::GetFileNameWithoutExtension($file)) }
            if ($env:E2E_PRINT_FULL -and $Name -match $env:E2E_PRINT_FULL) { Write-Report $file }
        } finally { $bitmap.Dispose() }
    } catch { Write-Host "  (imaginea $Name nu a putut fi făcută: $($_.Exception.Message))" }
}

# The pictures are also an artifact; printing them (a small JPEG as text) is only for a place that can read the log and not the artifact.
function Write-Picture($Bitmap, [string] $Name) {
    $width = [Math]::Min(1200, $Bitmap.Width)
    $small = New-Object Drawing.Bitmap($Bitmap, $width, [int]($Bitmap.Height * $width / $Bitmap.Width))
    $stream = New-Object IO.MemoryStream
    try {
        $codec = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
        $options = New-Object Drawing.Imaging.EncoderParameters(1)
        $options.Param[0] = New-Object Drawing.Imaging.EncoderParameter([Drawing.Imaging.Encoder]::Quality, [long]55)
        $small.Save($stream, $codec, $options)
        $text = [Convert]::ToBase64String($stream.ToArray())
        for ($i = 0; $i -lt $text.Length; $i += 3000) { Write-Host ('PIC|{0}|{1}' -f $Name, $text.Substring($i, [Math]::Min(3000, $text.Length - $i))) }
    } finally { $small.Dispose(); $stream.Dispose() }
}

function Write-Report([string] $Path) {
    if ((Split-Path $Path) -ne $OutputDirectory) {
        try { Copy-Item -LiteralPath $Path -Destination $OutputDirectory } catch { Add-Problem "$(Split-Path $Path -Leaf) nu a ajuns în artefact: $($_.Exception.Message)" }
    }
    if ($env:E2E_PRINT_PICTURES -ne 'true') { return }
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($Path))
    for ($i = 0; $i -lt $text.Length; $i += 3000) { Write-Host ('FILE|{0}|{1}' -f [IO.Path]::GetFileName($Path), $text.Substring($i, [Math]::Min(3000, $text.Length - $i))) }
}

function Add-Problem([string] $Text) { [void]$script:Problems.Add($Text); Write-Host "::error::$Text" }

function Step([string] $Name, [scriptblock] $Body) {
    Write-Host "::group::$Name"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $ok = $false
    try { Open-IdleLock; $script:StepStarted = Get-Date; & $Body; $ok = $true }
    catch {
        Add-Problem "$Name`: $($_.Exception.Message)"
        Write-Host $_.ScriptStackTrace
        foreach ($w in Get-AppWindows) {
            Write-Host "  fereastră: [$($w.Class)] '$($w.Title)' $($w.Bounds)"
            Save-Picture $w "esec-$Name"
            try { Get-Texts $w 60 | ForEach-Object { Write-Host "    | $_" } } catch { }
        }
        # a window left open over the main one would stop the later steps too
        foreach ($w in @(Get-AppWindows | Where-Object { $_.Title -notlike 'LogAnalyzer DFIR*' })) { [LaDesk]::Close($w.Handle); Start-Sleep -Milliseconds 400 }
    }
    Write-Host '::endgroup::'
    Write-Host ('{0} {1} ({2:0.0} s)' -f $(if ($ok) { 'OK    ' } else { 'EȘEC  ' }), $Name, $clock.Elapsed.TotalSeconds)
    return $ok
}

# The window of a locked session; nothing while the session is open.
function Get-LockWindow {
    foreach ($w in @(Get-AppWindows | Where-Object { $_.Title -like '*autentificare*' })) { if ((Get-Texts $w 40) -contains 'Sesiune blocată') { return $w } }
}

function Send-Password($Lock, [string] $Word) {
    Set-Value (Find-Element $Lock 'Parolă' $Type::Edit) $Word
    Invoke-Click (Find-Element $Lock 'Deblochează' $Type::Button)
}

function Open-Session($Lock) {
    Send-Password $Lock $password
    if (-not (Wait-NoWindow '*autentificare*' 20)) { throw "sesiunea nu s-a deblocat: $(Get-IdText $Lock 'StatusText')" }
}

# After ten minutes without the mouse or the keyboard the session locks. What UI Automation presses is nobody at the station, so without a mouse this happens in the middle of the run.
function Open-IdleLock {
    $lock = Get-LockWindow
    if (-not $lock) { return }
    Write-Host "  sesiunea era blocată: $(Get-IdText $lock 'IntroText')"
    if ($script:Mouse -and $script:StepStarted -and ((Get-Date) - $script:StepStarted).TotalMinutes -lt 10) { Add-Problem 'sesiunea s-a blocat, deși mausul a fost folosit în ultimele zece minute' }
    Open-Session $lock
}

function Wait-Dialog([int] $Seconds, [string] $What) {
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        $d = Get-AppWindows | Where-Object { $_.Class -eq '#32770' } | Select-Object -First 1
        if ($d) { Start-Sleep -Milliseconds 500; return $d }
        Start-Sleep -Milliseconds 300
    }
    throw "fereastra '$What' nu a apărut în $Seconds s"
}

# Answers the folder dialog of Windows: with a typed path the first OK goes into the folder and the next one takes it, so OK is pressed until the dialog is gone.
function Submit-FolderDialog($Dialog, [int] $Seconds, [string] $What) {
    $until = (Get-Date).AddSeconds($Seconds)
    do {
        [LaDesk]::Accept($Dialog.Handle)
        Start-Sleep -Milliseconds 1500
        if (-not (Get-AppWindows | Where-Object { $_.Handle -eq $Dialog.Handle })) { return }
    } while ((Get-Date) -lt $until)
    Save-Picture $Dialog 'dialog-deschis'
    throw "fereastra '$What' nu s-a închis în $Seconds s"
}

# Answers a message box with its first button.
function Close-Message($Window) {
    $button = [LaDesk]::Children($Window.Handle) | Where-Object { $_.Class -eq 'Button' } | Select-Object -First 1
    if (-not $button) { Write-Host "  mesajul '$($Window.Title)' nu are niciun buton"; return }
    if ($script:Mouse) { [LaDesk]::Click([int]($button.Bounds.X + $button.Bounds.Width / 2), [int]($button.Bounds.Y + $button.Bounds.Height / 2)) } else { [LaDesk]::Press($button.Handle) }
    Start-Sleep -Milliseconds 500
}

# A message box the step did not ask for: its text is a finding; it is closed so that the run can go on.
function Assert-NoMessage([string] $Where) {
    foreach ($w in @(Get-AppWindows | Where-Object { $_.Class -eq '#32770' })) {
        $text = (Get-Texts $w 10) -join ' '
        Save-Picture $w "mesaj-$Where"
        Add-Problem "mesaj neașteptat ($Where): [$($w.Title)] $text"
        Close-Message $w
    }
}

# What must never be read on a screen: names of types, exceptions, unresolved bindings.
$Leak = 'System\.[A-Z]\w+\.|NullReference|InvalidOperation|Exception\b|\{Binding|\bNaN\b|LogAnalyzer\.(?!(Standalone|Retea|Internet)\b)\w+\.\w+'
# The text of an event or of a script found on the station may hold such words: it is evidence, not a text of the application.
$Evidence = 'HostApplication|Host Version|EncodedCommand|powershell|PowerShell|CommandLine|Volume correlation Id|Windows (?:Defender )?Firewall exception list|Exception code: 0x'

function Read-Page([string] $Name, $Main) {
    $texts = Get-Texts $Main
    Write-Host "  $Name`: $($texts.Count) texte pe ecran"
    $bad = @($texts | ForEach-Object {
            if ($_ -match '\{Binding' -or ($_ -notmatch $Evidence -and $_ -match $Leak)) { "'$($Matches[0])' în: $($_.Substring(0, [Math]::Min(200, $_.Length)))" }
        } | Select-Object -Unique)
    foreach ($t in $bad | Select-Object -First 5) { Add-Problem "pagina '$Name' arată un text intern: $t" }
    if ($bad.Count -gt 5) { Add-Problem "pagina '$Name': încă $($bad.Count - 5) texte interne" }
    return $texts
}

# How many findings a machine nobody attacked may show. Twelve measurements on 2026-12-24 (three runs): critical always 0; high 12-13 on Windows Server and
# 7 on Windows 11; medium 25-52; 87-114 in all (247 on 2026-12-22, before one fact was told once). The titles of the high ones, read in
# two reports, describe how GitHub makes and runs its image (whole disks excluded from the antivirus, logs cleared, automatic logon with the password in clear,
# its agent started from a writable folder), so the limits do not count false findings: they stop the noise from growing unnoticed. Raise one only after reading the findings that are new.
function Get-FindingLimits([bool] $Desktop) {
    return [ordered]@{ 'critice' = 0; 'ridicate' = $(if ($Desktop) { 9 } else { 15 }); 'medii' = 60; 'în total' = 130 }
}

function Assert-FindingCount([string[]] $Texts, [bool] $Desktop) {
    $n = '(\d[\d.]*) (?:de )?'
    $line = $Texts | Where-Object { $_ -match "^${n}constat(?:are|ări): ${n}critic[ăe], ${n}ridicat[ăe], ${n}medi[ei]" } | Select-Object -First 1
    if (-not $line) { Add-Problem 'investigația nu spune câte constatări are, pe gravități'; return }
    [void]($line -match "^${n}constat(?:are|ări): ${n}critic[ăe], ${n}ridicat[ăe], ${n}medi[ei]")
    $found = @{ 'în total' = $Matches[1]; 'critice' = $Matches[2]; 'ridicate' = $Matches[3]; 'medii' = $Matches[4] }
    $limits = Get-FindingLimits $Desktop
    foreach ($kind in $limits.Keys) {
        $count = [int]($found[$kind] -replace '\.')
        Write-Host "  constatări $kind`: $count (limita $($limits[$kind]))"
        if ($count -gt $limits[$kind]) { Add-Problem "prea multe constatări pe o stație pe care nu a atacat-o nimeni: $count $kind, limita este $($limits[$kind])" }
    }
}

function Start-App {
    $script:App = Start-Process -FilePath $Exe -PassThru
    $null = $script:App.Handle      # keeps the handle, so the exit code can be read later
    Write-Host "  pornit: PID $($script:App.Id)"
}

function Wait-Idle($Window, [scriptblock] $Done, [int] $Minutes, [string] $What) {
    $until = (Get-Date).AddMinutes($Minutes); $frozen = 0.0; $longest = 0.0; $last = ''
    while ((Get-Date) -lt $until) {
        if ($script:App.HasExited) { throw "aplicația s-a închis (cod $($script:App.ExitCode)) în timpul: $What" }
        $c = [Diagnostics.Stopwatch]::StartNew()
        while (-not [LaDesk]::Responds($Window.Handle, 1000) -and $c.Elapsed.TotalMinutes -lt $Minutes) { }
        if ($c.Elapsed.TotalSeconds -gt 1) { $frozen += $c.Elapsed.TotalSeconds; $longest = [Math]::Max($longest, $c.Elapsed.TotalSeconds) }
        $state = & $Done
        if ($state -is [string]) { if ($state -and $state -ne $last) { $last = $state; Write-Host "  $((Get-Date).ToString('HH:mm:ss')) $($state.Substring(0, [Math]::Min(300, $state.Length)))" } }
        elseif ($state) { Write-Host ('  fereastra nu a răspuns {0:0.0} s în total, cel mai mult {1:0.0} s la rând' -f $frozen, $longest); if ($longest -gt 10) { Add-Problem "$What`: fereastra a înghețat $([int]$longest) s la rând" }; return }
        Start-Sleep -Milliseconds 700
    }
    throw "$What nu s-a terminat în $Minutes minute; ultima stare: $last"
}

# The scope of the case: every field of it is the operator's, nothing is filled in by the application except the name of the station.
function Complete-Scope($Dialog) {
    Set-Value (Find-Element $Dialog 'Scopul cazului' $Type::Edit) 'Probă automată a produsului pe un Windows curat'
    Set-Value (Find-Element $Dialog 'Aprobator' $Type::Edit) 'Probă Automată'
    # the dates in the form every culture reads
    Set-Value (Find-Element $Dialog 'Perioada de la') (Get-Date).ToUniversalTime().AddDays(-90).ToString('yyyy-MM-dd')
    Set-Value (Find-Element $Dialog 'Perioada până la') (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
    Set-Choice $Dialog 'Motivul' 'Control'
    Set-Choice $Dialog 'Categoria sistemului' 'Calculator izolat, fără rețea'
    Set-Choice $Dialog 'Nivel de clasificare' 'Neclasificat'
    Save-Picture $Dialog 'scopul-cazului'
    Invoke-Click (Find-Element $Dialog 'Confirmă scopul' $Type::Button); Start-Sleep -Seconds 1
    if (Get-AppWindows | Where-Object { $_.Title -eq 'Scopul cazului stației' }) { throw "scopul nu a fost acceptat: $((Get-Texts $Dialog | Where-Object { $_ -like 'Câmpuri*' }) -join ' ')" }
}

# Opens every page once and says which one is empty, slow, or shows something it must not.
# A turn of the mouse wheel, down and up, over the text fields and the lists of a page and over a few points of it. One turn over a text field closed the whole program
# in a build whose pages were all opened here, but never scrolled (testers T16 and T17, 23.12.2026).
function Invoke-Wheel($Main, [string] $Where) {
    if (-not $script:Mouse) { return 0 }
    [LaDesk]::Front($Main.Handle)
    $b = $Main.Bounds
    $points = New-Object Collections.ArrayList
    foreach ($kind in $Type::Edit, $Type::ComboBox) {
        $found = (Get-Root $Main).FindAll($Below, (New-Object Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $kind)))
        foreach ($e in $found) {
            try {
                $r = $e.Current.BoundingRectangle
                if ($e.Current.IsOffscreen -or $r.IsEmpty -or $points.Count -ge 24) { continue }
                [void]$points.Add([pscustomobject]@{ X = [int]($r.X + $r.Width / 2); Y = [int]($r.Y + $r.Height / 2); What = "$($kind.ProgrammaticName -replace '^ControlType\.', '') '$($e.Current.Name)'" })
            } catch { }
        }
    }
    $fields = $points.Count
    foreach ($at in @(0.35, 0.4), @(0.75, 0.4), @(0.35, 0.8), @(0.75, 0.8)) {
        [void]$points.Add([pscustomobject]@{ X = [int]($b.X + $b.Width * $at[0]); Y = [int]($b.Y + $b.Height * $at[1]); What = 'pagina' })
    }
    foreach ($p in $points) {
        foreach ($delta in -120, 120) {
            [LaDesk]::Wheel($p.X, $p.Y, $delta)
            if (-not [LaDesk]::Responds($Main.Handle, 5000) -or $script:App.HasExited) {
                Start-Sleep -Milliseconds 1500
                if ($script:App.HasExited) { throw "aplicația s-a închis la o rotire a mausului peste $($p.What) (cod $($script:App.ExitCode))" }
                Add-Problem "pagina '$Where': fereastra nu răspunde după o rotire a mausului peste $($p.What)"
            }
        }
    }
    return $fields
}

function Visit-Pages($Main, [string] $Prefix) {
    $radio = New-Object Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $Type::RadioButton)
    $names = @((Get-Root $Main).FindAll($Below, $radio) | Where-Object { $_.Current.BoundingRectangle.X -lt ($Main.Bounds.X + 260) -and $_.Current.Name -notmatch '^Limbaj' } |
        ForEach-Object { [pscustomobject]@{ Name = $_.Current.Name; Enabled = $_.Current.IsEnabled } })
    Write-Host "  $($names.Count) intrări în meniu: $(($names | ForEach-Object { $_.Name + $(if (-not $_.Enabled) { ' (indisponibilă)' }) }) -join '; ')"
    if ($names.Count -lt 12) { Add-Problem "meniul are numai $($names.Count) pagini" }
    $seen = @{}; $turned = 0
    foreach ($page in $names) {
        if ($seen[$page.Name] -or -not $page.Enabled) { continue }
        $seen[$page.Name] = $true
        try {
            Invoke-Click (Find-Element $Main $page.Name $Type::RadioButton)
            Start-Sleep -Milliseconds 1200
            $hung = [Diagnostics.Stopwatch]::StartNew()
            while (-not [LaDesk]::Responds($Main.Handle, 1000) -and $hung.Elapsed.TotalSeconds -lt 60) { }
            if ($hung.Elapsed.TotalSeconds -gt 3) { Add-Problem ('pagina {0} blochează fereastra {1:0} s la deschidere' -f $page.Name, $hung.Elapsed.TotalSeconds) }
            Assert-NoMessage $page.Name
            $texts = @(Read-Page $page.Name $Main)
            if ($texts.Count -lt 8) { Add-Problem "pagina '$($page.Name)' este aproape goală ($($texts.Count) texte)" }
            Save-Picture $Main "$Prefix-$($page.Name)"
            $turned += Invoke-Wheel $Main $page.Name
        } catch { Add-Problem "pagina '$($page.Name)': $($_.Exception.Message)" }
        if ($script:App.HasExited) { throw "aplicația s-a închis la pagina '$($page.Name)'" }
    }
    Write-Host "  rotița mausului: $turned câmpuri și liste, pe $($seen.Count) pagini"
    if ($script:Mouse -and $turned -lt 10) { Add-Problem "rotița mausului a fost încercată numai peste $turned câmpuri" }   # the search field alone stands on every page
}

function Open-Expander($Window, [string] $Name) {
    $pattern = (Find-Element $Window $Name).GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($pattern.Current.ExpandCollapseState -ne 'Expanded') { $pattern.Expand(); Start-Sleep -Milliseconds 600 }
}

function Set-Expert($Main, [bool] $On) {
    Invoke-Click (Find-Element $Main $(if ($On) { 'Limbaj expert' } else { 'Limbaj simplu' }) $Type::RadioButton); Start-Sleep -Milliseconds 600
    if ($On) { Open-Expander $Main 'Avansat: toate paginile aplicației' }
}

# A log with many events, written through Windows and exported to a file; the readers are timed while its source is registered (Windows has the descriptions) and after its
# removal (it has none). A second file, four times as large, is for the import that is stopped on the way: the first one is read too quickly for that.
# The log and its source are gone when this returns, also after an error; at most 6 x 25 s + 30 s of measuring, so that the whole step stays under 6 minutes.
function New-LargeLog([string] $Path, [int] $Events, [string] $Larger) {
    $log = 'LogAnalyzerProba'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    New-EventLog -LogName $log -Source $log
    try {
        & "$env:SystemRoot\System32\wevtutil.exe" sl $log /ms:1073741824      # through the service: a size written in the registry counts only later, and the log would keep its last megabyte
        if ($LASTEXITCODE -ne 0) { throw "mărimea jurnalului nu s-a putut schimba (cod $LASTEXITCODE)" }
        [LaLog]::Fill($log, $Events, 4)
        & "$env:SystemRoot\System32\wevtutil.exe" epl $log $Path /ow:true
        if ($LASTEXITCODE -ne 0) { throw "wevtutil s-a oprit cu codul $LASTEXITCODE" }
        Write-Host ('  LARGE-LOG {0} evenimente, {1:0} MB, scris în {2:0} s, {3} procesoare' -f $Events, ((Get-Item -LiteralPath $Path).Length / 1MB), $clock.Elapsed.TotalSeconds, [Environment]::ProcessorCount)
        Write-Host "  LARGE-LOG $([LaLog]::Cost($Path))"
        Measure-Readers $Path 'sursă înregistrată'
        [LaLog]::Fill($log, 3 * $Events, 4)
        & "$env:SystemRoot\System32\wevtutil.exe" epl $log $Larger /ow:true
        if ($LASTEXITCODE -ne 0) { throw "wevtutil s-a oprit cu codul $LASTEXITCODE" }
    } finally { Remove-EventLog -LogName $log }
    Measure-Readers $Path 'sursă ștearsă'
}

# Gives the log to the application and answers when its import begins. The buttons under the menu are only on the pages of the events (an import that ended has opened another
# page), and they wait hidden while the long list of pages is open.
function Open-LargeLog($Main, [string] $Path) {
    Set-Expert $Main $true
    Invoke-Click (Find-Element $Main 'Jurnale Windows (EVTX)' $Type::RadioButton)
    (Find-Element $Main 'Avansat: toate paginile aplicației').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Start-Sleep -Seconds 1
    Invoke-Click (Find-Element $Main 'Încarcă jurnale Windows' $Type::Button)
    $pick = Wait-Dialog 20 'alegerea jurnalelor'
    if (-not [LaDesk]::Type($pick.Handle, $Path)) { Save-Picture $pick 'alege-jurnalul'; throw 'fereastra de alegere a fișierelor nu are o casetă de text' }
    [LaDesk]::Accept($pick.Handle)
    # a case is open here: the program asks whether the pages may show the file instead of it ("Da" is the first button)
    foreach ($i in 1..15) {
        $ask = Get-AppWindows | Where-Object { $_.Title -eq 'Încărcarea fișierelor' } | Select-Object -First 1
        if ($ask) { Write-Host "  întrebare: $((Get-Texts $ask 10) -join ' ')"; Close-Message $ask; break }
        Start-Sleep -Milliseconds 200
    }
}

# Waits until the import is over; answers how many seconds it took.
function Wait-LargeLog($Main, [int] $Minutes, [string] $What) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Wait-Idle $Main {
        Assert-NoMessage $What
        if ($clock.Elapsed.TotalSeconds -lt 3) { return 'se importă' }
        $busy = (Get-Root $Main).FindFirst($Below, (New-Condition 'Încărcare și analiză probe' $Type::Text))
        return (-not $busy -or $busy.Current.IsOffscreen)
    } $Minutes $What
    return $clock.Elapsed.TotalSeconds
}

# An import stopped on the way: what was read stays, and the page says that the rest is missing.
function Stop-LargeLog($Main, [string] $Path) {
    Open-LargeLog $Main $Path
    $clock = [Diagnostics.Stopwatch]::StartNew(); $stop = $null
    $button = New-Condition 'Oprește importul' $Type::Button
    while ($clock.Elapsed.TotalSeconds -lt 60) {
        $stop = (Get-Root $Main).FindFirst($Below, $button)
        if ($stop -and $stop.Current.IsEnabled -and -not $stop.Current.IsOffscreen) { break }
        $stop = $null; Start-Sleep -Milliseconds 100
    }
    if (-not $stop) { Add-Problem 'jurnalul mare: butonul „Oprește importul” nu a apărut'; [void](Wait-LargeLog $Main 10 'importul care nu s-a putut opri'); return }
    Start-Sleep -Seconds 2      # a part of the records is read by now
    try { Invoke-Click $stop } catch { Add-Problem ('jurnalul mare: „Oprește importul” nu a putut fi apăsat: {0}' -f $_.Exception.Message) }
    $took = Wait-LargeLog $Main 10 'oprirea importului'
    $said = Get-Texts $Main | Where-Object { $_ -like '*Importul a fost oprit de operator*' } | Select-Object -First 1
    Save-Picture $Main 'jurnal-mare-oprit'
    Write-Host ('  LARGE-LOG import oprit, gata în {0:0.0} s: {1}' -f $took, $said)
    if (-not $said) { Add-Problem 'jurnalul mare: după „Oprește importul” pagina nu spune că importul a fost oprit' }
}

function Measure-Readers([string] $Path, [string] $Source) {
    foreach ($count in 1, 2, 4) {
        $said = [LaLog]::Readers($Path, $count, 25)
        Write-Host "  LARGE-LOG $Source, $said"
        if ($said -like '*EROARE*') { Add-Problem "jurnalul mare, $Source, $said" }
    }
}

# The text of an element found by its AutomationId (a text block has its text as its name).
function Get-IdText($Window, [string] $Id) {
    $e = (Get-Root $Window).FindFirst($Below, (New-Object Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $Id)))
    if ($e) { return $e.Current.Name }      # also when the page is scrolled past it; an empty text is an empty name
    return ''
}

# Every non-conformity gets a measure, a responsible person and a deadline, the way an inspector does it: the report is refused without them.
function Complete-Measures($Main) {
    $before = Get-IdText $Main 'MeasuresMissingText'
    if (-not $before) { Write-Host '  nicio măsură de completat'; return }
    Write-Host "  $before"
    Invoke-Click (Find-Element $Main 'Raportul controlului (PDF)' $Type::Button); Start-Sleep -Seconds 2
    Write-Host "  raportul cerut fără măsuri: $((Get-Texts $Main 200 | Where-Object { $_ -like 'Raportul nu poate fi făcut încă*' } | Select-Object -First 1))"
    foreach ($button in 'Completează măsurile propuse', 'Acceptă propunerile') {
        Invoke-Click (Find-Element $Main $button $Type::Button); Start-Sleep -Milliseconds 800
        Write-Host "  $button`: $(Get-IdText $Main 'MeasuresStatusText')"
        Assert-NoMessage $button
    }
    Set-Value (Find-Element $Main 'Responsabil pentru mai multe rânduri' $Type::Edit) 'Probă Automată'
    Invoke-Click (Find-Element $Main '30 de zile' $Type::Button); Start-Sleep -Milliseconds 300
    Write-Host "  termen: $(Get-Value (Find-Element $Main 'Termen pentru mai multe rânduri' $Type::Edit))"
    Invoke-Click (Find-Element $Main 'Aplică la rândurile necompletate' $Type::Button); Start-Sleep -Milliseconds 800
    Write-Host "  aplicat: $(Get-IdText $Main 'MeasuresStatusText')"
    Save-Picture $Main 'control-masuri'
    $left = Get-IdText $Main 'MeasuresMissingText'
    if ($left) { throw "măsurile nu sunt complete după cei patru pași: $left" }
}

function Get-NewFiles([datetime] $Since, [string] $Filter) {
    $roots = @([Environment]::GetFolderPath('MyDocuments'), "$env:ProgramData\LogAnalyzer", "$env:LOCALAPPDATA\LogAnalyzer", "$env:APPDATA\LogAnalyzer", $OutputDirectory) | Where-Object { Test-Path -LiteralPath $_ }
    return @($roots | ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File -Filter $Filter -ErrorAction SilentlyContinue } | Where-Object { $_.LastWriteTime -ge $Since })
}

# ---- the run ------------------------------------------------------------------------------------------------------------------------

Write-Host "Ecran: $([LaDesk]::Screen); $([LaDesk]::Enlarge(1920, 1080)); acum $([LaDesk]::Screen)"
$script:Mouse = Test-Mouse
if (-not $script:Mouse -and (Close-SetupPage)) { $script:Mouse = Test-Mouse }
Write-Host "Windows: $((Get-CimInstance Win32_OperatingSystem).Caption), build $([Environment]::OSVersion.Version.Build), $env:PROCESSOR_ARCHITECTURE; maus: $(if ($script:Mouse) { 'da' } else { 'NU: butoanele se apasă prin UI Automation, rotița nu se încearcă' })"
$account = 'admin.proba'
$password = 'Proba-' + [guid]::NewGuid().ToString('N').Substring(0, 16) + '!'
$runStarted = Get-Date

$activated = Step 'Prima pornire și activarea licenței' {
    Start-App
    $w = Wait-Window '*activarea licen*' 120
    Start-Sleep -Milliseconds 800
    Save-Picture $w 'activare'
    $hardwareId = Get-Value (Find-Element $w 'Hardware ID' $Type::Edit)
    if ($hardwareId -notmatch '^[0-9A-F]{16}$') { throw "Hardware ID neașteptat: '$hardwareId'" }
    $licences = @{}
    foreach ($m in 'insula', 'arhipelag', 'continent') {
        $file = Join-Path $env:TEMP "e2e-$m.lic"
        $lines = & $KeyGen license-sign $PrivateKey --hardware-id $hardwareId --expires (Get-Date).ToUniversalTime().AddDays(30).ToString('yyyy-MM-dd') --module $m --holder 'Probă automată' --out $file
        if ($LASTEXITCODE -ne 0) { throw "KeyGen nu a semnat licența: $($lines -join ' ')" }
        $licences[$m] = [IO.File]::ReadAllText($file).Trim(); Remove-Item -LiteralPath $file
    }
    $box = Find-Element $w 'Licența' $Type::Edit
    $verify = Find-Element $w 'Verifică și activează' $Type::Button
    foreach ($wrong in @($licences.Keys | Where-Object { $_ -ne $Module })) {
        Set-Value $box $licences[$wrong]; Invoke-Click $verify; Start-Sleep -Milliseconds 700
        if (-not (Get-AppWindows | Where-Object { $_.Title -like '*activarea licen*' })) { throw "a fost acceptată o licență pentru modulul '$wrong'" }
    }
    $refusal = Get-Texts $w | Where-Object { $_ -like 'Licența este pentru modulul*' } | Select-Object -First 1
    if (-not $refusal) { Add-Problem 'refuzul unei licențe pentru alt modul nu spune pentru ce modul este' } else { Write-Host "  refuz pentru alt modul: $refusal" }
    Save-Picture $w 'activare-refuz-alt-modul'
    Set-Value $box $licences[$Module]; Invoke-Click $verify
    $done = Wait-Window 'Activare reu*' 20
    Save-Picture $done 'activare-reusita'
    Write-Host "  $((Get-Texts $done 10) -join ' ')"
    Close-Message $done
    if (-not (Wait-NoWindow '*activarea licen*' 20)) { throw 'fereastra de activare a rămas deschisă după acceptarea licenței' }
}

$ready = $activated -and (Step 'Administratorul principal' {
    $w = Wait-Window '*autentificare*' 60
    Start-Sleep -Milliseconds 800
    Save-Picture $w 'prima-autentificare'
    $notice = (Get-Root $w).FindFirst($Below, (New-Object Windows.Automation.PropertyCondition($AE::AutomationIdProperty, 'NoticeAck')))
    if ($notice -and -not $notice.Current.IsOffscreen) { Invoke-Click $notice }
    Set-Value (Find-Element $w 'Cont' $Type::Edit) $account
    Set-Value (Find-Element $w 'Nume și prenume' $Type::Edit) 'Probă Automată'
    Set-Value (Find-Element $w 'Parolă' $Type::Edit) 'scurta'
    Set-Value (Find-Element $w 'Confirmare parolă' $Type::Edit) 'scurta'
    $create = Find-Element $w 'Creează administratorul principal' $Type::Button
    Invoke-Click $create; Start-Sleep -Seconds 1
    if (-not (Get-AppWindows | Where-Object { $_.Title -like '*autentificare*' })) { throw 'a fost acceptată o parolă de 6 caractere' }
    Set-Value (Find-Element $w 'Parolă' $Type::Edit) $password
    Set-Value (Find-Element $w 'Confirmare parolă' $Type::Edit) $password
    Invoke-Click $create
    [void](Wait-Main)
    Start-Sleep -Seconds 3
    Assert-NoMessage 'după autentificare'
})

if ($ready) {
    $main = Wait-Main

    [void](Step 'Ghidul de început' {
        $guide = Wait-Window 'Ghid de început' 15
        Save-Picture $guide 'ghid-1'
        for ($i = 0; $i -lt 12 -and (Get-AppWindows | Where-Object { $_.Title -eq 'Ghid de început' }); $i++) {
            Invoke-Click (Find-Element $guide 'Înainte sau Am înțeles' $Type::Button 5); Start-Sleep -Milliseconds 400
        }
        if (-not (Wait-NoWindow 'Ghid de început' 5)) { throw 'ghidul nu s-a închis' }
    })

    [void](Step 'Pagina de pornire' {
        Save-Picture $main 'acasa'
        Read-Page 'Acasă' $main | Select-Object -First 40 | ForEach-Object { Write-Host "    | $_" }
    })

    [void](Step 'Blocarea sesiunii' {
        Invoke-Click ((Get-Root $main).FindFirst($Below, (New-Object Windows.Automation.PropertyCondition($AE::AutomationIdProperty, 'OperatorButton'))))
        $item = $null; $until = (Get-Date).AddSeconds(10)
        while (-not $item -and (Get-Date) -lt $until) {      # the menu is a window of its own, without a title
            Start-Sleep -Milliseconds 300
            foreach ($w in Get-AppWindows) { if (-not $item) { $item = (Get-Root $w).FindFirst($Below, (New-Condition 'Blochează acum' $Type::MenuItem)) } }
        }
        if (-not $item) { throw "meniul utilizatorului nu are 'Blochează acum'" }
        Invoke-Click $item
        $lock = $null; $until = (Get-Date).AddSeconds(15)
        while (-not $lock -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 300; $lock = Get-LockWindow }
        if (-not $lock) { throw 'sesiunea nu s-a blocat' }
        Start-Sleep -Milliseconds 800
        Save-Picture $lock 'sesiune-blocata'
        Write-Host "  $(Get-IdText $lock 'IntroText')"
        $left = @(Get-AppWindows | Where-Object { $_.Handle -ne $lock.Handle } | ForEach-Object { "[$($_.Class)] '$($_.Title)'" })
        if ($left.Count -gt 0) { Add-Problem "cu sesiunea blocată se mai văd ferestre ale aplicației: $($left -join '; ')" }
        Send-Password $lock 'nu-este-parola-1234!'
        Start-Sleep -Seconds 3
        if (-not (Get-LockWindow)) { throw 'sesiunea s-a deblocat cu o parolă greșită' }
        $said = Get-IdText $lock 'StatusText'
        Write-Host "  cu altă parolă: $said"
        if ($said -notlike '*parol*') { Add-Problem "refuzul altei parole nu este explicat: '$said'" }
        Save-Picture $lock 'sesiune-blocata-refuz'
        Open-Session $lock
        [void](Wait-Main 15)
        Assert-NoMessage 'după deblocare'
    })

    [void](Step 'Toate paginile' {
        Set-Expert $main $true
        Visit-Pages $main 'pagina'
        Set-Expert $main $false
    })

    [void](Step 'Controlul stației' {
        $since = Get-Date
        Invoke-Click (Find-Element $main 'Acasă' $Type::RadioButton); Start-Sleep -Seconds 1
        Invoke-Click (Find-Element $main 'Pornește controlul' $Type::Button)
        Complete-Scope (Wait-Window 'Scopul cazului stației' 20)
        Wait-Idle $main {
            Assert-NoMessage 'control'
            $r = (Get-Root $main).FindFirst($Below, (New-Condition 'Rezultatele controlului' $null))
            if ($r -and -not $r.Current.IsOffscreen) { return $true }
            return ((Get-Texts $main 120 | Where-Object { $_ -match 'Control|control|citesc|Citesc|verific' } | Select-Object -Last 1) + '')
        } $ControlMinutes 'controlul stației'
        Save-Picture $main 'control-rezultat-acasa'
        Read-Page 'Acasă, după control' $main | Select-Object -First 60 | ForEach-Object { Write-Host "    | $_" }
        Invoke-Click (Find-Element $main 'Control stație' $Type::RadioButton); Start-Sleep -Seconds 2
        Save-Picture $main 'control-pagina'
        Read-Page 'Control stație, după control' $main | Select-Object -First 160 | ForEach-Object { Write-Host "    | $_" }
        Complete-Measures $main
        Invoke-Click (Find-Element $main 'Lista neconformităților (document de lucru)' $Type::Button); Start-Sleep -Seconds 3
        Assert-NoMessage 'lista neconformităților'
        $list = @(Get-NewFiles $since '*.pdf')
        if ($list.Count -eq 0) { Add-Problem "lista neconformităților nu a apărut: $(Get-IdText $main 'MeasuresStatusText')" }
        foreach ($p in $list) { Write-Host "  document de lucru: $($p.Name), $([int]($p.Length / 1KB)) KB"; Write-Report $p.FullName }
        Invoke-Click (Find-Element $main 'Raportul controlului (PDF)' $Type::Button)
        $until = (Get-Date).AddSeconds(90); $pdf = @()
        while ((Get-Date) -lt $until -and $pdf.Count -eq 0) {
            Start-Sleep -Seconds 1; Assert-NoMessage 'raportul controlului'
            $pdf = @(Get-NewFiles $since '*.pdf' | Where-Object { $list.FullName -notcontains $_.FullName })
        }
        if ($pdf.Count -eq 0) { throw 'raportul PDF al controlului nu a apărut în 90 s' }
        Start-Sleep -Seconds 2
        foreach ($p in $pdf) { Write-Host "  raport: $($p.Name), $([int]((Get-Item -LiteralPath $p.FullName).Length / 1KB)) KB"; Write-Report $p.FullName }
        Save-Picture $main 'control-raport'
    })

    [void](Step 'Investigația acestei stații' {
        $since = Get-Date
        Invoke-Click (Find-Element $main 'Investigație completă (caz)' $Type::RadioButton); Start-Sleep -Seconds 2
        Invoke-Click (Find-Element $main 'Probele se colectează de pe această stație' $Type::RadioButton)
        $next = Find-Element $main 'Înainte sau Pornește analiza' $Type::Button
        Invoke-Click $next; Start-Sleep -Seconds 2
        $scope = Get-AppWindows | Where-Object { $_.Title -eq 'Scopul cazului stației' } | Select-Object -First 1      # only when the control did not ask it
        if ($scope) { Complete-Scope $scope }
        Save-Picture $main 'investigatie-scopul'
        Invoke-Click $next
        $log = Find-Element $main 'Jurnalul investigației (progres)' $null 30
        $started = Get-Date
        Wait-Idle $main {
            Assert-NoMessage 'investigație'
            $busy = (Get-Root $main).FindFirst($Below, (New-Condition 'Oprește analiza în curs' $Type::Button))
            if (((Get-Date) - $started).TotalSeconds -gt 10 -and (-not $busy -or $busy.Current.IsOffscreen)) { return $true }
            return (((Get-Value $log) -split "`r?`n" | Where-Object { $_ } | Select-Object -Last 1) + '')
        } $InvestigationMinutes 'investigația'
        Write-Host '  jurnalul investigației:'
        (Get-Value $log) -split "`r?`n" | Where-Object { $_ } | Select-Object -Last 60 | ForEach-Object { Write-Host "    | $_" }
        Save-Picture $main 'investigatie-gata'
        $said = @(Read-Page 'Investigație, după analiză' $main)
        $said | Select-Object -First 200 | ForEach-Object { Write-Host "    | $_" }
        Assert-FindingCount $said ((Get-CimInstance Win32_OperatingSystem).ProductType -eq 1)
        Invoke-Click (Find-Element $main 'Vezi constatările' $Type::Button); Start-Sleep -Seconds 1
        foreach ($section in 'Constatări', 'Reguli potrivite', 'Cine ce a făcut: constatările pe persoane, în ordinea timpului') {
            Invoke-Click (Find-Element $main $section $Type::TabItem); Start-Sleep -Seconds 1
            Save-Picture $main "investigatie-$($section -replace ':.*')"
            [void](Read-Page "Investigație, $section" $main)
        }
        Invoke-Click (Find-Element $main 'Raport de incident (PDF)' $Type::Button)
        [LaDesk]::Accept((Wait-Dialog 20 'salvarea raportului').Handle)
        $until = (Get-Date).AddMinutes(4); $pdf = @()
        while ((Get-Date) -lt $until -and $pdf.Count -eq 0) { Start-Sleep -Seconds 2; $pdf = @(Get-NewFiles $since 'Raport_*.pdf' | Where-Object { $_.Length -gt 0 }) }
        if ($pdf.Count -eq 0) { throw 'raportul investigației nu a apărut în 4 minute' }
        Start-Sleep -Seconds 5
        Assert-NoMessage 'raportul investigației'
        foreach ($p in $pdf) { Write-Host "  raport: $($p.Name), $([int]((Get-Item -LiteralPath $p.FullName).Length / 1KB)) KB"; Write-Report $p.FullName }
        Save-Picture $main 'investigatie-raport'
    })

    [void](Step 'Paginile, cu datele stației' {
        Set-Expert $main $true
        Visit-Pages $main 'date'
        Set-Expert $main $false
    })

    if ($DemoFolder) {
        [void](Step 'Cazul demonstrativ' {
            $case = Get-ChildItem -LiteralPath (Join-Path $DemoFolder 'caz') -Directory | Select-Object -First 1
            Invoke-Click (Find-Element $main 'Acasă' $Type::RadioButton); Start-Sleep -Seconds 1
            Invoke-Click (Find-Element $main 'Deschide un control anterior' $Type::Button)
            $pick = Wait-Dialog 20 'folderul unui caz existent'
            if (-not [LaDesk]::Type($pick.Handle, $case.FullName)) { Save-Picture $pick 'alege-folderul'; throw 'fereastra de alegere a folderului nu are o casetă de text' }
            Submit-FolderDialog $pick 20 'folderul unui caz existent'
            Wait-Idle $main {
                Assert-NoMessage 'deschiderea cazului demonstrativ'
                $said = Get-Texts $main 200 | Where-Object { $_ -like 'Caz* deschis*' -or $_ -like '*nu a * deschis*' } | Select-Object -First 1
                if (-not $said) { return 'se deschide cazul' }
                Write-Host "  $said"
                if ($said -notlike "Caz deschis: *($($case.Name)).*") { throw "cazul demonstrativ: $said" }
                return $true
            } 5 'deschiderea cazului demonstrativ'
            Save-Picture $main 'demo-acasa'
            Set-Expert $main $true
            Visit-Pages $main 'demo'
            Set-Expert $main $false
        })
    }

    if ($LargeLogEvents -gt 0) {
        $file = Join-Path $env:TEMP 'jurnal-mare.evtx'
        $larger = Join-Path $env:TEMP 'jurnal-si-mai-mare.evtx'
        [void](Step 'Un jurnal foarte mare' {
            $clock = [Diagnostics.Stopwatch]::StartNew()
            New-LargeLog $file $LargeLogEvents $larger
            if ([LaLog]::Records -lt $LargeLogEvents) { Add-Problem "jurnalul mare are numai $([LaLog]::Records) din cele $LargeLogEvents evenimente cerute" }
            Stop-LargeLog $main $larger
            Open-LargeLog $main $file
            Write-Host ('  LARGE-LOG importat de aplicație în {0:0.0} s' -f (Wait-LargeLog $main 20 'importul jurnalului mare'))
            if (Get-Texts $main | Where-Object { $_ -like '*Importul a fost oprit de operator*' }) { Add-Problem 'jurnalul mare: pagina spune că importul a fost oprit și după importul întreg' }
            $clock.Restart()
            Set-Expert $main $true
            Invoke-Click (Find-Element $main 'Jurnale Windows (EVTX)' $Type::RadioButton); Start-Sleep -Seconds 1
            Wait-Idle $main { return $true } 5 'pagina jurnalelor după import'
            Save-Picture $main 'jurnal-mare'
            # searching, turning a page, changing the page: none of them may stop the window
            $rows = { (Get-Texts $main | Where-Object { $_ -match '^(Rândurile|Niciun|Nu )' } | Select-Object -First 1) }
            Write-Host "  pe pagină: $(& $rows)"
            foreach ($try in @(
                    @{ Say = 'caut un document'; Do = { Set-Value (Find-Element $main 'Filtrează evenimentele' $Type::Edit) 'document4999' } },
                    @{ Say = 'caut ce nu există'; Do = { Set-Value (Find-Element $main 'Filtrează evenimentele' $Type::Edit) 'nu există așa ceva' } },
                    @{ Say = 'șterg căutarea'; Do = { Set-Value (Find-Element $main 'Filtrează evenimentele' $Type::Edit) '' } },
                    @{ Say = 'ultima pagină'; Do = { Invoke-Click (Find-Element $main 'Ultima pagină' $Type::Button) } },
                    @{ Say = 'pagina Cronologia evenimentelor'; Do = { Invoke-Click (Find-Element $main 'Cronologia evenimentelor' $Type::RadioButton) } },
                    @{ Say = 'înapoi la Jurnale Windows (EVTX)'; Do = { Invoke-Click (Find-Element $main 'Jurnale Windows (EVTX)' $Type::RadioButton) } })) {
                Write-Host "  $($try.Say):"
                & $try.Do
                $clock.Restart()
                Wait-Idle $main { if ($clock.Elapsed.TotalSeconds -lt 3) { return '' }; return $true } 5 $try.Say
                Write-Host ('    după {0:0.0} s: {1}' -f $clock.Elapsed.TotalSeconds, (& $rows))
            }
            Save-Picture $main 'jurnal-mare-cautare'
            Set-Expert $main $false
        })
        foreach ($log in $file, $larger) { if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log } }
    }

    [void](Step 'A doua pornire' {
        (Get-Root $main).GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        if (-not $script:App.WaitForExit(30000)) {
            foreach ($w in Get-AppWindows) { Save-Picture $w 'inchidere'; Write-Host "  la închidere: [$($w.Class)] '$($w.Title)' $((Get-Texts $w 10) -join ' ')" }
            throw 'aplicația nu s-a închis în 30 s'
        }
        Write-Host "  închisă, cod $($script:App.ExitCode)"
        Start-App
        $w = Wait-Window '*autentificare*' 60      # no licence window and no question about the data folder in between
        Save-Picture $w 'a-doua-autentificare'
        $notice = (Get-Root $w).FindFirst($Below, (New-Object Windows.Automation.PropertyCondition($AE::AutomationIdProperty, 'NoticeAck')))
        if ($notice -and -not $notice.Current.IsOffscreen) { Invoke-Click $notice }
        Set-Value (Find-Element $w 'Cont' $Type::Edit) $account
        Set-Value (Find-Element $w 'Parolă' $Type::Edit) $password
        Invoke-Click (Find-Element $w 'Autentificare cu parolă' $Type::Button)
        $again = Wait-Main
        Start-Sleep -Seconds 5
        Assert-NoMessage 'a doua pornire'
        Save-Picture $again 'a-doua-pornire'
        Read-Page 'Acasă, a doua pornire' $again | Select-Object -First 40 | ForEach-Object { Write-Host "    | $_" }
        (Get-Root $again).GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        if (-not $script:App.WaitForExit(30000)) { throw 'aplicația nu s-a închis în 30 s' }
    })
}

# ---- what is left behind ------------------------------------------------------------------------------------------------------------

if ($script:App -and -not $script:App.HasExited) { Add-Problem 'aplicația a rămas deschisă la sfârșit'; $script:App.Kill() }
$logs = "$env:LOCALAPPDATA\LogAnalyzer\logs"
foreach ($name in 'startup_debug.log', 'startup_crash.log') {
    $file = Join-Path $logs $name
    if (-not (Test-Path -LiteralPath $file)) { continue }
    Write-Host "::group::$name"; $lines = @(Get-Content -LiteralPath $file -Encoding UTF8); $lines | Select-Object -Last 120 | ForEach-Object { Write-Host $_ }; Write-Host '::endgroup::'
    if ($name -eq 'startup_crash.log' -or ($lines -match 'unhandled exception')) { Add-Problem "$name conține o eroare" }
}
Write-Host '::group::Fișiere scrise de aplicație'
foreach ($root in "$env:ProgramData\LogAnalyzer", "$env:LOCALAPPDATA\LogAnalyzer", "$env:APPDATA\LogAnalyzer") {
    if (Test-Path -LiteralPath $root) { Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 80 | ForEach-Object { Write-Host "$($_.FullName.Substring($root.Length)) $($_.Length)" } }
}
Write-Host '::endgroup::'

Write-Host ('Durata: {0:0} minute; {1} imagini; {2} probleme' -f ((Get-Date) - $runStarted).TotalMinutes, $script:Shots, $script:Problems.Count)
if ($script:Problems.Count -gt 0) { $script:Problems | ForEach-Object { Write-Host " - $_" }; exit 1 }
exit 0
