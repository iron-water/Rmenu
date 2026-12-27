using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Rmemu.WinUI.Views;

public sealed partial class MenuListView
{
    // Cache and subscription counts are accessed only on the owning dispatcher.
    private sealed class IconRequest(string location)
    {
        internal readonly string Location = location;
        internal readonly CancellationTokenSource Cancellation = new();
        internal Task<WriteableBitmap> Pending;
        internal int Subscribers;
    }

    private readonly Dictionary<string, IconRequest> icons = new(StringComparer.OrdinalIgnoreCase);
    private bool refreshIcons;

    internal void InvalidateIcons()
    {
        foreach(var request in icons.Values)
            if(!request.Pending.IsCompleted) request.Cancellation.Cancel();
        icons.Clear();
        refreshIcons = true;
    }

    internal bool HasImage(int index) => Entries.ContainerFromIndex(index) is ListViewItem
        { ContentTemplateRoot: FrameworkElement root } && root.FindName("ItemImage") is Image { Source: not null };

    private void ImageLoaded(object sender, RoutedEventArgs args) => BindImage((Image)sender);
    private void ImageUnloaded(object sender, RoutedEventArgs args) => ClearImage((Image)sender);
    private void ImageChanged(FrameworkElement sender, DataContextChangedEventArgs args) => BindImage((Image)sender);

    private void ClearImage(Image image)
    {
        if(image.Tag is IconRequest request && --request.Subscribers == 0 && !request.Pending.IsCompleted)
        {
            // A recycled row must not cancel work for another row showing the same icon.
            if(icons.TryGetValue(request.Location, out var current) && current == request) icons.Remove(request.Location);
            request.Cancellation.Cancel();
        }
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
        bool created = !icons.TryGetValue(location, out var request);
        if(created)
        {
            if(icons.Count >= 128) icons.Clear();
            icons[location] = request = new IconRequest(location);
            request.Pending = NativeIcon.LoadAsync(location, request.Cancellation.Token);
        }
        request.Subscribers++;
        image.Tag = request;
        WriteableBitmap source;
        try { source = await request.Pending; }
        catch(OperationCanceledException) when(request.Cancellation.IsCancellationRequested) { return; }
        finally { if(created) request.Cancellation.Dispose(); }
        if(source == null || request.Cancellation.IsCancellationRequested || !image.IsLoaded || accessibility.HighContrast
            || !ReferenceEquals(image.Tag, request) || !ReferenceEquals(image.DataContext, row) || row.Entry.IconLocation != location) return;
        image.Source = source;
        if(image.Parent is Grid grid) grid.Children[0].Visibility = Visibility.Collapsed;
    }
}
