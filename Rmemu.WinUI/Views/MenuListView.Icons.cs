using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Rmemu.WinUI.Views;

public sealed partial class MenuListView
{
    // Per-window cache. Access the dictionary and XAML images only on the owning dispatcher.
    private readonly Dictionary<string, Task<BitmapImage>> icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim decodeSlots = new(2, 2);
    private bool refreshIcons;

    internal void InvalidateIcons()
    {
        icons.Clear();
        refreshIcons = true;
    }

    internal bool HasImage(int index) => Entries.ContainerFromIndex(index) is ListViewItem
        { ContentTemplateRoot: FrameworkElement root } && root.FindName("ItemImage") is Image { Source: not null };

    private void ImageLoaded(object sender, RoutedEventArgs args) => BindImage((Image)sender);
    private void ImageUnloaded(object sender, RoutedEventArgs args) => ClearImage((Image)sender);
    private void ImageChanged(FrameworkElement sender, DataContextChangedEventArgs args) => BindImage((Image)sender);

    private static void ClearImage(Image image)
    {
        image.Tag = null;
        image.Source = null;
        if(image.Parent is Grid grid) grid.Children[0].Visibility = Visibility.Visible;
    }

    private async void BindImage(Image image)
    {
        ClearImage(image);
        if(!image.IsLoaded || image.DataContext is not RowPresentation row || accessibility.HighContrast
            || ChangeHistory.IsElevated || string.IsNullOrWhiteSpace(row.Entry.IconLocation)) return;
        string location = row.Entry.IconLocation;
        if(!icons.TryGetValue(location, out var pending))
        {
            if(icons.Count >= 128) icons.Clear();
            icons[location] = pending = DecodeAsync(location);
        }
        image.Tag = pending;
        var source = await pending;
        if(source == null || !image.IsLoaded || !ReferenceEquals(image.Tag, pending)
            || !ReferenceEquals(image.DataContext, row) || row.Entry.IconLocation != location) return;
        image.Source = source;
        if(image.Parent is Grid grid) grid.Children[0].Visibility = Visibility.Collapsed;
    }

    private static async Task<BitmapImage> DecodeAsync(string location)
    {
        try
        {
            await decodeSlots.WaitAsync();
            byte[] png;
            try { png = await Task.Run(() => ReadResource(location)); }
            finally { decodeSlots.Release(); }
            if(png == null) return null;
            using var stream = new MemoryStream(png, writable: false);
            using var random = stream.AsRandomAccessStream();
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(random);
            return bitmap;
        }
        // An inaccessible or malformed optional icon has no bearing on the registration or its actions.
        catch(Exception ex) when(ex is not (OutOfMemoryException or AccessViolationException)) { return null; }
    }

    private static byte[] ReadResource(string location)
    {
        if(!ShellLabels.TryParseIcon(location, out var path, out int index)) return null;
        var file = SourceInspection.CheckLocalFile(path, default);
        if(file.Length is <= 0 or > 268435456) return null;
        using var icon = System.Drawing.Icon.ExtractIcon(file.FullName, index, 48);
        if(icon == null) return null;
        using var bitmap = icon.ToBitmap();
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
        return encoded.ToArray();
    }
}
