using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Rmemu.WinUI;

public sealed partial class MainWindow
{
    // Only the disposable copy prepared by the test runner can request this read-only pass.
    private static bool IsCheckHost(string[] args) => args.Contains("--desktop-check", StringComparer.Ordinal)
        && Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).StartsWith("Rmemu.WinUITest-", StringComparison.Ordinal)
        && Directory.Exists(Path.Combine(AppContext.BaseDirectory, "Config", "Checks"));

    private async Task CheckDesktopAsync()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Config", "Checks");
        var facts = new Dictionary<string, object>();
        int writes = 0, clicks = 0;
        void Count(object sender, EventArgs args) => writes++;
        ChangeHistory.Changed += Count;
        MenuEntry expectedClick = null;
        int explicitRequests = 0;
        Rows.ToggleRequested += row =>
        {
            if(expectedClick != null && ReferenceEquals(expectedClick, row)) explicitRequests++;
            else clicks++;
        };
        Root.IsHitTestVisible = false;
        Root.PreviewKeyDown += (_, e) => e.Handled = true;
        var dialogs = new List<string>();
        bool mismatch = false;
        WindowDialog.InspectAndDismiss = dialog =>
        {
            mismatch |= dialog.RequestedTheme != Root.ActualTheme || dialog.IsPrimaryButtonEnabled || dialog.IsSecondaryButtonEnabled;
            dialogs.Add(current.Scene);
        };
        try
        {
            Check(!ChangeHistory.IsElevated && AppConfig.SaveToAppDir, "Run in the non-elevated portable check host.");
            Check(!busyError(), "Home failed " + lastLoadError + " " + Notice.Message);
            await Task.Delay(240);
            await ScreenshotAsync("home");
            var system = Root.RequestedTheme;
            foreach(var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                Root.RequestedTheme = theme;
                await ScreenshotAsync("home-" + theme);
                Check(Root.ActualTheme == theme, "Theme did not apply");
            }
            Root.RequestedTheme = system;
            var first = NavigateAsync(new MenuRequest("Modern"));
            var second = NavigateAsync(new MenuRequest("Directory"));
            var last = NavigateAsync(new MenuRequest("Modern"));
            await Task.WhenAll(first, second, last);
            Check(current.Scene == "Modern" && !busyError() && !Progress.IsIndeterminate, "stale result on A-B-A");
            facts["navigation"] = "Modern → Directory → Modern";
            foreach(var route in routes.Values.Where(r => r.Id != "Home" && groups.ContainsKey(r.Group)))
            {
                var timer = Stopwatch.StartNew();
                var request = route.Id == "Analyze" ? new MenuRequest(route.Id, Paths: new[]
                    { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Rmemu.WinUI.dll") }) : new MenuRequest(route.Id);
                if(route.Id == "Global") await CheckScanAsync(request);
                else await NavigateAsync(request);
                Check(current.Scene == route.Id && !busyError(), $"{route.Id} not loaded: {lastLoadError}");
                await Task.Delay(45);
                Root.UpdateLayout();
                Check(!Busy && !Progress.IsIndeterminate, route.Id + " did not settle");
                if(route.Group == "Settings") Check(preferences.ErrorMessage == null, route.Id + " " + preferences.ErrorMessage);
                if(route.Group is "Guard" or "History") Check(protection.ErrorMessage == null, route.Id + " " + protection.ErrorMessage);
                if(route.Id is "Folder" or "Directory" or "Global" or "Analyze") Check(snapshot.Count > 0, route.Id + " returned no registrations");
                facts[route.Id] = new { rows = snapshot.Count, visible = visibleRows.Count, durationMs = timer.ElapsedMilliseconds,
                    unknown = snapshot.Count(entry => entry.Enabled == null), actionable = snapshot.Count(entry => entry.CanToggle),
                    loadIssues = snapshot.Count(entry => entry.Id.StartsWith("error:", StringComparison.Ordinal)
                        || entry.Id.StartsWith("analysis:error:", StringComparison.Ordinal)
                        || entry.Id.StartsWith("special:error:", StringComparison.Ordinal)) };
                if(route.Id is "Directory" or "Settings" or "History" or "Guard" or "Modern" or "Analyze") await ScreenshotAsync(route.Id);
                if(route.Id is "File" or "OpenWith" or "IE" or "ShellNew")
                {
                    Check(Add.Visibility == Visibility.Visible, "missing creation action " + route.Id);
                    await CancelAsync(CreateAsync, route.Id);
                }
                if(route.Id is "CustomExtension" or "DragDrop" or "ShellNew") await CancelAsync(AdjustAsync, route.Id);
                if(route.Id is "Directory" or "Modern" && visibleRows.Count > 0)
                    await CancelAsync(() => DetailsAsync(visibleRows[0]), route.Id);
                if(route.Id == "Global")
                {
                    Search.Text = "zzZ-no-such-rmemu-menu";
                    Search.Text = "WinRAR";
                    await latestFilter;
                    var expected = MenuWorkspace.Filter(snapshot, "WinRAR", MenuFilter.All, AppConfig.HideDisabledItems);
                    Check(!busyError() && visibleRows.SequenceEqual(expected),
                        $"search race {visibleRows.Count}/{expected.Count} {lastLoadError}");
                    facts["globalHits"] = visibleRows.Count;
                }
            }
            Check(!mismatch, "dialog theme or action gating");
            facts["dialogsCanceled"] = dialogs;
            await NavigateAsync(new MenuRequest("File"));
            var fixture = Enumerable.Range(0, 1000).Select(i => new MenuEntry("fixture-" + i, "Item " + i,
                i % 3 == 0 ? new string('宽', 140) : "Sample", "sample", i % 4 == 0 ? null : i % 2 == 0,
                i % 4 == 0 ? "Unknown" : null, Action: "special", IconLocation: i == 1 ? Environment.ProcessPath : null)).ToArray();
            snapshot = fixture;
            await QueueFilter(visit, false);
            Check(visibleRows.Count == 1000, "fixture filter " + lastLoadError);
            var realized = new List<int>();
            foreach(int index in new[] { 0, 547, 999, 0 })
            {
                Rows.ScrollTo(index);
                var timeout = Stopwatch.StartNew();
                do
                {
                    await Task.Delay(45);
                    Root.UpdateLayout();
                } while(!Rows.IsShowing(index) && timeout.ElapsedMilliseconds < 3000);
                Check(Rows.IsShowing(index), $"wrong realized row or automation identity at {index}");
                realized.Add(Rows.RealizedCount);
                Check(Rows.RealizedCount is > 0 and < 200, $"virtualization: {Rows.RealizedCount}");
            }
            facts["realized"] = realized;
            if(!accessibility.HighContrast)
            {
                var iconTimer = Stopwatch.StartNew();
                while(!Rows.HasImage(1) && iconTimer.ElapsedMilliseconds < 3000) await Task.Delay(50);
                Check(Rows.HasImage(1) && !Rows.HasImage(0), "local app icon failed or reached a recycled row");
                facts["localIcon"] = true;
            }
            var refreshed = fixture.Select(row => row with { Payload = new object() }).ToArray();
            refreshed[1] = refreshed[1] with { Enabled = true, IconLocation = null };
            snapshot = refreshed;
            await QueueFilter(visit, false);
            await Task.Delay(200);
            Check(!Rows.HasImage(1), "old icon survived refresh");
            var button = Rows.RealizedToggle(1);
            Check(button is { IsEnabled: true } && Rows.RealizedToggle(0) is { IsEnabled: false }, "recycled toggle state");
            expectedClick = refreshed[1];
            var peer = new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(120);
            expectedClick = null;
            Check(explicitRequests == 1 && clicks == 0, "toggle did not dispatch the current row exactly once");
            facts["fixtureToggleRequests"] = explicitRequests;
            StatusFilter.SelectedIndex = (int)MenuFilter.Unknown;
            await latestFilter;
            Check(visibleRows.Count == 250 && visibleRows.All(x => !x.CanToggle), "unknown filter");
            facts["unknownRows"] = visibleRows.Count;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(670, 610));
            await Task.Delay(280);
            await ScreenshotAsync("narrow");
            Check(Nav.DisplayMode != NavigationViewDisplayMode.Minimal || Heading.Margin.Left >= 88, "Minimal navigation overlaps heading");
            facts["narrowWidthDip"] = Root.ActualWidth;
            Check(writes == 0 && clicks == 0 && ChangeHistory.ReadProtectionHistory().Entries.Length == 0, "unexpected action on binding");
            facts["writes"] = writes;
            facts["unexpectedToggleRequests"] = clicks;
            facts["passed"] = true;
        }
        catch(Exception ex)
        {
            facts["passed"] = false;
            facts["failure"] = ex.ToString();
        }
        finally
        {
            WindowDialog.InspectAndDismiss = null;
            ChangeHistory.Changed -= Count;
            File.WriteAllText(Path.Combine(folder, "ui-results.json"), JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }));
            Close();
        }

        async Task CheckScanAsync(MenuRequest request)
        {
            // Dispatcher callbacks measure responsiveness of the window during enumeration, not GPU frames.
            var watch = Stopwatch.StartNew();
            var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            int callbacks = 0;
            long previous = 0, longest = 0;
            pulse.Tick += (_, _) =>
            {
                long now = watch.ElapsedMilliseconds;
                longest = Math.Max(longest, now - previous);
                previous = now;
                ++callbacks;
            };
            pulse.Start();
            try { await NavigateAsync(request); }
            finally { pulse.Stop(); }
            long elapsed = watch.ElapsedMilliseconds;
            facts["scanDispatcherTicks"] = callbacks;
            facts["scanMaxIntervalMs"] = Math.Max(longest, elapsed - previous);
            Check(elapsed < 1000 || callbacks > 0, "UI dispatcher blocked throughout global enumeration");
        }

        async Task CancelAsync(Func<Task<bool>> open, string id)
        {
            int count = dialogs.Count;
            bool committed = await open();
            Check(!committed && dialogs.Count == count + 1, $"{id} did not cancel one dialog");
        }

        bool busyError() => lastLoadError != null || Notice.IsOpen && Notice.Severity == InfoBarSeverity.Error;
        static void Check(bool condition, string message) { if(!condition) throw new InvalidOperationException(message); }
        async Task ScreenshotAsync(string name)
        {
            await Task.Delay(200);
            var bitmap = new RenderTargetBitmap();
            // RenderTargetBitmap omits the system backdrop. Use the themed fallback just for the PNG.
            var original = BackdropFallback.Visibility;
            try
            {
                BackdropFallback.Visibility = Visibility.Visible;
                Root.UpdateLayout();
                await bitmap.RenderAsync(Root);
            }
            finally { BackdropFallback.Visibility = original; }
            var pixels = await bitmap.GetPixelsAsync();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight,
                96, 96, pixels.ToArray());
            await encoder.FlushAsync();
            stream.Seek(0);
            using var output = File.Create(Path.Combine(folder, name + ".png"));
            await stream.AsStreamForRead().CopyToAsync(output);
        }
    }
}
