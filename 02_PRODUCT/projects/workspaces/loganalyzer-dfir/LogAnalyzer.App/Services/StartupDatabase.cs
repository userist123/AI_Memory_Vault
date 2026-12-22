using System;
using System.Windows;
using LogAnalyzer.Core.Interfaces;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// Opens the working database at start-up. One that can no longer be read (the key belongs to a Windows profile whose password an administrator reset, or the file is
    /// damaged) stopped every later start; now the operator is told what it holds and, with their agreement, it is set aside under another name and a new one is created.
    /// It is never deleted. It holds only what was loaded for viewing (events, registry values, timeline): cases, registers and the sign-in audit are kept elsewhere.
    /// </summary>
    internal static class StartupDatabase
    {
        /// <summary>True when the database is ready; false when the operator chose not to replace it (the application then closes). Any other failure is thrown as before.</summary>
        internal static bool Open(IDatabaseService database, Func<string, bool> ask, Action<string> record)
        {
            try { database.InitializeDatabase(); return true; }
            catch (Exception ex) when (database.WhyUnreadable(ex) is not null)
            {
                var reason = database.WhyUnreadable(ex)!;
                if (!ask(Question(reason))) return false;
                database.SetAsideUnreadable();
                database.InitializeDatabase();
                record("reason=" + reason);
                return true;
            }
        }

        internal static string Question(string reason) =>
            $"Baza de lucru locală nu mai poate fi citită.\nMotiv: {reason}.\n\n" +
            "În ea sunt numai evenimentele, valorile din registru și cronologia încărcate pentru vizualizare. Dosarele de caz, registrele și jurnalul autentificărilor se păstrează separat și nu sunt afectate.\n\n" +
            "Puneți baza veche deoparte (nu se șterge) și porniți cu una nouă? Dacă răspundeți Nu, aplicația se închide și nimic nu se schimbă.";

        internal static bool Ask(string question) =>
            MessageBox.Show(question, "LogAnalyzer – baza de lucru", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}
