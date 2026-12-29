using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using AR_DL.Models;

namespace AR_DL.Converters;

public sealed class StatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var status = value is DownloadStatus s ? s : DownloadStatus.Queued;
        bool isBg = string.Equals(parameter as string, "Bg", StringComparison.OrdinalIgnoreCase);

        string hex = status switch
        {
            DownloadStatus.Downloading => isBg ? "#2438BDF8" : "#38BDF8",
            DownloadStatus.Completed => isBg ? "#2410B981" : "#10B981",
            DownloadStatus.Paused or DownloadStatus.WaitingForDiskSpace => isBg ? "#24F59E0B" : "#F59E0B",
            DownloadStatus.Assembling or DownloadStatus.Verifying or DownloadStatus.Probing => isBg ? "#24A78BFA" : "#A78BFA",
            DownloadStatus.Failed or DownloadStatus.IntegrityError => isBg ? "#24F43F5E" : "#F43F5E",
            _ => isBg ? "#2464748B" : "#94A3B8"
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class SegmentStatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var status = value is SegmentStatus s ? s : SegmentStatus.Pending;
        string hex = status switch
        {
            SegmentStatus.Downloading => "#38BDF8",
            SegmentStatus.Completed => "#10B981",
            SegmentStatus.Connecting => "#A78BFA",
            SegmentStatus.Paused => "#F59E0B",
            SegmentStatus.Failed => "#F43F5E",
            _ => "#475569"
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class CategoryToGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is FileCategory cat
            ? cat switch
            {
                FileCategory.Compressed => "\uF012",
                FileCategory.Documents => "\uE8A5",
                FileCategory.Music => "\uE8D6",
                FileCategory.Programs => "\uE756",
                FileCategory.Video => "\uE714",
                _ => "\uE7C3"
            }
            : "\uE7C3";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class CategoryToAccentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isBg = string.Equals(parameter as string, "Bg", StringComparison.OrdinalIgnoreCase);
        var cat = value is FileCategory c ? c : FileCategory.Other;
        string hex = cat switch
        {
            FileCategory.Compressed => isBg ? "#26F59E0B" : "#F59E0B",
            FileCategory.Documents => isBg ? "#2660A5FA" : "#60A5FA",
            FileCategory.Music => isBg ? "#26EC4899" : "#EC4899",
            FileCategory.Programs => isBg ? "#26A78BFA" : "#A78BFA",
            FileCategory.Video => isBg ? "#2610B981" : "#10B981",
            _ => isBg ? "#2694A3B8" : "#94A3B8"
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class IntegrityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var state = value is IntegrityState s ? s : IntegrityState.Pending;
        string hex = state switch
        {
            IntegrityState.Verified => "#10B981",
            IntegrityState.HashMismatch or IntegrityState.SegmentCorrupted => "#F43F5E",
            IntegrityState.VersionChanged => "#F59E0B",
            _ => "#64748B"
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch { }
        }
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (string.Equals(parameter as string, "Inverse", StringComparison.OrdinalIgnoreCase))
            flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isNotNull = value is not null && (value is not string s || !string.IsNullOrWhiteSpace(s));
        if (string.Equals(parameter as string, "Inverse", StringComparison.OrdinalIgnoreCase))
            isNotNull = !isNotNull;
        return isNotNull ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class ChildIndentMarginConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isChild = value is bool b && b;
        return isChild ? new Thickness(18, 2, 0, 2) : new Thickness(0, 2, 0, 2);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class QueueDisplayNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => Localization.Loc.QueueName(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
