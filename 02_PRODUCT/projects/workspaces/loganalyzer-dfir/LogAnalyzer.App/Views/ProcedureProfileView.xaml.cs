using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class ProcedureProfileView : UserControl
    {
        public ProcedureProfileView() { InitializeComponent(); SimpleLevel.WhileLoaded(this, _ => (DataContext as ViewModels.ProcedureProfileViewModel)?.EnsureSelectedTabVisible()); }
        private void Grid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e) =>
            GridKeys.Handle((DataGrid)sender, e, (DataContext as ViewModels.IRowDeletion)?.DeleteRowCommand);
            private void Grid_AutoGeneratingColumn(object sender, System.Windows.Controls.DataGridAutoGeneratingColumnEventArgs e) => ColumnLabels.OnAutoGeneratingColumn(sender, e);

        /// <summary>Over the list of sections that cannot move further in that direction, the mouse wheel moves the page.</summary>
        private void Sections_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (e.Handled || sender is not ScrollViewer list || !PageWheel.AtItsEnd(e.Delta, list.VerticalOffset, list.ScrollableHeight)
                || System.Windows.Media.VisualTreeHelper.GetParent(list) is not System.Windows.UIElement around) return;
            e.Handled = true;
            around.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = System.Windows.UIElement.MouseWheelEvent, Source = list });
        }
    }
}
