using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class RegisterView : UserControl
    {
        public RegisterView()
        {
            InitializeComponent();
            Loaded += (_, _) => (DataContext as ViewModels.IRowDeletion)?.PageShown();
        }
        private void Grid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e) =>
            GridKeys.Handle((DataGrid)sender, e, (DataContext as ViewModels.IRowDeletion)?.DeleteRowCommand);
            private void Grid_AutoGeneratingColumn(object sender, System.Windows.Controls.DataGridAutoGeneratingColumnEventArgs e) => ColumnLabels.OnAutoGeneratingColumn(sender, e);
    }
}
