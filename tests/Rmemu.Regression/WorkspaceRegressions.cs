using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using System;
using System.Linq;
using System.Threading;

internal static partial class Program
{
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
        var classic = @"C:\test\Rmemu.exe";
        var modern = @"C:\test\Rmemu.WinUI.exe";
        AssertThat(SingleInstance.SameInstall(classic, modern) && !SingleInstance.SameInstall(classic, @"D:\test\Rmemu.exe"), "Restart identity");
        AssertThat(SingleInstance.MutexName(classic, @"C:\test\Config") == SingleInstance.MutexName(modern, @"c:\TEST\config\"), "Production instances share the config mutex");
        AssertThat(SingleInstance.MutexName(modern, @"C:\user\config") != SingleInstance.MutexName(classic, @"C:\test\config"), "Different data directories must be isolated");
        AssertThat(SingleInstance.TryGetClassicRoute(new[] { classic, "--classic", "0", "15" }, out _, out _)
            && !SingleInstance.TryGetClassicRoute(new[] { classic, "--classic", "4", "99" }, out _, out _), "Invalid classic navigation");
        AssertThat(ChangeHistory.ReadProtectionHistory().Entries.SequenceEqual(journal.Entries), "Loading and filtering wrote history");
    }
}
