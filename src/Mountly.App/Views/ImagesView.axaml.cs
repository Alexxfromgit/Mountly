using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Mountly.App.ViewModels;

namespace Mountly.App.Views;

public partial class ImagesView : UserControl
{
    public ImagesView() => InitializeComponent();

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is CatalogViewModel catalog)
            catalog.SetSelection(List.SelectedItems?.OfType<CatalogItemViewModel>() ?? []);
    }

    private void OnSelectAll(object? sender, RoutedEventArgs e) => List.SelectAll();

    // Double-clicking an image mounts it, like double-clicking it in Explorer.
    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (List.SelectedItem is CatalogItemViewModel { Exists: true } item) item.MountCommand.Execute(null);
    }
}
