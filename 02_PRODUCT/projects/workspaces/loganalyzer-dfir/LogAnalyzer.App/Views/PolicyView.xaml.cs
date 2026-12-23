using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using LogAnalyzer.Dfir.Compliance;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Windows.Policy;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The title of a plan row: the policy's own title, or the name of the setting when the import could only give it the registry path or the code.</summary>
    public sealed class PolicyPlanTitleConverter : IValueConverter
    {
        public static string Title(ControlPlan row) =>
            row.Title.Length == 0 || row.Title == row.Setting.Display || row.Title.StartsWith("Audit: ", StringComparison.Ordinal) || row.Title.StartsWith("Politică de cont: ", StringComparison.Ordinal)
                ? PolicySettingCatalogue.Explain(row).Name
                : row.Title;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is ControlPlan row ? Title(row) : "";
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public sealed class PolicyAssessedConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is ComplianceResult r ? PolicyWords.Assessed(r) : "";
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public partial class PolicyView : UserControl
    {
        public PolicyView() { InitializeComponent(); SimpleLevel.KeepFirstTabWhenSimple(this, PolicyTabs); }

        /// <summary>Master plan 6.12: the package store is read when the section is opened, not at start-up (it re-verifies the active package).</summary>
        private void ThreatIntelExpanded(object sender, System.Windows.RoutedEventArgs e) => (DataContext as ViewModels.PolicyViewModel)?.ThreatIntel.Refresh();
    }
}
