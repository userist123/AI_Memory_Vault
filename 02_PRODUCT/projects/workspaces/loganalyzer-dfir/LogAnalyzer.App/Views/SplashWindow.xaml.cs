using System.Windows;

namespace LogAnalyzer.UI.Views
{
    public partial class SplashWindow : Window
    {
        public SplashWindow()
        {
            InitializeComponent();
            TxtVersion.Text = LogAnalyzer.Dfir.Model.DfirInfo.ApplicationVersion;
        }
    }
}
