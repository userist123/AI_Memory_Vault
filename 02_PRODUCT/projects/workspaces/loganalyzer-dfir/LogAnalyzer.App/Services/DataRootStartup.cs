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

        private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LogAnalyzer");

        /// <summary>The manifest asks for an administrator, but Windows starts the program without those rights when UAC is switched off or a standard user asks for it
        /// (RunAsInvoker).</summary>
        internal const string NotElevated = "LogAnalyzer a fost pornit fără drepturi de administrator. Conturile și jurnalul de audit ale aplicației pot fi citite numai de administratori, " +
            "deci aplicația se închide. Porniți-o din nou cu clic dreapta pe LogAnalyzer → „Executare ca administrator”; dacă mesajul apare din nou, conectați-vă la Windows cu un cont " +
            "de administrator.";

        /// <summary>False = the application must close (the administrator chose to, the folder holds content that cannot be used, or the process is not elevated); the reason was
        /// shown.</summary>
        public static bool Run()
        {
#if DEBUG
            return true;
#else
            if (!OperatingSystem.IsWindows()) return true;
            using var identity = WindowsIdentity.GetCurrent();
            return Run(Root, new WindowsDataRootSystem(), new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),
                question => new Views.DataRootWindow(question, AccountName).ShowDialog() == true,
                text => MessageBox.Show(text, "LogAnalyzer – folderul de date", MessageBoxButton.OK, MessageBoxImage.Warning));
#endif
        }

        internal static bool Run(string root, IDataRootSystem system, bool elevated, Func<DataRootQuestion, bool> ask, Action<string> tell)
        {
            if (!elevated) { tell(NotElevated); return false; }
            var outcome = DataRootGuard.Run(root, system, elevated, ask);
            _pending = outcome.Audit;
            if (outcome.Notice.Length > 0) tell(outcome.Notice);
            return outcome.Continue;
        }

        /// <summary>
        /// Call after <see cref="AuthApp.Initialize()"/>; a failed write raises the audit warning. A start that ends before this point (the activation window is closed)
        /// loses nothing: <see cref="DataRootRecords"/> keeps the records for the next one.
        /// </summary>
        public static void RecordAudit()
        {
            if (_pending.Count > 0) DataRootRecords.Deliver(Root, _pending, AuthApp.Service.AuditPath, () => AuthApp.Service.StoreProtection.Protected, AuthApp.Record);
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

        /// <summary>The text above the list in the window: what was found, what it means and what can be done.</summary>
        internal static string Intro(DataRootQuestion q)
        {
            var text = "În folderul de date al aplicației (" + q.Root + ") există cel puțin un element care nu este de încredere: aparține altui cont decât Administrators și SYSTEM, " +
                       "poate fi modificat de un astfel de cont, este o legătură sau ocupă numele unui folder al aplicației. " +
                       "Din acest folder se citesc profilul, persoanele autorizate, registrele și uneltele; aplicația nu a folosit încă nimic din ce este în listă. " +
                       "Din folderul „auth” (conturile și jurnalul de audit), lista arată numai legăturile: proprietarul fișierelor de acolo se verifică separat, la autentificare.\n\n";
            if (q.Failure.Length > 0) text += "Preluarea anterioară nu a reușit: " + q.Failure.TrimEnd('.') + ".\n\n";
            if (q.Decision.Links.Count > 0) return text + "O legătură nu poate fi preluată: ștergeți-o de mână, apoi porniți din nou aplicația.";
            if (q.Refused.Count > 0) return text + "Elementele marcate „NU POATE FI PRELUAT” opresc preluarea; lângă fiecare este scris motivul și ce aveți de făcut.";
            return text + "Preluați folderul doar după ce ați deschis și verificat fiecare element din listă, apoi închideți ferestrele în care le-ați deschis. " +
                   "La preluare, aplicația înlocuiește fiecare element cu o copie a ei; dacă un fișier s-a schimbat între timp, nu îl preia și întreabă din nou. " +
                   "Cu multe fișiere, preluarea poate dura câteva minute, în care nu se vede nicio fereastră.";
        }

        /// <summary>The text of the list in the window: what stops a take-over first, then every item by its path.</summary>
        internal static string Describe(DataRootQuestion q, Func<string, string> accountName)
        {
            string Full(string path) => path.Length == 0 ? q.Root : DataRootGuard.Short(Path.Combine(q.Root, path.Replace('/', Path.DirectorySeparatorChar)));
            var lines = q.Decision.Links.Select(e => "LEGĂTURĂ (se șterge de mână): " + Full(e.Path))
                .Concat(q.Refused.Select(r => "NU POATE FI PRELUAT: " + Full(r.Path) + " — " + r.Why))
                .Concat(q.Decision.Foreign.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).Select(e => (e.IsDirectory ? "Folder" : "Fișier") + ": " + Full(e.Path) + " — cont: " + accountName(e.Facts!.OwnerSid)))
                .Concat(q.Decision.Failures.Select(f => "NEVERIFICAT: " + Full(f.Path) + " — " + f.Why))
                .ToList();
            var text = string.Join(Environment.NewLine, lines.Take(MaxShown));
            return lines.Count > MaxShown ? text + Environment.NewLine + $"… se arată {MaxShown} din {lines.Count} elemente; deschideți folderul pentru restul." : text;
        }
    }
}
