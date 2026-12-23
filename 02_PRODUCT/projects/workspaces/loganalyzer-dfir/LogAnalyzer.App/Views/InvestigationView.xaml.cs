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

        /// <summary>„Vezi constatările” also brings the list of sections into view (the command selects the section) and takes the keyboard there.</summary>
        private void OnShowResults(object sender, System.Windows.RoutedEventArgs e) { ResultSections.BringIntoView(); FocusFirstFinding(); }
    }

    /// <summary>„Autorizat?” in words; the column showed the enum name („Undefined”).</summary>
    public sealed class AirGapAuthorizedConverter : System.Windows.Data.IValueConverter
    {
        public static readonly AirGapAuthorizedConverter Instance = new();

        public object Convert(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture) => value switch
        {
            LogAnalyzer.Dfir.Model.AirGapAuthorization.Authorized => "da",
            LogAnalyzer.Dfir.Model.AirGapAuthorization.NotAuthorized => "nu",
            LogAnalyzer.Dfir.Model.AirGapAuthorization.Undefined => "nestabilit",
            _ => "",
        };

        public object ConvertBack(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }
}
