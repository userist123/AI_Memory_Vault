using System;
using System.Globalization;
using System.Windows.Data;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// The summary of an event on the screen, without the passwords of the command in it (<see cref="LogAnalyzer.Dfir.Privacy.SecretMask"/>) and with its hidden characters written out
    /// (<see cref="VisibleTextConverter"/>). The row keeps the original: the filter, the rules and the hashes read that one.
    /// </summary>
    public sealed class SecretFreeConverter : IValueConverter
    {
        public static readonly SecretFreeConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            LogAnalyzer.Dfir.Language.ReportText.InPlace(LogAnalyzer.Dfir.Privacy.SecretMask.Apply(value?.ToString()));

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>
    /// A name or a path from the evidence on the screen: a character that is not seen or that turns the line around is written out where it stands (⟨U+202E⟩), so that
    /// „raport‹U+202E›fdp.exe” is not read as „raportexe.pdf”. The row keeps the original: sorting and filtering read that one.
    /// </summary>
    public sealed class VisibleTextConverter : IValueConverter
    {
        public static readonly VisibleTextConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => LogAnalyzer.Dfir.Language.ReportText.InPlace(value?.ToString());

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
