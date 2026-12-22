using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class EventExplorerView : UserControl
    {
        public EventExplorerView()
        {
            InitializeComponent();
            PageWheel.Attach(LeftPane);
        }
    }
}