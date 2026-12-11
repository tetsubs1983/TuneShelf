using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TuneShelf.Core;

namespace TuneShelf.Gui;

public sealed class BoolToVisibility : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        (value is true) ^ (p as string == "invert") ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NullToVisibility : IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c) =>
        (value != null && value as string != "") ^ (p as string == "invert") ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>セル (列) が未保存の変更を含むか: [0]=DataGridCell, [1]=行の Version (更新トリガー)。</summary>
public sealed class CellDirtyConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type t, object p, CultureInfo c)
    {
        if (values.Length > 0 && values[0] is DataGridCell cell && cell.DataContext is TrackRow row &&
            cell.Column?.SortMemberPath is { } path)
        {
            if (path == nameof(TrackRow.Thumbnail) || path == nameof(TrackRow.ArtworkSummary)) return row.ArtworkDirty;
            var key = path switch { nameof(TrackRow.TrackNo) => "Track", nameof(TrackRow.DiscNo) => "Disc", nameof(TrackRow.YearNo) => "Year", _ => path };
            if (Enum.TryParse<TagField>(key, out var f)) return row.IsFieldDirty(f);
        }
        return false;
    }
    public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}
