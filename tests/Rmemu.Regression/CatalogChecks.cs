using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Regression;

internal static class CatalogChecks
{
    internal static void Run()
    {
        Check(ShellCatalog.IsTypeName("MAPI/IPM.Note.Read", false) && ShellCatalog.IsTypeName("custom/subtype", false),
            "A literal slash in a SystemFileAssociations key is not a registry separator.");
        foreach(string invalid in new[] { @"MAPI\shell", "MAPI/../shell", "MAPI//Note", "MAPI/\0Note", "/Note", "Note/", "C:/file" })
            Check(!ShellCatalog.IsTypeName(invalid, false), "Invalid type accepted: " + invalid);
        Check(!ShellCatalog.IsTypeName("MAPI/Folder", true) && !DictionarySafety.IsSafeKeyName("MAPI/Folder"),
            "Read-only type lookup must not relax extension or dictionary validation.");
        var invalidRows = ShellCatalog.Load("PerceivedType", @"MAPI\shell", CancellationToken.None);
        Check(invalidRows.Single() is { CanToggle: false, Target: null } error && error.Id.StartsWith("error:")
            && ShellCatalog.IsReadError(new UnauthorizedAccessException()) && ShellCatalog.IsReadError(new IOException())
            && !ShellCatalog.IsReadError(new OperationCanceledException()), "Errors must stay visible and cancellation must propagate.");

        Check(ShellLabels.Caption("搜索(&F)...", true) == "搜索..." && ShellLabels.Caption("Git Ba&sh", true) == "Git Bash"
            && ShellLabels.Caption("&Open && edit", true) == "Open & edit" && ShellLabels.Caption("R&D") == "R&D",
            "Shell mnemonics must not leak into menu titles or alter literal provider names.");
        Check(ShellLabels.TryParseIcon("\"%SystemRoot%\\System32\\shell32.dll\",-17", out var file, out var index)
            && Path.IsPathFullyQualified(file) && index == -17, "Quoted icon path and signed ID");
        foreach(var invalid in new[] { @"\\server\share\remote.ico", @"\\?\C:\x.exe", @"C:\app.exe /x", "cmd.exe", @"C:\x.exe,-2147483648",
            @"C:\app.lnk", @"C:\x.dll:hidden.ico", @"C:\a\..\x.ico", "%1", @"C:\folder\test.dll,1,2" })
            Check(!ShellLabels.TryParseIcon(invalid, out _, out _), "Invalid icon location was accepted");
        CheckAliases();
    }

    private static void CheckAliases()
    {
        Check(typeof(ShellLabels).Assembly.GetManifestResourceNames().Contains("Rmemu.Workspace.MenuAliases.xml"),
            "Menu aliases must be embedded in the catalog assembly.");
        static ModernExtensionEntry Package(string identity, string publisher, string verb)
        {
            var id = new Guid("11111111-2222-3333-4444-555555555555");
            return new ModernExtensionEntry
            {
                Name = verb, ClassId = id, IsPackaged = true, ItemTypes = "Directory", Package = "Localized title",
                RegistryPath = $@"HKEY_CLASSES_ROOT\PackagedCom\Package\{identity}_99.0.0.0_arm64__{publisher}\Class\{id:B}",
                ManifestPath = "AppxManifest.xml", BlockingNote = "Package declaration"
            };
        }
        var command = Package("OpenAI.Codex", "2p2nqsd0c76g0", "OpenProjectInCodex");
        var row = ShellCatalog.ManifestEntry(command, "Directory", null, "zh-CN");
        Check(row.Title == "Open project in ChatGPT" && row.Subtitle.Contains(command.Name)
            && row.SearchText.Contains(command.Name) && row.Id == $"modern:{command.RegistryPath}|{command.Name}"
            && row.Source == command.ManifestPath && ReferenceEquals(row.Payload, command)
            && !row.CanToggle && row.Enabled == null && row.Target == null && row.ReadOnlyReason == command.BlockingNote,
            "An alias may only label the existing read-only declaration, retaining verb, identity, evidence and type filter.");
        Check(row.SearchText.Contains("在 ChatGPT 中打开项目"), "Search keywords must supplement untranslated product titles.");
        var terminal = Package("Microsoft.WindowsTerminal", "8wekyb3d8bbwe", "OpenTerminalHere");
        foreach(string language in new[] { "zh-CN", "en-US", "fr-FR", "zh-TW" })
        {
            var fallback = ShellCatalog.ManifestEntry(terminal, "Directory", " ", language);
            var localized = ShellCatalog.ManifestEntry(terminal, "Directory", "Localized command", language);
            string expected = language is "zh-CN" or "zh-TW" ? "在终端中打开" : "Open in Terminal";
            Check(fallback.Title == expected && localized.Title == "Localized command" && localized.Id == fallback.Id,
                "Resource priority or language fallback changed the declaration identity or label for " + language);
            foreach(string term in new[] { "在终端中打开", "Open in Terminal", terminal.Name, "Localized command" })
                Check(MenuWorkspace.Filter([localized], term, MenuFilter.All, false).Single() == localized,
                    "A translated term, verb ID or resource did not match: " + term);
        }
        foreach(var other in new[] { Package("OpenAI.Codex", "other", command.Name),
            Package("Other", "2p2nqsd0c76g0", command.Name), Package("OpenAI.Codex", "2p2nqsd0c76g0", "AnotherVerb") })
            Check(ShellLabels.ManifestAlias(other, "zh-CN") == default, "An unrelated declaration inherited the wrong alias.");
        command.IsPackaged = false;
        Check(ShellLabels.ManifestAlias(command, "en-US") == default, "Registry verbs must not inherit package aliases.");
        command.IsPackaged = true;
        command.ClassId = new Guid("88888888-2222-3333-4444-555555555555");
        Check(ShellLabels.ManifestAlias(command, "zh-CN") == default, "The declaration and registry class must agree.");
        command.ClassId = Guid.Empty;
        Check(ShellLabels.ManifestAlias(command, "zh-CN") == default, "Empty class IDs must not receive aliases.");

        var powerToys = Package("Microsoft.PowerToys.NewPlusContextMenu", "8wekyb3d8bbwe", "NewPlusCommand");
        Check(ShellLabels.ManifestAlias(powerToys, "zh-CN").Title == "新建+"
            && ShellLabels.ManifestAlias(powerToys, "en-US").Title == "New+"
            && ShellLabels.ManifestAlias(Package("ThunderExt2", "k7m1ax7k3rjhr", "UploadToThunder"), "zh-CN").Title == "上传到迅雷云盘"
            && ShellLabels.ManifestAlias(Package("WinRAR.ShellExtension", "d9ma7nkbkv4rp", "ATopItemWinRAR"), "zh-CN").Title == "WinRAR"
            && ShellLabels.ManifestAlias(Package("io.appmakes.typora.shell", "gch7g208myg82", "OpenInTypora"), "zh-CN").Title == "Open in Typora",
            "Expected folder menu aliases were lost.");
        var defender = new Guid("09a47860-11b0-4da5-afa5-26d86198a780");
        var zh = ShellLabels.HandlerAlias(defender, "zh-CN");
        var en = ShellLabels.HandlerAlias(defender, "de-DE");
        Check(zh.Title == "使用 Microsoft Defender 扫描…" && en.Title == "Scan with Microsoft Defender…"
            && en.SearchText.Contains(zh.Title) && zh.SearchText.Contains(en.Title)
            && ShellLabels.HandlerAlias(Guid.Empty, "zh-CN") == default,
            "Classic handler aliases must match a real CLSID and preserve search terms across languages.");
    }

    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
}
