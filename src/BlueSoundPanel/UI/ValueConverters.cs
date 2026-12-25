using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using BlueSoundPanel.Models;
using MediaColor = System.Windows.Media.Color;

namespace BlueSoundPanel.UI;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class NonEmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class PhaseToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush GreenBrush = CreateBrush(0x22, 0xC5, 0x5E);
    private static readonly SolidColorBrush BlueBrush = CreateBrush(0x3B, 0x82, 0xF6);
    private static readonly SolidColorBrush AmberBrush = CreateBrush(0xF5, 0x9E, 0x0B);
    private static readonly SolidColorBrush RedBrush = CreateBrush(0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush GrayBrush = CreateBrush(0x64, 0x74, 0x8B);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not WatchdogPhase phase)
            return GrayBrush;

        return phase switch
        {
            WatchdogPhase.LockedConnected => GreenBrush,
            WatchdogPhase.AutoRepairing or WatchdogPhase.ForceRepairing => AmberBrush,
            WatchdogPhase.Disconnecting => RedBrush,
            WatchdogPhase.Idle => GrayBrush,
            _ => BlueBrush
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush CreateBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(MediaColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class LogLevelToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush InfoBrush = CreateBrush(0x94, 0xA3, 0xB8);
    private static readonly SolidColorBrush SuccessBrush = CreateBrush(0x4A, 0xDE, 0x80);
    private static readonly SolidColorBrush WarnBrush = CreateBrush(0xFB, 0xBF, 0x24);
    private static readonly SolidColorBrush ErrorBrush = CreateBrush(0xF8, 0x71, 0x71);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not LogLevel level)
            return InfoBrush;

        return level switch
        {
            LogLevel.Success => SuccessBrush,
            LogLevel.Warning => WarnBrush,
            LogLevel.Error => ErrorBrush,
            _ => InfoBrush
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static SolidColorBrush CreateBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(MediaColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
