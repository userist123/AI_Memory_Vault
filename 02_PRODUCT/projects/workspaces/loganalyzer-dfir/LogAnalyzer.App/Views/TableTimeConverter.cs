using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.Views
{
    /// <summary>A time of a table cell on the chosen clock. Null stays null (the column says what an empty cell shows); the minimum value is „necunoscut”.</summary>
    public sealed class TableTimeConverter : IValueConverter, IMultiValueConverter
    {
        public const string DefaultFormat = "dd.MM.yyyy HH:mm:ss";

        public static TableTimeConverter Instance { get; } = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Text(value, parameter as string ?? DefaultFormat);

        /// <summary>The second value is the chosen clock: it is bound only so that the cell is written again when the choice changes.</summary>
        public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) => Text(values[0], parameter as string ?? DefaultFormat);

        public static string? Text(object? value, string format)
        {
            var clock = TableClock.Instance;
            switch (value)
            {
                case DateTimeOffset moment:
                    return moment == DateTimeOffset.MinValue ? DateDisplay.UnknownTime : clock.Format(moment, format);
                case DateTime time:
                    if (time.Ticks == 0) return DateDisplay.UnknownTime;
                    // without a kind nobody knows what clock it was written on: shown as it is, and said
                    return time.Kind == DateTimeKind.Unspecified
                        ? time.ToString(format, CultureInfo.InvariantCulture) + " (fus orar necunoscut)"
                        : clock.Format(new DateTimeOffset(time.ToUniversalTime()), format);
                case string text:
                    // a view model that has only the text of a UTC time (ISO 8601); anything else is shown as written
                    return text.Contains('-') && text.Contains(':') && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var written)
                        ? clock.Format(written, format) : text;
                default:
                    return null;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => [Binding.DoNothing, Binding.DoNothing];
    }

    /// <summary>The binding of a time column. The column names its <c>SortMemberPath</c>, so it sorts by the time itself, not by the text.</summary>
    public sealed class TableTimeExtension : MarkupExtension
    {
        public TableTimeExtension(string path) { Path = path; }

        [ConstructorArgument("path")]
        public string Path { get; set; }
        public string Format { get; set; } = TableTimeConverter.DefaultFormat;
        /// <summary>What the cell shows when there is no time.</summary>
        public string Empty { get; set; } = "";

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            var binding = new MultiBinding { Converter = TableTimeConverter.Instance, ConverterParameter = Format, Mode = BindingMode.OneWay, TargetNullValue = Empty };
            binding.Bindings.Add(new Binding(Path) { Mode = BindingMode.OneWay });
            binding.Bindings.Add(new Binding(nameof(TableClock.Choice)) { Source = TableClock.Instance, Mode = BindingMode.OneWay });
            return binding;
        }
    }

    /// <summary>A text that names the chosen clock: <c>{views:ClockHeader Ora}</c> is „Ora (România)” or „Ora (UTC)”, and follows the choice.</summary>
    public sealed class ClockHeaderExtension : MarkupExtension
    {
        public ClockHeaderExtension(string label) { Label = label; }

        [ConstructorArgument("label")]
        public string Label { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) =>
            new Binding($"[{Label}]") { Source = TableClock.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
    }
}
