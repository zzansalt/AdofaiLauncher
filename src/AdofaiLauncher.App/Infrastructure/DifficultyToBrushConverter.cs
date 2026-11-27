using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace AdofaiLauncher.App.Infrastructure;

public sealed class DifficultyToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var diff = (value as string)?.Trim().ToUpperInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(diff) || diff == "-")
            return new SolidColorBrush(Color.FromRgb(100, 116, 139)); // slate

        if (diff.StartsWith('P'))
        {
            return TryParseTierNumber(diff[1..], out var n) && n <= 10
                ? new SolidColorBrush(Color.FromRgb(22, 163, 74))   // P1-P10 emerald
                : new SolidColorBrush(Color.FromRgb(37, 99, 235));  // P11-P20 blue
        }

        if (diff.StartsWith('G'))
        {
            return TryParseTierNumber(diff[1..], out var n) && n <= 10
                ? new SolidColorBrush(Color.FromRgb(217, 119, 6))   // G1-G10 amber
                : new SolidColorBrush(Color.FromRgb(234, 88, 12));  // G11-G20 orange
        }

        if (diff.StartsWith('U'))
        {
            return TryParseTierNumber(diff[1..], out var n) && n <= 10
                ? new SolidColorBrush(Color.FromRgb(220, 38, 38))   // U1-U10 red
                : new SolidColorBrush(Color.FromRgb(147, 51, 234)); // U11-U20 purple
        }

        return new SolidColorBrush(Color.FromRgb(71, 85, 105));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static bool TryParseTierNumber(string raw, out int number)
    {
        var digits = new string(raw.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out number);
    }
}
