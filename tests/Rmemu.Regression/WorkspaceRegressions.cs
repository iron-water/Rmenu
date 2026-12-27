using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using System;
using System.Linq;

internal static partial class Program
{
    // Window sizing, Composition transitions and editor keyboard/accessibility behavior belong
    // in the WinUI desktop checks. The headless runner never creates a window or reports those as passed.
    private static void CoreIsHeadless()
    {
        var core = typeof(ChangeHistory).Assembly;
        Check(core.GetName().Name == "Rmemu.Core" && core.EntryPoint == null && typeof(MenuWorkspace).Assembly == core,
            "the workspace and journal share the headless core library");
        string[] forbidden = { "System.Windows.Forms", "System.Drawing.Common", "PresentationCore", "PresentationFramework",
            "Microsoft.WinUI", "Microsoft.UI.Xaml", "Microsoft.WindowsAppSDK", "Rmemu.WinUI", "Rmemu.Controls", "Rmemu.Ui" };
        bool IsUiName(string name) => forbidden.Any(prefix => name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal));
        var dependencies = core.GetReferencedAssemblies().Select(reference => reference.Name)
            .Where(name => name == "Rmemu" || IsUiName(name)).ToArray();
        Check(dependencies.Length == 0, "core has no UI assembly references" + (dependencies.Length == 0 ? "" : ": " + string.Join(", ", dependencies)));
        var controls = core.DefinedTypes.Select(type => type.FullName)
            .Where(name => name == "Rmemu.MainForm" || IsUiName(name)).ToArray();
        Check(controls.Length == 0, "core contains no legacy controls or host views" + (controls.Length == 0 ? "" : ": " + string.Join(", ", controls)));
    }

    private static void WorkspaceRegressions()
    {
        var journal = ChangeHistory.ReadProtectionHistory();
        var rows = Enumerable.Range(0, 1000).Select(i => new MenuEntry("id/" + i, "Shared title", "Word " + i,
            "Test", i % 4 == 0 ? null : i % 2 == 0, i % 4 == 0 ? "Conflict" : null, SearchText: "Provider", Action: "special")).ToArray();
        void AssertThat(bool good, string text) { if(!good) throw new InvalidOperationException(text); }
        AssertThat(MenuWorkspace.Filter(rows, "tItLe PROVIDER", MenuFilter.Unknown, false).Count == 250, "Unknown rows missing");
        AssertThat(MenuWorkspace.Filter(rows, "", MenuFilter.ReadOnly, false).Count == 250, "Read-only rows missing");
        AssertThat(MenuWorkspace.Filter(rows, "", MenuFilter.All, true).Count == 500, "Hidden row filtering");
        AssertThat(MenuWorkspace.Filter(rows, "", MenuFilter.Disabled, true).Count == 500, "Explicit disabled view");
        AssertThat(MenuWorkspace.Filter(rows, "word 999", MenuFilter.All, false).Single().Id == "id/999", "Lost stable row identity");
        AssertThat(!rows[0].CanToggle && !(rows[2] with { ReadOnlyReason = "conflict" }).CanToggle, "Unknown target was editable");
        using var pages = new PageLifetime();
        var a = pages.Begin();
        var b = pages.Begin();
        var retry = pages.Begin();
        AssertThat(!pages.Owns(a) && !pages.Owns(b) && pages.Owns(retry), "Navigation generation reused");
        bool canceled = false;
        try { MenuWorkspace.Filter(rows, "filter", MenuFilter.All, false, a.Token); }
        catch(OperationCanceledException) { canceled = true; }
        AssertThat(canceled && a.Token.IsCancellationRequested && b.Token.IsCancellationRequested, "Stale query was not canceled");
        pages.Dispose();
        AssertThat(!pages.Owns(retry) && retry.Token.IsCancellationRequested, "Closed window accepted results");
        foreach(string template in AppConfig.EngineUrlsDic.Values)
            AssertThat(MenuWorkspace.TrySearchAddress(template, "A & B#1", out var url) && url.Query.Contains("A%20%26%20B%231")
                && url.Fragment == "", "Search escapes the full query");
        foreach(string template in new[] { "file:///D:/test/%s", "https://%s.example/", "https://x@host/?q=%s", "https://example/", "cmd:%s" })
            AssertThat(!MenuWorkspace.TrySearchAddress(template, "item", out _), "Invalid search template accepted");
        const string product = @"C:\test\Rmemu.exe";
        AssertThat(SingleInstance.SameInstall(product, @"c:\TEST\RMEMU.EXE")
            && !SingleInstance.SameInstall(product, @"D:\test\Rmemu.exe")
            && !SingleInstance.SameInstall(product, @"C:\test\Rmemu.WinUI.exe"), "Restart identity is limited to the single host");
        string mutex = SingleInstance.MutexName(product, @"C:\test\Config");
        AssertThat(mutex == SingleInstance.MutexName(product, @"c:\TEST\config\"), "Production instances share the config mutex");
        AssertThat(mutex != SingleInstance.MutexName(product, @"C:\user\config"), "Different data directories must be isolated");
        AssertThat(ChangeHistory.ReadProtectionHistory().Entries.SequenceEqual(journal.Entries), "Loading and filtering wrote history");
    }
}
