using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal static partial class Program
{
    /// <summary>Every workspace text key used in code exists in zh-CN and en-US with the same placeholders.</summary>
    private static void WorkspaceStringsAreComplete()
    {
        string root = Environment.GetEnvironmentVariable("RMEMU_REPO_ROOT");
        if(string.IsNullOrEmpty(root) || !File.Exists(System.IO.Path.Combine(root, "Rmemu.sln"))) root = FindRepositoryRoot();
        Check(root != null, "repository root found for localization check");
        var keyPattern = new Regex(@"AppString\.W\(\s*""(\w+)""\s*[,)]");
        var ternaryPattern = new Regex(@"AppString\.W\([^()""]*\?\s*""(\w+)""\s*:\s*""(\w+)""");
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach(string project in new[] { "Rmemu", "Rmemu.WinUI" })
        {
            var projectKeys = new HashSet<string>(StringComparer.Ordinal);
            string source = System.IO.Path.Combine(root, project);
            foreach(string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
            {
                string relative = System.IO.Path.GetRelativePath(source, file);
                if(relative.StartsWith(@"obj\", StringComparison.OrdinalIgnoreCase) || relative.StartsWith(@"bin\", StringComparison.OrdinalIgnoreCase)) continue;
                string text = File.ReadAllText(file);
                foreach(Match match in keyPattern.Matches(text)) projectKeys.Add(match.Groups[1].Value);
                foreach(Match match in ternaryPattern.Matches(text)) { projectKeys.Add(match.Groups[1].Value); projectKeys.Add(match.Groups[2].Value); }
            }
            Check(projectKeys.Count > 0, project + " uses localized workspace strings");
            keys.UnionWith(projectKeys);
        }
        foreach(string kind in Enum.GetNames<GuardChangeKind>()) keys.Add("GuardKind" + kind);
        var zh = new IniReader(new StringBuilder(Rmemu.Properties.Resources.AppLanguageDic));
        var en = new IniReader(System.IO.Path.Combine(root, "languages", "en-US.ini"));
        // The WinUI host consumes fewer literal keys than the retired controls. Check both full
        // dictionaries as well, including entries composed at runtime or used outside these projects.
        var defaults = zh.GetSectionKeys("Workspace");
        Check(defaults is { Length: > 250 }, "the embedded workspace dictionary retains its full key set");
        keys.UnionWith(defaults);
        keys.UnionWith(en.GetSectionKeys("Workspace") ?? Array.Empty<string>());
        var placeholder = new Regex(@"\{(\d+)\}");
        var missing = new List<string>();
        foreach(string key in keys)
        {
            string zhValue = zh.GetValue("Workspace", key), enValue = en.GetValue("Workspace", key);
            if(string.IsNullOrWhiteSpace(zhValue) || string.IsNullOrWhiteSpace(enValue)) { missing.Add(key); continue; }
            var zhSlots = placeholder.Matches(zhValue).Select(m => m.Value).Distinct().OrderBy(v => v);
            var enSlots = placeholder.Matches(enValue).Select(m => m.Value).Distinct().OrderBy(v => v);
            if(!zhSlots.SequenceEqual(enSlots)) missing.Add(key + " (placeholders differ)");
        }
        Check(missing.Count == 0, "every workspace key exists in zh-CN and en-US with matching placeholders"
            + (missing.Count == 0 ? "" : ": " + string.Join(", ", missing)));
        string bundled = File.ReadAllText(System.IO.Path.Combine(root, "languages", "zh-CN.ini")).Replace("\r\n", "\n").TrimStart('\uFEFF');
        string embedded = Rmemu.Properties.Resources.AppLanguageDic.Replace("\r\n", "\n").TrimStart('\uFEFF');
        Check(bundled == embedded, "languages/zh-CN.ini matches the embedded default dictionary");
        Check(!AppString.W("Overview").StartsWith("[", StringComparison.Ordinal), "workspace lookup resolves a known key");
        Check(AppString.W("NoSuchWorkspaceKey") == "[Workspace.NoSuchWorkspaceKey]", "missing workspace key is visible instead of blank");
        Check(AppString.W("FilterResult", 3, 9).Contains("3") && AppString.W("FilterResult", 3, 9).Contains("9"), "workspace format strings receive arguments");
    }
}
