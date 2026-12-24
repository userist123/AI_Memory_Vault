using System.Windows.Controls;

namespace LogAnalyzer.UI.Views
{
    public partial class DataCollectionView : UserControl
    {
        public DataCollectionView()
        {
            InitializeComponent();
            // the scope of the station's case may have been confirmed or changed on another page since this one was last shown
            IsVisibleChanged += (_, e) => { if (e.NewValue is true) (DataContext as LogAnalyzer.UI.ViewModels.MainViewModel)?.RefreshCollectionClassification(); };
        }
    }
}