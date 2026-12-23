using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class ProcedureProfileView : UserControl
    {
        public ProcedureProfileView() { InitializeComponent(); SimpleLevel.WhileLoaded(this, _ => (DataContext as ViewModels.ProcedureProfileViewModel)?.EnsureSelectedTabVisible()); }
        private void Grid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e) =>
            GridKeys.Handle((DataGrid)sender, e, (DataContext as ViewModels.IRowDeletion)?.DeleteRowCommand);
            private void Grid_AutoGeneratingColumn(object sender, System.Windows.Controls.DataGridAutoGeneratingColumnEventArgs e) => ColumnLabels.OnAutoGeneratingColumn(sender, e);
    }
}
