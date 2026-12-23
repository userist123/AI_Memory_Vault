using System.Windows;
using System.Windows.Controls;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;

namespace LogAnalyzer.UI.Views
{
    public partial class KerberosAndLateralMovementView : UserControl
    {
        public KerberosAndLateralMovementView()
        {
            InitializeComponent();
            // the view's own filter: the rows stay in the view model, the page shows those that concern this edition
            // set once the table is bound: a filter set before ItemsSource is not kept
            Loaded += (_, _) => ComplianceGrid.Items.Filter = row => row is ComplianceCheckResult c && AdAuditPdfReportService.Concerns(c.Framework, LocalAccountsScope.IsInsula);
        }
    }

    /// <summary>What the „Conturi locale și USB” page may say about the station: only Insula is sold as a station without a network.</summary>
    public static class LocalAccountsScope
    {
        public static bool IsInsula => StationPostureContext.Current == StationPosture.Standalone;
        public static Visibility InsulaOnly => IsInsula ? Visibility.Visible : Visibility.Collapsed;
        public static Visibility NetworkOnly => IsInsula ? Visibility.Collapsed : Visibility.Visible;
        public static string ComplianceTab => IsInsula ? "Conformitate stație izolată" : "Cadre orientative";
        public static string ComplianceTitle => IsInsula
            ? "Matrice orientativă, neatestată, pentru sisteme de prelucrare izolate (referințe: HG 585/2002, MS 172/191, ISO/IEC 27042)"
            : "Matrice orientativă, neatestată (ce cadru se aplică acestei stații hotărăște responsabilul de securitate)";
    }
}