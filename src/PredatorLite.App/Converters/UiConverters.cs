using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using PredatorLite.App.ViewModels;
using Windows.UI;

namespace PredatorLite.App.Converters;

public sealed partial class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) =>
        value is not null && parameter is not null &&
        string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class HexColorToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        try
        {
            string hex = value?.ToString()?.TrimStart('#') ?? "00A8E8";
            return new SolidColorBrush(Color.FromArgb(
                255,
                byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
        }
        catch
        {
            return new SolidColorBrush(Color.FromArgb(255, 0, 168, 232));
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) => value is not true;
}

public sealed partial class BooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        value is Visibility.Visible;
}

public sealed partial class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        value is Visibility.Collapsed;
}

public sealed partial class ShellNoticeSeverityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) =>
        value switch
        {
            ShellNoticeKind.Error => InfoBarSeverity.Error,
            ShellNoticeKind.RebootRequired => InfoBarSeverity.Warning,
            ShellNoticeKind.ReadOnly => InfoBarSeverity.Informational,
            _ => InfoBarSeverity.Informational
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class MetricNumberPartConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        (string numberPart, _) = MetricTextParser.SplitValueAndUnit(value?.ToString());
        return numberPart;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class MetricUnitPartConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        (_, string unitPart) = MetricTextParser.SplitValueAndUnit(value?.ToString());
        return unitPart;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class PercentStringToDoubleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        if (value is double numericValue)
        {
            return double.IsFinite(numericValue) ? Math.Clamp(numericValue, 0d, 100d) : 0d;
        }

        if (value is int intValue)
        {
            return Math.Clamp((double)intValue, 0d, 100d);
        }

        return MetricTextParser.TryParseLeadingNumber(value?.ToString(), out double parsed)
            ? Math.Clamp(parsed, 0d, 100d)
            : 0d;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class PairUsageToPercentConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        string? raw = value?.ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0d;
        }

        int slashIndex = raw.IndexOf('/', StringComparison.Ordinal);
        if (slashIndex <= 0 || slashIndex >= raw.Length - 1)
        {
            return 0d;
        }

        string usedSegment = raw[..slashIndex];
        string totalSegment = raw[(slashIndex + 1)..];
        if (!MetricTextParser.TryParseLeadingNumber(usedSegment, out double used) ||
            !MetricTextParser.TryParseLeadingNumber(totalSegment, out double total) ||
            total <= 0d)
        {
            return 0d;
        }

        return Math.Clamp(used / total * 100d, 0d, 100d);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class RefreshRateDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        if (value is int rate && rate > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{rate} Hz");
        }

        if (value is double rateDouble && rateDouble > 0d)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(rateDouble)} Hz");
        }

        string? text = value?.ToString()?.Trim();
        if (!string.IsNullOrEmpty(text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
            parsed > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{parsed} Hz");
        }

        return "--";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class StringNonEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) =>
        string.IsNullOrWhiteSpace(value?.ToString()) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class TemperatureToBandBrushConverter : IValueConverter
{
    private const double WarmThresholdC = 65d;
    private const double HotThresholdC = 80d;

    public object Convert(object? value, Type targetType, object? parameter, string language)
    {
        double temperature = 0d;
        if (value is double doubleTemp && double.IsFinite(doubleTemp))
        {
            temperature = doubleTemp;
        }
        else if (value is int intTemp)
        {
            temperature = intTemp;
        }
        else if (MetricTextParser.TryParseLeadingNumber(value?.ToString(), out double parsedTemp))
        {
            temperature = parsedTemp;
        }

        if (temperature >= HotThresholdC)
        {
            return ResolveThemeBrush(
                "ThermalHotBrush",
                Color.FromArgb(255, 248, 113, 113),
                Color.FromArgb(255, 220, 38, 38));
        }

        if (temperature >= WarmThresholdC)
        {
            return ResolveThemeBrush(
                "ThermalWarmBrush",
                Color.FromArgb(255, 251, 191, 36),
                Color.FromArgb(255, 217, 119, 6));
        }

        return ResolveThemeBrush(
            "ThermalCoolBrush",
            Color.FromArgb(255, 56, 189, 248),
            Color.FromArgb(255, 2, 132, 199));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;

    private static Brush ResolveThemeBrush(string key, Color darkFallback, Color lightFallback)
    {
        if (Application.Current is Application app)
        {
            if (app.Resources.TryGetValue(key, out object? resource) && resource is Brush brush)
            {
                return brush;
            }

            string themeKey = app.RequestedTheme == ApplicationTheme.Light ? "Light" : "Dark";
            foreach (ResourceDictionary dictionary in app.Resources.MergedDictionaries)
            {
                if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out object? themeObject) &&
                    themeObject is ResourceDictionary themeDictionary &&
                    themeDictionary.TryGetValue(key, out object? themeResource) &&
                    themeResource is Brush themeBrush)
                {
                    return themeBrush;
                }
            }

            return new SolidColorBrush(app.RequestedTheme == ApplicationTheme.Light ? lightFallback : darkFallback);
        }

        return new SolidColorBrush(darkFallback);
    }
}

internal static class MetricTextParser
{
    public static (string NumberPart, string UnitPart) SplitValueAndUnit(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ("--", string.Empty);
        }

        string trimmed = raw.Trim();
        if (string.Equals(trimmed, "--", StringComparison.Ordinal))
        {
            return ("--", string.Empty);
        }

        int lastSpace = trimmed.LastIndexOf(' ');
        if (lastSpace > 0 && lastSpace < trimmed.Length - 1)
        {
            string suffix = trimmed[(lastSpace + 1)..];
            if (IsUnitToken(suffix))
            {
                string numberPart = trimmed[..lastSpace].TrimEnd();
                if (!string.IsNullOrEmpty(numberPart))
                {
                    return (numberPart, suffix);
                }
            }
        }

        if (trimmed.EndsWith("°C", StringComparison.Ordinal) && trimmed.Length > 2)
        {
            return (trimmed[..^2].TrimEnd(), "°C");
        }

        if (trimmed.EndsWith('%') && trimmed.Length > 1)
        {
            return (trimmed[..^1].TrimEnd(), "%");
        }

        return (trimmed, string.Empty);
    }

    public static bool TryParseLeadingNumber(string? raw, out double value)
    {
        value = 0d;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        int end = 0;
        while (end < span.Length &&
               (char.IsDigit(span[end]) ||
                span[end] == '.' ||
                span[end] == ',' ||
                (end == 0 && (span[end] == '-' || span[end] == '+'))))
        {
            end++;
        }

        if (end == 0)
        {
            return false;
        }

        ReadOnlySpan<char> token = span[..end];
        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedInvariant) &&
            double.IsFinite(parsedInvariant))
        {
            value = parsedInvariant;
            return true;
        }

        if (double.TryParse(token, NumberStyles.Float, CultureInfo.CurrentCulture, out double parsedCurrent) &&
            double.IsFinite(parsedCurrent))
        {
            value = parsedCurrent;
            return true;
        }

        return false;
    }

    private static bool IsUnitToken(string token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        char first = token[0];
        return !char.IsDigit(first) && first != '-' && first != '+' && first != '/';
    }
}
