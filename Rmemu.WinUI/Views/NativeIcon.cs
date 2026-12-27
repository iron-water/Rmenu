using Microsoft.UI.Xaml.Media.Imaging;
using Rmemu.Methods;
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace Rmemu.WinUI.Views;

internal static class NativeIcon
{
    private static readonly SemaphoreSlim Slots = new(2, 2);

    // Called on the owning dispatcher. Only the final XAML bitmap is created there.
    internal static async Task<WriteableBitmap> LoadAsync(string location, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if(ChangeHistory.IsElevated || string.IsNullOrWhiteSpace(location)) return null;
        await Slots.WaitAsync(token);
        try
        {
            var frame = await Task.Run(() => DecodeAsync(location, token), token);
            token.ThrowIfCancellationRequested();
            if(frame.Pixels == null) return null;
            var bitmap = new WriteableBitmap(frame.Width, frame.Height);
            frame.Pixels.CopyTo(bitmap.PixelBuffer);
            bitmap.Invalidate();
            return bitmap;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { throw; }
        // An inaccessible or malformed optional icon has no bearing on the registration or its actions.
        catch(Exception ex) when(ex is not (OutOfMemoryException or AccessViolationException)) { return null; }
        finally { Slots.Release(); }
    }

    internal static async Task<(int Width, int Height, byte[] Pixels)> DecodeAsync(string location, CancellationToken token)
    {
        byte[] icon = NativeIconResource.Read(location, token);
        token.ThrowIfCancellationRequested();
        if(icon == null) return default;
        using var stream = new MemoryStream(icon, writable: false);
        using var random = stream.AsRandomAccessStream();
        // Select the system ICO decoder explicitly, even when the original resource contains a PNG frame.
        var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.IcoDecoderId, random).AsTask(token);
        if(decoder.FrameCount != 1 || decoder.PixelWidth is 0 or > 256 || decoder.PixelHeight is 0 or > 256) return default;
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token);
        byte[] pixels = data.DetachPixelData();
        if(pixels.Length != decoder.PixelWidth * decoder.PixelHeight * 4) return default;
        return ((int)decoder.PixelWidth, (int)decoder.PixelHeight, pixels);
    }
}
