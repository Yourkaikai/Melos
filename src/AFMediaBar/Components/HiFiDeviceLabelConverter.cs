using System.Globalization;
using System.Windows.Data;

namespace AFMediaBar.Components;

/// <summary>Shortens only the selected-device label; the popup and tooltip retain the original name.</summary>
public sealed class HiFiDeviceLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var name = value as string ?? string.Empty;
        var open = name.IndexOf('(');
        if (open < 0) open = name.IndexOf('（');
        if (parameter as string == "Detail")
        {
            var type = open > 0 ? name[..open].Trim() : string.Empty;
            return string.IsNullOrWhiteSpace(type) ? string.Empty : $"{type} · ";
        }
        if (open >= 0 && (name.EndsWith(')') || name.EndsWith('）')))
            name = name[(open + 1)..^1].Trim();
        var dash = name.IndexOf('-');
        if (dash > 0 && int.TryParse(name[..dash].Trim(), out _))
            name = name[(dash + 1)..].Trim();
        const string discoverySuffix = " - Find My";
        if (name.EndsWith(discoverySuffix, StringComparison.OrdinalIgnoreCase))
            name = name[..^discoverySuffix.Length].Trim();
        var airPods = name.IndexOf("AirPods", StringComparison.OrdinalIgnoreCase);
        if (airPods > 0)
            name = name[airPods..];
        // Hide the trailing four-character suffix on REDMI desktop-speaker labels.
        // Scope this to that product family so other devices keep model numbers such as WH-1000.
        if (name.StartsWith("REDMI ", StringComparison.OrdinalIgnoreCase) &&
            name.Contains("电脑音箱", StringComparison.Ordinal) &&
            name.Length > 5 && name[^5] == '-' && name[^4..].All(Uri.IsHexDigit))
            name = name[..^5].TrimEnd();
        return name;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
