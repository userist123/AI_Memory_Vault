using System;
using System.Windows.Controls;
using System.Windows.Threading;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    public partial class HomeView : UserControl
    {
        public HomeView()
        {
            InitializeComponent();
            // the page host scrolls; a second ScrollViewer here gave two scroll bars on a small or scaled screen. The host never makes the view lower than its MinHeight.
            PageRoot.SizeChanged += (_, e) => MinHeight = e.NewSize.Height + PageRoot.Margin.Top + PageRoot.Margin.Bottom;
            DataContextChanged += (_, e) =>
            {
                if (e.OldValue is HomeViewModel old) old.CaseShown -= ShowOpenedCase;
                if (e.NewValue is HomeViewModel home) home.CaseShown += ShowOpenedCase;
            };
            IsVisibleChanged += (_, _) => { if (IsVisible) (DataContext as HomeViewModel)?.OnShown(); };
        }

        // after the layout: the line is collapsed until a case is there
        private void ShowOpenedCase() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => OpenedCaseLine.BringIntoView()));
    }
}
