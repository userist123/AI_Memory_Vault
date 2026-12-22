using System.Windows;
using System.Windows.Controls;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;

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
            Show(MitreBlock, alert.MitreTechniqueId, "necunoscută");
            Show(ComplianceBlock, alert.ComplianceTag, "nespecificat");
            DetailsTextBox.Text = alert.Explanation;

            audit.LogAction("ALERT_VIEWED", $"Analistul a investigat alerta: {alert.Title}");
        }

        /// <summary>A value, or the word that says it is not known: in the grey of a remark, never in the colour of a result.</summary>
        private static void Show(TextBlock block, string? value, string unknown)
        {
            var known = !string.IsNullOrWhiteSpace(value);
            block.Text = known ? value : unknown;
            if (!known) block.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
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