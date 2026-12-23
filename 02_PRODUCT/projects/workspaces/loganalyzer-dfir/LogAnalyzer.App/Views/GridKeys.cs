using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;

namespace LogAnalyzer.UI.Views
{
    /// <summary>Keyboard in the editable tables: Delete removes the current row (with a question), Tab from the last cell goes to the next row.</summary>
    internal static class GridKeys
    {
        public static void Handle(DataGrid grid, KeyEventArgs e, ICommand? deleteRow)
        {
            // inside a cell being typed in, Delete removes characters
            if (e.Key == Key.Delete && e.OriginalSource is not TextBox && deleteRow is not null)
            {
                e.Handled = true;
                deleteRow.Execute(grid.CurrentItem);
                return;
            }
            if (e.Key != Key.Tab || Keyboard.Modifiers != ModifierKeys.None || grid.CurrentColumn is not { } column) return;
            if (column.DisplayIndex != grid.Columns.Count - 1) return;
            // the empty last row, nothing typed: Tab leaves the table as usual
            if (ReferenceEquals(grid.CurrentItem, System.Windows.Data.CollectionView.NewItemPlaceholder) && e.OriginalSource is not TextBox) return;
            int row = grid.Items.IndexOf(grid.CurrentItem);
            if (!grid.CommitEdit(DataGridEditingUnit.Row, true) || row < 0 || row + 1 >= grid.Items.Count) return;
            e.Handled = true;
            var first = grid.Columns.OrderBy(c => c.DisplayIndex).First();
            grid.ScrollIntoView(grid.Items[row + 1], first);
            grid.CurrentCell = new DataGridCellInfo(grid.Items[row + 1], first);
            grid.Focus();
            grid.BeginEdit();
        }
    }
}
