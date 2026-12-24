using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>A station control that can say which station and which moment its result belongs to.</summary>
    public interface IControlResultTitle
    {
        string ResultTitle { get; }
    }

    public partial class StationControlViewModel : IControlResultTitle
    {
        /// <summary>„Controlul stației LAB-PC, 23.12.2026, 05:54”: Home shows these numbers beside an open case that can be of another station (T9-4).</summary>
        public string ResultTitle => _report is null ? "" : ControlTitleText(_report.Facts.Host, _report.Facts.CollectedUtc);

        public static string ControlTitleText(string host, System.DateTimeOffset collected) =>
            $"Controlul stației {host}, {StationClock.Romanian(collected, "dd.MM.yyyy, HH:mm")}";
    }

    public partial class HomeViewModel
    {
        /// <summary>The title of the control card; empty before a control.</summary>
        public string ControlTitle => (QuickControl as IControlResultTitle)?.ResultTitle ?? "";

        private void OnQuickControlChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(IStationQuickControl.HasResult) or nameof(IStationQuickControl.ResultCounts) or nameof(IStationQuickControl.Summary))
                OnPropertyChanged(nameof(ControlTitle));
        }
    }
}
