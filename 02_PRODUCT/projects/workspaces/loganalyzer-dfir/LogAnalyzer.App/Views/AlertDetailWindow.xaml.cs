using System.Windows;
using System.Windows.Controls;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Details;

namespace LogAnalyzer.UI.Views
{
    public partial class AlertDetailWindow : Window
    {
        private readonly DetectedIssue _alert;

        public AlertDetailWindow(DetectedIssue alert, AuditLogService audit)
        {
            InitializeComponent();
            _alert = alert;
            TitleBlock.Text = alert.Title;
            SeverityBadge.Severity = alert.Severity;
            Show(MitreBlock, alert.MitreTechniqueId);
            Show(ComplianceBlock, alert.ComplianceTag);
            if (string.IsNullOrWhiteSpace(alert.MitreTechniqueId) && string.IsNullOrWhiteSpace(alert.ComplianceTag)) ReferencesBorder.Visibility = Visibility.Collapsed;
            HappenedBlock.Text = alert.Happened;
            StepsBlock.Text = AlertSteps.Of(alert.Explanation);
            if (StepsBlock.Text.Length == 0) StepsPanel.Visibility = Visibility.Collapsed;
            DetailsTextBox.Text = alert.Explanation;

            audit.LogAction("ALERT_VIEWED", $"Analistul a investigat alerta: {alert.Title}");
        }

        /// <summary>A value that is known; one that is not takes its label away with it.</summary>
        private static void Show(TextBlock block, string? value)
        {
            block.Text = value ?? "";
            if (string.IsNullOrWhiteSpace(value) && block.Parent is FrameworkElement cell) cell.Visibility = Visibility.Collapsed;
        }

        /// <summary>The full sheet of the alert (meaning, related events, raw form, copy, PDF) takes the place of this window.</summary>
        private void Details_Click(object sender, RoutedEventArgs e)
        {
            Close();
            GenericDetailWindow.ShowFor(_alert);
        }

        private void TitleBar_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Left)
                this.DragMove();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => this.Close();
    }
}