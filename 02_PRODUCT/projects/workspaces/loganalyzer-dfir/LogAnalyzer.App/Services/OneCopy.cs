using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// One running copy for one data folder. The working database holds one set of data and every edition of this Windows account uses the same file: a second copy would empty it and fill it
    /// with its own files while the first one still names its case above them. The mark is a file of that folder which the running copy keeps open and nobody else can open meanwhile. Unlike a
    /// named mutex it also counts when the same account runs the application in another Windows session (a user who gives the administrator's password), and no other account can take it.
    /// Windows gives it back when the process ends in any way, so nobody is locked out by a crash or a power cut.
    /// </summary>
    internal static class OneCopy
    {
        internal const string FileName = "LogAnalyzer.pornit";

        /// <summary>What a start found when it looked for the window of the copy that runs.</summary>
        internal enum Other { NotShown, Shown, OtherEditionShown }

        private static FileStream? _held;                        // open for as long as the process lives

        // A copy that was just closed may need a moment to end (at most ten seconds, LockedScreen.EndNow): a start in that moment waits for it.
        internal const int Step = 250, Patience = 12_000, Settling = 1_500;

        /// <summary>Asked by every start that opens a window, before it reads or writes anything. False = this start ends: the other copy is in front, or the person was told why not.</summary>
        public static bool Take() => Take(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer"), BringForward,
            text => MessageBox.Show(text, "LogAnalyzer – programul este deja pornit", MessageBoxButton.OK, MessageBoxImage.Information), Thread.Sleep, held => _held = held);

        internal static bool Take(string folder, Func<Other> bringForward, Action<string> say, Action<int> wait, Action<FileStream> keep)
        {
            for (int waited = 0; ;)
            {
                if (MayRun(folder, keep)) return true;
                var other = bringForward();
                if (other != Other.NotShown)
                {
                    // a window that was just being closed can still be brought to the front: this start would then end for nothing
                    wait(Settling);
                    if (MayRun(folder, keep)) return true;
                    if (other == Other.OtherEditionShown) say(OtherEdition);
                    return false;
                }
                if (waited >= Patience) { say(NotFound); return false; }
                wait(Step);
                waited += Step;
            }
        }

        /// <summary>True when the mark is ours. Also true when it cannot be made at all (no rights, no disk): the working database lies in the same folder and says what is wrong with it.</summary>
        private static bool MayRun(string folder, Action<FileStream> keep)
        {
            try
            {
                Directory.CreateDirectory(folder);
                keep(new FileStream(Path.Combine(folder, FileName), FileMode.OpenOrCreate, FileAccess.Read, FileShare.None));
                return true;
            }
            catch (IOException ex) when (IsInUse(ex)) { return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }

        /// <summary>ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION; elsewhere than on Windows (tests) the EWOULDBLOCK of flock.</summary>
        private static bool IsInUse(IOException ex) => OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 : ex.HResult is 11 or 35;

        internal const string NotFound =
            "LogAnalyzer este deja pornit cu acest cont Windows, dar fereastra lui nu a putut fi adusă în față: căutați-o în bara de activități sau în cealaltă sesiune Windows. "
            + "Dacă nu răspunde, închideți LogAnalyzer din Managerul de activități și porniți-l din nou.\n\n"
            + "Două copii pornite deodată ar amesteca datele în aceeași bază de lucru.";

        internal const string OtherEdition =
            "Cu acest cont Windows este pornită altă ediție LogAnalyzer, care folosește aceeași bază de lucru; fereastra ei este acum în față. "
            + "Închideți-o, apoi porniți din nou această ediție.";

        private static readonly string[] Editions = ["LogAnalyzer.Standalone", "LogAnalyzer.Retea", "LogAnalyzer.Internet"];

        /// <summary>Brings to the front the window of the copy that runs in this Windows session, with the question or the file dialog it may have open.</summary>
        private static Other BringForward()
        {
            using var me = Process.GetCurrentProcess();
            foreach (var name in Editions.Prepend(me.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var process in Process.GetProcessesByName(name))
                    using (process)
                        try
                        {
                            if (process.Id == me.Id || process.SessionId != me.SessionId) continue;
                            var window = process.MainWindowHandle;
                            if (window == IntPtr.Zero || IsHungAppWindow(window)) continue;
                            if (IsIconic(window)) ShowWindowAsync(window, Restore);
                            if (SetForegroundWindow(GetLastActivePopup(window)))
                                return name.Equals(me.ProcessName, StringComparison.OrdinalIgnoreCase) ? Other.Shown : Other.OtherEditionShown;
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }   // it ended meanwhile, or is not ours to ask
            return Other.NotShown;
        }

        private const int Restore = 9;   // SW_RESTORE

        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    }
}
