using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class HomeView : UserControl
    {
        public HomeView()
        {
            InitializeComponent();
            // the page host scrolls; a second ScrollViewer here gave two scroll bars on a small or scaled screen. The host never makes the view lower than its MinHeight.
            PageRoot.SizeChanged += (_, e) => MinHeight = e.NewSize.Height + PageRoot.Margin.Top + PageRoot.Margin.Bottom;
        }
    }
}
