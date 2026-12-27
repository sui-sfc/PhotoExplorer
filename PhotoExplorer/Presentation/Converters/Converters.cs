using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PhotoExplorer.Application;
using PhotoExplorer.Domain.Enums;
using PhotoExplorer.Presentation.ViewModels;

namespace PhotoExplorer.Presentation.Converters;

public sealed class StatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AssetStatus s ? ImageAssetViewModel.StatusText(s) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
