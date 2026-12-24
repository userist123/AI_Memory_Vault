using System;
using System.ComponentModel;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Threading;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views.Controls;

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
            Loaded += (_, _) => { Hook(); ShowMeasuresWhenAsked(); _model?.RefreshMarkingProposal(); };
            LayoutUpdated += (_, _) => FitWithoutResult();
        }

        /// <summary>
        /// Before the first control the tabs are hidden, so <see cref="PageFill"/> has no area to keep and the page had exactly the height of the window: on a
        /// 1366×768 screen, and worse with a larger text (115 %, 130 %), the last sections were cut off and nothing scrolled. The page now asks for the height of
        /// its own rows (an automatic row keeps its whole height also when it does not fit) and its host (<see cref="LazyPage"/>) scrolls over it.
        /// </summary>
        private void FitWithoutResult()
        {
            if (!IsVisible || PageFill.GetMinHeight(ResultTabs) > 0) return;   // with a result PageFill does it
            double need = PageRows.Margin.Top + PageRows.Margin.Bottom + PageRows.RowDefinitions.Where(r => r.Height.IsAuto).Sum(r => r.ActualHeight);
            if (Math.Abs(MinHeight - need) > 0.5) MinHeight = need;
        }

        private void Hook()
        {
            if (ReferenceEquals(_model, DataContext)) return;
            if (_model is not null)
            {
                PropertyChangedEventManager.RemoveHandler(_model, OnModel, nameof(StationControlViewModel.MeasuresFocusRequest));
                PropertyChangedEventManager.RemoveHandler(_model, OnCheckSelected, nameof(StationControlViewModel.SelectedCheck));
                PropertyChangedEventManager.RemoveHandler(_model, OnCompared, nameof(StationControlViewModel.ComparisonShownRequest));
            }
            _model = DataContext as StationControlViewModel;
            if (_model is null) return;
            PropertyChangedEventManager.AddHandler(_model, OnModel, nameof(StationControlViewModel.MeasuresFocusRequest));
            PropertyChangedEventManager.AddHandler(_model, OnCheckSelected, nameof(StationControlViewModel.SelectedCheck));
            PropertyChangedEventManager.AddHandler(_model, OnCompared, nameof(StationControlViewModel.ComparisonShownRequest));
        }

        /// <summary>T9-36: the summary says how many sources are missing; their names are listed once, under the checks.</summary>
        private void ShowGaps_Click(object sender, System.Windows.RoutedEventArgs e) => GapsList.BringIntoView();

        /// <summary>T10-12: the box that opens in a cell of the measures takes the cursor, or what is typed goes nowhere and the cell stays „lipsește”.</summary>
        private void CellBox_Loaded(object sender, System.Windows.RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            box.Focus();
            box.CaretIndex = box.Text.Length;
        }

        /// <summary>T12-9: with every proposal accepted the button goes off and the keyboard would start again from the top of the page; the next thing to fill in is „Responsabil”.</summary>
        private void AcceptProposals_Click(object sender, System.Windows.RoutedEventArgs e) =>
            // Click comes before the command: the look at the button waits until the proposals were accepted (or refused)
            Dispatcher.BeginInvoke(new System.Action(() => { if (IsVisible && !AcceptProposalsButton.IsEnabled) ResponsibleForAllBox.Focus(); }), DispatcherPriority.Input);

        /// <summary>The sheet of another check starts at its top (T7-23).</summary>
        private void OnCheckSelected(object? sender, PropertyChangedEventArgs e) => CheckSheet.ScrollToTop();

        private void OnCompared(object? sender, PropertyChangedEventArgs e) =>
            Dispatcher.BeginInvoke(new System.Action(() => ComparisonSection.BringIntoView()), DispatcherPriority.ContextIdle);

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
                // the first row that still misses something is the one to fill in
                if (System.Linq.Enumerable.FirstOrDefault(_model.CorrectiveActionItems, a => a.IsIncomplete) is { } first)
                {
                    CorrectiveActionsGrid.SelectedItem = first;
                    CorrectiveActionsGrid.ScrollIntoView(first);
                }
            }), DispatcherPriority.ContextIdle);
        }
    }
}
