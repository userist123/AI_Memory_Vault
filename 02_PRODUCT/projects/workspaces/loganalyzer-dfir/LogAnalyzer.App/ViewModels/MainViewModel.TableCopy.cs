using System.Linq;
using LogAnalyzer.Core.Services.Edition;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What the guard of the tables (<see cref="LogAnalyzer.UI.Services.TableCopyGuard"/>) asks the main window.</summary>
    public partial class MainViewModel
    {
        // registered before the first main window exists, so no table can be copied from without the guard
        private static readonly bool TableCopyGuarded = LogAnalyzer.UI.Services.TableCopyGuard.Register();

        internal string? TableCopyLoading() => LoadingRefusal();

        /// <summary>The page on screen, for the audit line: its number and its title, nothing from its content.</summary>
        internal string TableCopyPage() => $"{SelectedTabIndex} {ModuleCatalog.Pages.FirstOrDefault(p => p.Tab == SelectedTabIndex)?.Title}".Trim();
    }
}
