using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Threading;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    public partial class StationControlView : UserControl
    {
        private StationControlViewModel? _model;
        private int _shown;

        public StationControlView()
        {
            InitializeComponent();
            // „Completează măsurile” (here or on Home): the page may be built only after the request, so it is also honoured when the page loads
            DataContextChanged += (_, _) => Hook();
            Loaded += (_, _) => { Hook(); ShowMeasuresWhenAsked(); };
        }

        private void Hook()
        {
            if (ReferenceEquals(_model, DataContext)) return;
            if (_model is not null) PropertyChangedEventManager.RemoveHandler(_model, OnModel, nameof(StationControlViewModel.MeasuresFocusRequest));
            _model = DataContext as StationControlViewModel;
            if (_model is not null) PropertyChangedEventManager.AddHandler(_model, OnModel, nameof(StationControlViewModel.MeasuresFocusRequest));
        }

        private void OnModel(object? sender, PropertyChangedEventArgs e) => ShowMeasuresWhenAsked();

        private void ShowMeasuresWhenAsked()
        {
            if (_model is null || _model.MeasuresFocusRequest == _shown) return;
            // after layout: the table has its rows and the page its size
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                if (!IsVisible) return;
                _shown = _model.MeasuresFocusRequest;
                MeasuresSection.BringIntoView(new System.Windows.Rect(0, 0, MeasuresSection.ActualWidth, MeasuresSection.ActualHeight));
                CorrectiveActionsGrid.Focus();
            }), DispatcherPriority.ContextIdle);
        }
    }
}
