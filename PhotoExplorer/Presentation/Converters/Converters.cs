using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PhotoExplorer.Application;
using PhotoExplorer.Domain.Enums;
using PhotoExplorer.Presentation.ViewModels;

namespace PhotoExplorer.Presentation.Converters;

public sealed class StatusToBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Ok       = B("#DCFCE7");
    private static readonly SolidColorBrush Partial  = B("#FEF9C3");
    private static readonly SolidColorBrush None     = B("#F1F5F9");
    private static readonly SolidColorBrush Dup      = B("#FFEDD5");
    private static readonly SolidColorBrush Done     = B("#BBF7D0");
    private static readonly SolidColorBrush Skip     = B("#E0F2FE");
    private static readonly SolidColorBrush Filtered = B("#E2E8F0");
    private static readonly SolidColorBrush Err      = B("#FECACA");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        AssetStatus.MetadataOk      => Ok,
        AssetStatus.PartialMetadata => Partial,
        AssetStatus.NoMetadata      => None,
        AssetStatus.Duplicate       => Dup,
        AssetStatus.Processed       => Done,
        AssetStatus.Skipped         => Skip,
        AssetStatus.Filtered        => Filtered,
        AssetStatus.Error           => Err,
        _ => Brushes.Transparent,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AssetStatus s ? ImageAssetViewModel.StatusText(s) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class LogLevelToBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Debug   = B("#94A3B8");
    private static readonly SolidColorBrush Info    = B("#1E293B");
    private static readonly SolidColorBrush Success = B("#15803D");
    private static readonly SolidColorBrush Warning = B("#B45309");
    private static readonly SolidColorBrush Error   = B("#DC2626");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        LogLevel.Debug   => Debug,
        LogLevel.Success => Success,
        LogLevel.Warning => Warning,
        LogLevel.Error   => Error,
        _ => Info,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
