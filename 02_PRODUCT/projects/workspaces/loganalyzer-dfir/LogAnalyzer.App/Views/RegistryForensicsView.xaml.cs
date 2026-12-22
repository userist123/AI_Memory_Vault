using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    /// <summary>A record of a case carries its time in front of the value data; a loaded registry file has only data.</summary>
    public sealed class RegistryValuePartConverter : IValueConverter
    {
        public static readonly RegistryValuePartConverter Time = new(true);
        public static readonly RegistryValuePartConverter Text = new(false);
        private readonly bool _time;
        private RegistryValuePartConverter(bool time) => _time = time;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var s = value as string ?? "";
            var at = s.IndexOf(AdvancedCaseData.TimeMark, StringComparison.Ordinal);
            return at < 0 ? (_time ? "" : s) : _time ? s[..at] : s[(at + AdvancedCaseData.TimeMark.Length)..];
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public partial class RegistryForensicsView : UserControl
    {
        public RegistryForensicsView()
        {
            InitializeComponent();
        }
    }
}