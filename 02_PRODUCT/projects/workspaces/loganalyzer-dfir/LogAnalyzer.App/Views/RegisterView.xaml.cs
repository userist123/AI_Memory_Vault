using System;
using System.Collections.Generic;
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
        /// <summary>Inside another page: one sentence, the table and „Salvează”; the page that holds it does the scrolling.</summary>
        public bool Embedded
        {
            get => _embedded;
            set
            {
                _embedded = value;
                var full = value ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                Heading.Visibility = ColumnsHelp.Visibility = IssuesCard.Visibility = full;
                EmbeddedLead.Visibility = value ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                if (value && Content is ScrollViewer { Content: System.Windows.FrameworkElement body } scroll)
                {
                    scroll.Content = null;   // a second scroll bar would also keep the mouse wheel from the page
                    body.Margin = new System.Windows.Thickness(0);
                    Content = body;
                    RowsGrid.MaxHeight = 360;
                    IssuesCard.Visibility = System.Windows.Visibility.Visible;
                }
            }
        }
        private bool _embedded;

        private void Grid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e) =>
            GridKeys.Handle((DataGrid)sender, e, (DataContext as ViewModels.IRowDeletion)?.DeleteRowCommand);
        private void Grid_AutoGeneratingColumn(object sender, System.Windows.Controls.DataGridAutoGeneratingColumnEventArgs e)
        {
            ColumnLabels.OnAutoGeneratingColumn(sender, e);
            // T9-34: what a column wants is said by its head, not by five lines above the table
            if (DataContext is ViewModels.UsersRegisterViewModel && UserColumnHelp.TryGetValue(e.PropertyName, out var help) && e.Column.Header is TextBlock head)
                head.ToolTip = head.ToolTip is string name ? help + Environment.NewLine + name : help;
        }

        internal static readonly IReadOnlyDictionary<string, string> UserColumnHelp = new Dictionary<string, string>
        {
            ["Accounts"] = "DOMENIU\\utilizator, separate prin ; sau |",
            ["Sids"] = "Opțional.",
            ["Clearance"] = "Nivel NATO, UE sau național, un rând pentru fiecare abilitare; gol = fără abilitare. Abilitările se introduc manual.",
            ["ClearanceValidFrom"] = "aaaa-LL-zz sau zz.ll.aaaa",
            ["ClearanceValidTo"] = "aaaa-LL-zz sau zz.ll.aaaa",
            ["NeedToKnow"] = "Note.",
            ["ZonesAllowed"] = "Zone separate prin ; sau |",
            ["LastTraining"] = "aaaa-LL-zz (opțional; verificarea U07 din control o cere)",
            ["PledgeSigned"] = "aaaa-LL-zz (opțional; verificarea U07 din control o cere)",
        };
    }
}
