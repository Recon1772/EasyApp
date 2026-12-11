using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using EasyFile.Core.IO;
using EasyFile.Services;

namespace EasyFile.Views;

public sealed class BoolToVisConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c) => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => (value is Visibility v && v == Visibility.Visible) ^ Invert;
}

public sealed class NullToVisConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        bool has = value != null && !(value is string s && s.Length == 0);
        return has ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>FileCategory -> the category dot colour.</summary>
public sealed class CategoryBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        value is FileCategory cat ? ThemeService.Brush("Cat" + cat + "Brush") : Brushes.Gray;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Resource key string -> brush.</summary>
public sealed class KeyToBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is string k && k.Length > 0 ? ThemeService.Brush(k) : Brushes.Transparent;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class GitBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        Core.Git.GitStatus.Modified => ThemeService.Brush("WarnBrush"),
        Core.Git.GitStatus.New => ThemeService.Brush("OkBrush"),
        Core.Git.GitStatus.Conflict => ThemeService.Brush("AccentTextBrush"),
        _ => ThemeService.Brush("SubBrush"),
    };
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Cloud sync status colour: green when on this device, red on a sync problem, dim otherwise.</summary>
public sealed class CloudBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        Core.IO.CloudState.Available or Core.IO.CloudState.AlwaysKeep => ThemeService.Brush("OkBrush"),
        Core.IO.CloudState.Error => ThemeService.Brush("AccentTextBrush"),
        _ => ThemeService.Brush("SubBrush"),
    };
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>0..1 -> width fraction of the parent for free-space bars (parameter = full width).</summary>
public sealed class FractionToWidthConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        double full = p is string s && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var w) ? w : 100;
        return value is double d ? Math.Max(0, Math.Min(1, d)) * full : 0.0;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Used fraction > 90 % turns the bar red (a warning: the accent's other job).</summary>
public sealed class FractionToBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        value is double d && d > 0.9 ? ThemeService.Brush("AccentTextBrush") : ThemeService.Brush("FgBrush");
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
