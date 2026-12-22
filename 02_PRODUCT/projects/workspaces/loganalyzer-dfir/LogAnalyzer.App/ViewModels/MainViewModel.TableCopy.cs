using System.Linq;
using LogAnalyzer.Core.Services.Edition;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the guard of the tables (<see cref="LogAnalyzer.UI.Services.TableCopyGuard"/>) asks the main window.</summary>
    public partial class MainViewModel
    {
        // registered with the first main window, before any table of it exists. Only inside a running application: registering loads the WPF
        // controls, which a plain view-model test does not have.
        private readonly bool _tableCopyGuarded = System.Windows.Application.Current is not null && LogAnalyzer.UI.Services.TableCopyGuard.Register() && LogAnalyzer.UI.Views.Controls.TableMenu.Register();

        internal string? TableCopyLoading() => LoadingRefusal();

        /// <summary>„Adaugă la notițe” of a table: the text goes under what is already typed, and the notes open. Nothing is saved here.</summary>
        internal void AddTableNote(string text)
        {
            AnalystCaseNotes = string.IsNullOrWhiteSpace(AnalystCaseNotes) ? text : AnalystCaseNotes.TrimEnd() + "\r\n\r\n" + text;
            IsAnalystDrawerOpen = true;
        }

        /// <summary>The page on screen, for the audit line: its number and its title, nothing from its content.</summary>
        internal string TableCopyPage() => $"{SelectedTabIndex} {ModuleCatalog.Pages.FirstOrDefault(p => p.Tab == SelectedTabIndex)?.Title}".Trim();
    }
}
