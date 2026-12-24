using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views.Controls;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The cards of the timeline as rows for another program: the columns of its CSV export, with the title of the card.</summary>
    internal static class TimelineTable
    {
        internal static readonly IReadOnlyList<string> Columns = ["Data și ora (UTC)", "Titlu", "Sursă", "Categorie", "Severitate", "Tehnici MITRE", "Utilizator sau stație", "Descriere"];

        internal static string Text(IEnumerable<TimelineItem> items) => TableText.Rows(Columns, items.Select(i => (IReadOnlyList<string>)
            [EventTimeText.Utc(i.Timestamp), i.Title, i.Source, i.Category, ExportText.Severity(i.Severity), i.MitreTags ?? "", i.UserOrHost, i.Description]));
    }

    /// <summary>The timeline is a list of cards, so it has a menu of its own; what is copied leaves only as the tables let it (<see cref="TableMenu.Release"/>).</summary>
    public partial class IncidentTimelineView : UserControl
    {
        public IncidentTimelineView()
        {
            InitializeComponent();
        }

        /// <summary>The chosen cards in the order of the page, not in the order of the clicks.</summary>
        private List<TimelineItem> Selected() => Cards.Items.Cast<TimelineItem>().Where(i => Cards.SelectedItems.Contains(i)).ToList();

        /// <summary>An event handler and not a MouseBinding: a list item keeps the mouse press for itself, so a binding of the list never sees it.</summary>
        private void Cards_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || DataContext is not MainViewModel main) return;
            if (e.OriginalSource is not DependencyObject under || ItemsControl.ContainerFromElement(Cards, under) is not ListBoxItem { Content: TimelineItem item }) return;
            main.OpenGenericDetailCommand.Execute(item);
            e.Handled = true;
        }

        private void Cards_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var chosen = Cards.SelectedItems.Count;
            OpenEntry.IsEnabled = chosen == 1;
            CopyEntry.IsEnabled = NoteEntry.IsEnabled = chosen > 0;
            CopyPageEntry.IsEnabled = Cards.Items.Count > 0;
        }

        private void CopySelected_Click(object sender, RoutedEventArgs e) => Copy(Selected());

        private void CopyPage_Click(object sender, RoutedEventArgs e) => Copy(Cards.Items.Cast<TimelineItem>().ToList());

        private void Copy(List<TimelineItem> items)
        {
            if (items.Count == 0) return;
            TableMenu.Release(Cards, items.Count * TimelineTable.Columns.Count, items.Count, () => ExportAudit.ClipboardSetter(TimelineTable.Text(items)),
                items.Count == 1 ? "S-a copiat un eveniment, cu antetul." : $"S-au copiat {RoText.Count(items.Count, "eveniment", "evenimente")}, cu antetul.");
        }

        private void AddToNotes_Click(object sender, RoutedEventArgs e)
        {
            var items = Selected();
            if (items.Count == 0 || DataContext is not MainViewModel main) return;
            TableMenu.Release(Cards, items.Count * TimelineTable.Columns.Count, items.Count, () => main.AddTableNote(TimelineTable.Text(items)), TableMenu.NoteDone);
        }
    }
}
