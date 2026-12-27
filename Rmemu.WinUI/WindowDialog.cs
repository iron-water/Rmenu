using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;

namespace Rmemu.WinUI;

// The dialog's popup is a separate visual tree. Resolve its theme from the owning root on every open.
internal static class WindowDialog
{
    internal static Action<ContentDialog> InspectAndDismiss { get; set; }

    internal static async Task<ContentDialogResult> ShowInWindowAsync(this ContentDialog dialog)
    {
        dialog.RequestedTheme = ((FrameworkElement)dialog.XamlRoot.Content).ActualTheme;
        if(InspectAndDismiss is not { } inspect) return await dialog.ShowAsync();
        dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
        dialog.IsHitTestVisible = false;
        dialog.Opened += (_, _) =>
        {
            inspect(dialog);
            if(!dialog.DispatcherQueue.TryEnqueue(() => dialog.Hide())) dialog.Hide();
        };
        await dialog.ShowAsync();
        return ContentDialogResult.None;
    }
}
