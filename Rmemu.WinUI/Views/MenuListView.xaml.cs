using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Numerics;
using Windows.System;
using Windows.UI.ViewManagement;

namespace Rmemu.WinUI.Views;

public sealed partial class MenuListView : UserControl
{
    private readonly UISettings settings = new();
    private readonly AccessibilitySettings accessibility = new();
    private readonly Dictionary<string, RowPresentation> byId = new(StringComparer.OrdinalIgnoreCase);
    private List<RowPresentation> items = new();

    public MenuListView()
    {
        InitializeComponent();
        AutomationProperties.SetName(Entries, AppString.W("MenuManagement"));
    }

    internal event Action<MenuEntry> ToggleRequested;
    internal event Action<MenuEntry> DetailsRequested;
    internal bool AnimationsEnabled { get; set; } = true;

    // Count actual associated containers, excluding detached elements in the recycling pool.
    internal int RealizedCount
    {
        get
        {
            if(Entries.ItemsPanelRoot is not ItemsStackPanel panel) return 0;
            int count = 0;
            foreach(var child in panel.Children)
                if(child is ListViewItem item && Entries.IndexFromContainer(item) >= 0) count++;
            return count;
        }
    }

    internal bool IsShowing(int index) => Entries.ItemsPanelRoot is ItemsStackPanel panel
        && panel.FirstVisibleIndex >= 0 && index >= panel.FirstVisibleIndex && index <= panel.LastVisibleIndex
        && Entries.ContainerFromIndex(index) is ListViewItem container && ReferenceEquals(container.Content, items[index])
        && AutomationProperties.GetAutomationId(container) == "Menu." + items[index].Entry.Id;

    internal Button RealizedToggle(int index) => Entries.ContainerFromIndex(index) is ListViewItem
        { ContentTemplateRoot: FrameworkElement root } ? root.FindName("SwitchButton") as Button : null;

    internal void ScrollTo(int index)
    {
        if(index < 0 || index >= items.Count) return;
        Entries.ScrollIntoView(items[index], ScrollIntoViewAlignment.Leading);
    }

    internal void SetRows(IReadOnlyList<MenuEntry> rows)
    {
        rows ??= Array.Empty<MenuEntry>();
        bool forceIcons = refreshIcons;
        refreshIcons = false;
        if(SameOrder(rows))
        {
            // Keep the focused button, scroll anchor and measured row heights on a state refresh.
            for(int i = 0; i < rows.Count; i++)
            {
                RowPresentation item = items[i];
                MenuEntry next = rows[i];
                bool? previous = item.Entry.Enabled;
                bool iconChanged = forceIcons || next.IconLocation != item.Entry.IconLocation;
                bool updated = item.Refresh(next);
                if((!updated && !iconChanged) || Entries.ContainerFromIndex(i) is not ListViewItem container) continue;
                if(iconChanged && container.ContentTemplateRoot is FrameworkElement root && root.FindName("ItemImage") is Image image)
                    BindImage(image);
                if(updated) Describe(container, item);
                if(previous.HasValue && next.Enabled.HasValue && previous != next.Enabled)
                    AnimateKnob(container, next.Enabled.Value);
            }
            return;
        }

        byId.Clear();
        var replacement = new List<RowPresentation>(rows.Count);
        foreach(MenuEntry entry in rows)
        {
            var item = new RowPresentation(entry);
            if(string.IsNullOrWhiteSpace(entry.Id)) item.AmbiguousId = true;
            else if(!byId.TryAdd(entry.Id, item)) item.AmbiguousId = byId[entry.Id].AmbiguousId = true;
            replacement.Add(item);
        }
        items = replacement;
        Entries.ItemsSource = items;
    }

    private bool SameOrder(IReadOnlyList<MenuEntry> rows)
    {
        if(rows.Count != items.Count) return false;
        for(int i = 0; i < rows.Count; i++)
            if(rows[i].Id != items[i].Entry.Id) return false;
        return true;
    }

    private void OnToggleClick(object sender, RoutedEventArgs args)
    {
        if(sender is Button { IsEnabled: true, DataContext: RowPresentation item } && item.CanToggle
            && byId.TryGetValue(item.Entry.Id, out var current) && ReferenceEquals(current, item))
            ToggleRequested?.Invoke(item.Entry);
    }

    private void OnItemClick(object sender, ItemClickEventArgs args)
    {
        if(args.ClickedItem is RowPresentation item && items.Contains(item))
            DetailsRequested?.Invoke(item.Entry);
    }

    // The list itself remains one Tab stop. Arrow keys move focus, only Button.Click requests a write.
    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if(args.Key is not (VirtualKey.Right or VirtualKey.Left) || args.KeyStatus.IsMenuKeyDown) return;
        bool forward = (args.Key == VirtualKey.Right) == (Entries.FlowDirection == FlowDirection.LeftToRight);
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if(forward && focused is ListViewItem { ContentTemplateRoot: FrameworkElement root }
            && root.FindName("SwitchButton") is Button { IsEnabled: true, Visibility: Visibility.Visible } button)
            args.Handled = button.Focus(FocusState.Keyboard);
        else if(!forward && focused is Button { DataContext: RowPresentation row }
            && Entries.ContainerFromItem(row) is ListViewItem container)
            args.Handled = container.Focus(FocusState.Keyboard);
    }

    private void OnContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        Describe(args.ItemContainer, args.InRecycleQueue ? null : args.Item as RowPresentation);
    }

    private static void Describe(DependencyObject container, RowPresentation item)
    {
        AutomationProperties.SetAutomationId(container, item == null ? string.Empty : "Menu." + item.Entry.Id);
        AutomationProperties.SetName(container, item?.ToString() ?? string.Empty);
        AutomationProperties.SetHelpText(container, item?.Description ?? string.Empty);
    }

    private void OnRowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var row = (Grid)sender;
        var actions = (Grid)row.Children[1];
        bool compact = args.NewSize.Width < 400;
        if(compact == (Grid.GetRow(actions) == 1)) return;
        Grid.SetColumnSpan((FrameworkElement)row.Children[0], compact ? 2 : 1);
        Grid.SetColumn(actions, compact ? 0 : 1);
        Grid.SetColumnSpan(actions, compact ? 2 : 1);
        Grid.SetRow(actions, compact ? 1 : 0);
        actions.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(12, 0, 0, 0);
    }

    private void OnKnobContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) => StopSlide(sender);

    private static void StopSlide(FrameworkElement knob)
    {
        if(knob.Tag is not Vector3KeyFrameAnimation slide) return;
        knob.StopAnimation(slide);
        knob.Tag = null;
    }

    private void AnimateKnob(ListViewItem container, bool enabled)
    {
        if(container.ContentTemplateRoot is not FrameworkElement root || root.FindName("Knob") is not Grid knob) return;
        StopSlide(knob);
        if(!AnimationsEnabled || !settings.AnimationsEnabled || accessibility.HighContrast || !knob.IsLoaded) return;

        Compositor compositor = ElementCompositionPreview.GetElementVisual(Entries).Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1));
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Target = nameof(UIElement.Translation);
        slide.Duration = TimeSpan.FromMilliseconds(167);
        slide.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        // Layout already owns the new endpoint. Animate only the 20-DIP offset between thumb centers.
        slide.InsertKeyFrame(0, new Vector3(enabled ? -20 : 20, 0, 0));
        slide.InsertKeyFrame(1, Vector3.Zero, easing);
        knob.Tag = slide;
        knob.StartAnimation(slide);
    }
}
