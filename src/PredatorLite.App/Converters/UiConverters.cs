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
    public object Convert(object? value, Type targetType, object? parameter, string language) =>
        MetricTextParser.GetNumberPart(value?.ToString());

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public sealed partial class MetricUnitPartConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, string language) =>
        MetricTextParser.GetUnitPart(value?.ToString());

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
    private static readonly Color DarkHotFallback = Color.FromArgb(255, 248, 113, 113);
    private static readonly Color LightHotFallback = Color.FromArgb(255, 220, 38, 38);
    private static readonly Color DarkWarmFallback = Color.FromArgb(255, 251, 191, 36);
    private static readonly Color LightWarmFallback = Color.FromArgb(255, 217, 119, 6);
    private static readonly Color DarkCoolFallback = Color.FromArgb(255, 56, 189, 248);
    private static readonly Color LightCoolFallback = Color.FromArgb(255, 2, 132, 199);

    private ApplicationTheme? _cachedTheme;
    private Brush? _coolBrush;
    private Brush? _warmBrush;
    private Brush? _hotBrush;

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

        if (Application.Current is not Application app)
        {
            return new SolidColorBrush(
                temperature >= HotThresholdC
                    ? DarkHotFallback
                    : temperature >= WarmThresholdC
                        ? DarkWarmFallback
                        : DarkCoolFallback);
        }

        ApplicationTheme theme = app.RequestedTheme;
        if (_cachedTheme != theme)
        {
            _cachedTheme = theme;
            _coolBrush = null;
            _warmBrush = null;
            _hotBrush = null;
        }

        if (temperature >= HotThresholdC)
        {
            return _hotBrush ??= ResolveThemeBrush(
                app,
                theme,
                "ThermalHotBrush",
                DarkHotFallback,
                LightHotFallback);
        }

        if (temperature >= WarmThresholdC)
        {
            return _warmBrush ??= ResolveThemeBrush(
                app,
                theme,
                "ThermalWarmBrush",
                DarkWarmFallback,
                LightWarmFallback);
        }

        return _coolBrush ??= ResolveThemeBrush(
            app,
            theme,
            "ThermalCoolBrush",
            DarkCoolFallback,
            LightCoolFallback);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        DependencyProperty.UnsetValue;

    private static Brush ResolveThemeBrush(
        Application app,
        ApplicationTheme theme,
        string key,
        Color darkFallback,
        Color lightFallback)
    {
        if (app.Resources.TryGetValue(key, out object? resource) && resource is Brush brush)
        {
            return brush;
        }

        string themeKey = theme == ApplicationTheme.Light ? "Light" : "Dark";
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

        return new SolidColorBrush(theme == ApplicationTheme.Light ? lightFallback : darkFallback);
    }
}

internal static class MetricTextParser
{
    public static string GetNumberPart(string? raw)
    {
        if (!TrySplitSpan(raw, out ReadOnlySpan<char> numberSpan, out _))
        {
            return "--";
        }

        return numberSpan.ToString();
    }

    public static string GetUnitPart(string? raw)
    {
        if (!TrySplitSpan(raw, out _, out ReadOnlySpan<char> unitSpan) || unitSpan.IsEmpty)
        {
            return string.Empty;
        }

        return InternCommonUnit(unitSpan);
    }

    public static (string NumberPart, string UnitPart) SplitValueAndUnit(string? raw)
    {
        if (!TrySplitSpan(raw, out ReadOnlySpan<char> numberSpan, out ReadOnlySpan<char> unitSpan))
        {
            return ("--", string.Empty);
        }

        return (
            numberSpan.ToString(),
            unitSpan.IsEmpty ? string.Empty : InternCommonUnit(unitSpan));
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

    private static bool TrySplitSpan(
        string? raw,
        out ReadOnlySpan<char> numberSpan,
        out ReadOnlySpan<char> unitSpan)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            numberSpan = default;
            unitSpan = default;
            return false;
        }

        ReadOnlySpan<char> trimmed = raw.AsSpan().Trim();
        if (trimmed.Equals("--", StringComparison.Ordinal))
        {
            numberSpan = default;
            unitSpan = default;
            return false;
        }

        int lastSpace = trimmed.LastIndexOf(' ');
        if (lastSpace > 0 && lastSpace < trimmed.Length - 1)
        {
            ReadOnlySpan<char> suffix = trimmed[(lastSpace + 1)..];
            if (IsUnitToken(suffix))
            {
                ReadOnlySpan<char> numberPart = trimmed[..lastSpace].TrimEnd();
                if (!numberPart.IsEmpty)
                {
                    numberSpan = numberPart;
                    unitSpan = suffix;
                    return true;
                }
            }
        }

        if (trimmed.EndsWith("°C", StringComparison.Ordinal) && trimmed.Length > 2)
        {
            numberSpan = trimmed[..^2].TrimEnd();
            unitSpan = "°C";
            return true;
        }

        if (trimmed.EndsWith('%') && trimmed.Length > 1)
        {
            numberSpan = trimmed[..^1].TrimEnd();
            unitSpan = "%";
            return true;
        }

        numberSpan = trimmed;
        unitSpan = default;
        return true;
    }

    private static string InternCommonUnit(ReadOnlySpan<char> unit)
    {
        if (unit.Equals("°C", StringComparison.Ordinal))
        {
            return "°C";
        }

        if (unit.Equals("%", StringComparison.Ordinal))
        {
            return "%";
        }

        if (unit.Equals("RPM", StringComparison.Ordinal))
        {
            return "RPM";
        }

        if (unit.Equals("MHz", StringComparison.Ordinal))
        {
            return "MHz";
        }

        if (unit.Equals("W", StringComparison.Ordinal))
        {
            return "W";
        }

        if (unit.Equals("Hz", StringComparison.Ordinal))
        {
            return "Hz";
        }

        if (unit.Equals("GB", StringComparison.Ordinal))
        {
            return "GB";
        }

        return unit.ToString();
    }

    private static bool IsUnitToken(ReadOnlySpan<char> token)
    {
        if (token.IsEmpty)
        {
            return false;
        }

        char first = token[0];
        return !char.IsDigit(first) && first != '-' && first != '+' && first != '/';
    }
}
