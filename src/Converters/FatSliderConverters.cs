using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;

namespace Arietta.Converters;

public partial class DoubleRound3Converter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is double number ? Math.Round(number, 3) : value;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();
}

public partial class DoubleRound2Converter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is double number ? Math.Round(number, 2) : value;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();
}

public partial class TopLeftCornerRadiusDoubleValueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is CornerRadius radius ? radius.TopLeft : 0d;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();
}

public partial class BottomRightCornerRadiusDoubleValueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is CornerRadius radius ? radius.BottomRight : 0d;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();
}
