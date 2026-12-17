using System.Globalization;
using System.Windows.Data;
using FastFind.App.ViewModels;

namespace FastFind.App.Converters;

public sealed class CurrentPlaceConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type type, object parameter, CultureInfo culture) =>
        values is [SidebarItem item, string location] &&
        item.Kind is SidebarKind.Search or SidebarKind.Folder or SidebarKind.Favourite or SidebarKind.Drive or SidebarKind.Network &&
        string.Equals(item.Path.TrimEnd('\\'), location.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
