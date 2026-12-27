using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Regression;

internal static class AnalysisChecks
{
    internal static void Run()
    {
        var common = new MenuEntry("shell:common", "Open", "Common verb", @"HKCR\AllFilesystemObjects\shell\open",
            true, Target: new ShellTarget(@"HKEY_CLASSES_ROOT\AllFilesystemObjects\shell\open"), SearchText: "original-term");
        var special = new MenuEntry("special:one", "Open", "Special verb", "special source", false,
            Action: "special", Payload: new object());
        var modern = new ModernExtensionEntry { ItemTypes = ".TXT, .png, Directory" };
        var calls = new List<(string Scene, string Argument)>();
        IReadOnlyList<MenuEntry> Load(string scene, string arg, CancellationToken token)
        {
            calls.Add((scene, arg));
            return scene switch
            {
                "AllObjects" => [common, new("uwp:shared", "Open", "UWP", "packaged class", ReadOnlyReason: "package")],
                "Modern" => [common with { SearchText = "modern-term", Subtitle = "modern-detail", Payload = modern,
                        Target = new ShellTarget(common.Target.RegPath.ToUpperInvariant()) },
                    new("modern:coverage", "Coverage", "Partial", "manifest scan", ReadOnlyReason: "incomplete"),
                    new("error:module", "Unavailable", "Unreadable", "module", ReadOnlyReason: "denied"),
                    new("modern:image", "Open", "PNG declaration", "manifest.xml", ReadOnlyReason: "package",
                        Payload: new ModernExtensionEntry { ItemTypes = ".PNG, .txtx" }),
                    new("modern:background", "Background", null, "manifest.xml", ReadOnlyReason: "package",
                        Payload: new ModernExtensionEntry { ItemTypes = @"Directory\Background" })],
                "ShellNew" or "SendTo" => [special],
                "PerceivedType" when arg == "Text" => [common with { Id = "custom:.txt" }],
                "CustomExtension" => [common with { Id = "custom:" + arg }],
                "File" or "Folder" or "Directory" or "Drive" or "ExeFile" or "LnkFile" or "UnknownType" or "CustomRegPath"
                    => [common with { Id = scene }],
                _ => []
            };
        }

        IReadOnlyList<MenuEntry> Select(params string[] paths)
        {
            calls.Clear();
            return AnalysisCatalog.Analyze(paths, default,
                path => path switch { @"C:\" or @"C:\docs" => true, @"C:\missing" => throw new IOException("missing"), _ => false },
                path => path == @"C:\docs.lnk" ? @"C:\docs" : @"C:\app.exe",
                type => type switch
                {
                    ".txt" => new("txtfile", "Text"), ".png" => new("pngfile", "Image"),
                    ".mp4" => new(@"Applications\mpv.exe", "Video"), "." => default, _ => new(type + "file", null)
                }, Load);
        }

        var single = Select(@"C:\a.txt");
        Check(single.Single(r => r.Id == "custom:.txt").CanToggle && single.All(r => r.Id != "modern:image"),
            "Single-file analysis must merge exact modern item types without treating .txtx as .txt.");
        var same = Select(@"C:\a.txt", @"C:\b.TXT", @"c:\A.txt");
        Check(same.Single(r => r.Id == "custom:.txt") is { CanToggle: true } txt && txt.Subtitle.Contains("2/2")
            && calls.Count(c => c.Scene == "CustomExtension") == 1,
            "A repeated path and aliases of the same registration must not inflate the selection count.");

        var mixed = Select(@"C:\a.txt", @"C:\b.PNG", @"C:\docs");
        var merged = mixed.Single(r => r.Id == common.Id);
        Check(merged.CanToggle && merged.Subtitle.Contains("3/3") && merged.Subtitle.Contains(".txt")
            && merged.Subtitle.Contains(".png") && merged.Subtitle.Contains("目录") && merged.Source == common.Source
            && ReferenceEquals(merged.Target, common.Target) && ReferenceEquals(merged.Payload, modern)
            && merged.SearchText.Contains("original-term") && merged.SearchText.Contains("modern-term")
            && merged.SearchText.Contains("modern-detail"),
            "Classic and modern aliases must keep their identity, source, operation and search evidence.");
        Check(mixed.Single(r => r.Id == "File").Subtitle.Contains("2/3")
            && mixed.Single(r => r.Id == "custom:.txt").Subtitle.Contains("1/3")
            && mixed.Any(r => r.Id == "custom:.png") && mixed.Any(r => r.Id == "Directory")
            && mixed.Where(r => r.Id != common.Id).All(r => !r.CanToggle && !string.IsNullOrEmpty(r.ReadOnlyReason)),
            "All selected kinds must contribute candidates, with partial matches explicitly read-only.");
        Check(mixed.Single(r => r.Id == "modern:image") is { Source: "manifest.xml", ReadOnlyReason: "package" }
            && mixed.All(r => r.Id != "modern:background") && calls.Count(c => c.Scene == "Modern") == 1,
            "The modern snapshot is read once, preserves original restrictions and excludes directory backgrounds.");
        Check(mixed.Single(r => r.Id == "modern:coverage").ReadOnlyReason == "incomplete"
            && mixed.Single(r => r.Id == "error:module").ReadOnlyReason == "denied"
            && mixed.Single(r => r.Id == "uwp:shared").Source == "packaged class",
            "Coverage warnings, unreadable sources and same-title UWP declarations must survive modern type filtering.");
        var reverse = Select(@"C:\docs", @"C:\b.png", @"C:\a.txt");
        Check(mixed.Select(r => r.Id).Order().SequenceEqual(reverse.Select(r => r.Id).Order()),
            "Changing the primary selection must not lose or rename registrations with identical titles.");

        var links = Select(@"C:\docs.lnk", @"C:\app.LNK");
        Check(links.Single(r => r.Id == "LnkFile").CanToggle
            && links.Single(r => r.Id == "Directory") is { CanToggle: false } folder && folder.Subtitle.Contains("快捷方式目标")
            && !links.Single(r => r.Id == "ExeFile").CanToggle,
            "Shortcuts keep their own registrations and distinguish indirect directory and executable targets.");
        Check(Select(@"C:\", @"C:\README").Any(r => r.Id == "Drive") && calls.Any(c => c.Scene == "UnknownType"),
            "Drive roots and extensionless files have distinct registration sources.");
        Check(Select(@"C:\clip.mp4").Any(r => r.Id == "CustomRegPath") && calls.All(c => c.Scene != "UnknownType"),
            "An Applications association is a known file type.");
        var unreadable = Select(@"C:\missing", @"C:\a.txt");
        Check(unreadable.Single(r => r.Id == common.Id).ReadOnlyReason != null
            && unreadable.Any(r => r.Source == @"C:\missing" && !r.CanToggle),
            "An unreadable path must neither hide the next path nor silently reduce the multi-selection.");

        calls.Clear();
        var global = AnalysisCatalog.All(false, [".txt", ".TXT", "Image", "Directory.Document"], Load, default);
        var action = global.Single(r => r.Id == special.Id);
        Check(action.CanToggle && action.Action == special.Action && ReferenceEquals(action.Payload, special.Payload)
            && action.SearchText.Contains("ShellNew") && action.SearchText.Contains("SendTo") && action.Source == special.Source,
            "Global search must preserve a special action and combine its source scenes without changing its ID.");
        string[] advanced = ["IE", "GuidBlocked", "DragDrop", "CommandStore", "CustomRegPath", "DetailedEdit", "EnhanceMenu"];
        Check(calls.All(c => !advanced.Contains(c.Scene)) && calls.Count(c => c.Scene == "CustomExtension") == 1
            && calls.Contains(("DirectoryType", "Directory.Document")) && calls.Contains(("PerceivedType", "Image")),
            "Global search respects the advanced setting and enumerates each file type once.");
        calls.Clear();
        AnalysisCatalog.All(true, [], Load, default);
        Check(advanced.All(scene => calls.Any(c => c.Scene == scene)), "Advanced scenes must be searchable when enabled.");

        var ambiguous = AnalysisCatalog.All(false, [], (scene, arg, token) => scene switch
        {
            "File" => [common, special, common with { Id = "different-handler" }],
            "Directory" => [common with { Enabled = false }, special with { Payload = new object() },
                common with { Id = "different-handler", Target = new ShellTarget(common.Target.RegPath, Guid.NewGuid()) }],
            _ => []
        }, default);
        Check(ambiguous.Count == 3 && ambiguous.All(r => !r.CanToggle && !string.IsNullOrEmpty(r.ReadOnlyReason)),
            "Conflicting states or action targets sharing an ID must never become actionable by order of discovery.");

        using var stop = new CancellationTokenSource();
        int reads = 0;
        try
        {
            AnalysisCatalog.All(true, [], (scene, arg, token) => { reads++; stop.Cancel(); return []; }, stop.Token);
            throw new InvalidOperationException("Global search ignored cancellation.");
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested && reads == 1) { }
        try
        {
            AnalysisCatalog.Analyze([], stop.Token);
            throw new InvalidOperationException("Analysis ignored pre-cancellation.");
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
    }

    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
}
