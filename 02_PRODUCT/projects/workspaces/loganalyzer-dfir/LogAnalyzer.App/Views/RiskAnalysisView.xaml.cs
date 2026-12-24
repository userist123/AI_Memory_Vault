using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class RiskAnalysisView : UserControl
    {
        public RiskAnalysisView()
        {
            InitializeComponent();
            PageWheel.Attach(PageScroll);
        }
    }
}