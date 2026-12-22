using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class InvestigationView : UserControl
    {
        public InvestigationView()
        {
            InitializeComponent();
        }

        /// <summary>The log follows its last line.</summary>
        private void OnProgressLogChanged(object sender, TextChangedEventArgs e) => (sender as TextBox)?.ScrollToEnd();

        /// <summary>„Vezi constatările” also brings the list of sections into view (the command selects the section).</summary>
        private void OnShowResults(object sender, System.Windows.RoutedEventArgs e) => ResultSections.BringIntoView();
    }
}