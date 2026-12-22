using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Windows;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// Runs <see cref="DataRootGuard"/> on the machine's data folder before the application reads or writes anything there, and writes its records once the
    /// sealed audit is open. A Debug build (development, tests) never touches that folder.
    /// </summary>
    public static class DataRootStartup
    {
        private static IReadOnlyList<(string Event, string Detail)> _pending = [];

        /// <summary>False = the application must close (the administrator chose to, or the folder holds content that cannot be used).</summary>
        public static bool Run(Window? splash)
        {
#if DEBUG
            return true;
#else
            if (!OperatingSystem.IsWindows()) return true;
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LogAnalyzer");
            using var identity = WindowsIdentity.GetCurrent();
            var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            var outcome = DataRootGuard.Run(root, new WindowsDataRootSystem(), elevated, question =>
            {
                splash?.Hide();
                var answer = new Views.DataRootWindow(question, AccountName).ShowDialog() == true;
                if (answer) splash?.Show();
                return answer;
            });
            _pending = outcome.Audit;
            if (outcome.Notice.Length > 0) MessageBox.Show(outcome.Notice, "LogAnalyzer – folderul de date", MessageBoxButton.OK, MessageBoxImage.Warning);
            return outcome.Continue;
#endif
        }

        /// <summary>Call after <see cref="AuthApp.Initialize()"/>; a failed write raises the audit warning.</summary>
        public static void RecordAudit()
        {
            foreach (var (ev, detail) in _pending) AuthApp.Record(ev, detail);
            _pending = [];
        }

        /// <summary>The account's name for the window only (never recorded); the SID when it cannot be resolved.</summary>
        private static string AccountName(string sid)
        {
            if (!OperatingSystem.IsWindows()) return sid;
            try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch (Exception ex) when (ex is IdentityNotMappedException or ArgumentException or SystemException) { return sid; }
        }

        /// <summary>The most lines the window shows; the total is always stated.</summary>
        internal const int MaxShown = 200;

        /// <summary>The text of the list in the window.</summary>
        internal static string Describe(DataRootQuestion q, Func<string, string> accountName)
        {
            string Full(DataRootEntry e) => e.Path.Length == 0 ? q.Root : Path.Combine(q.Root, e.Path.Replace('/', Path.DirectorySeparatorChar));
            var lines = q.Decision.Links.Select(e => "LEGĂTURĂ (se șterge de mână): " + Full(e))
                .Concat(q.Decision.Foreign.Select(e => (e.IsDirectory ? "Folder" : "Fișier") + ": " + Full(e) + " — cont: " + accountName(e.Facts!.OwnerSid)))
                .Concat(q.Decision.Failures.Select(f => "NEVERIFICAT: " + f))
                .ToList();
            var text = string.Join(Environment.NewLine, lines.Take(MaxShown));
            return lines.Count > MaxShown ? text + Environment.NewLine + $"… se arată {MaxShown} din {lines.Count} elemente; deschideți folderul pentru restul." : text;
        }
    }
}
