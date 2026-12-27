using Rmemu.Methods;
using System.Collections.Generic;
using static Rmemu.WinUI.Texts;
using Labels = Rmemu.Methods.AppString.SideBar;

namespace Rmemu.WinUI;

internal sealed record Route(string Id, string Group, string Name, string DefaultArgument = null)
{
    internal bool HasArgument => DefaultArgument != null;
    internal bool IsMenu => Group is not ("Home" or "Guard" or "History" or "Settings");

    internal static IEnumerable<(string Group, string Title, string Glyph)> Groups()
    {
        yield return ("Home", AppString.W("Overview"), "\uE80F");
        yield return ("Menus", AppString.W("MenuManagement"), "\uE8FD");
        yield return ("Types", Pick("文件类型", "File types"), "\uE8A5");
        yield return ("Analyze", Labels.MenuAnalysis, "\uE9D9");
        yield return ("Global", Pick("全局搜索", "Search all"), "\uE721");
        yield return ("Modern", AppString.W("ModernExtensions"), "\uECA5");
        if(AppConfig.ShowAdvancedTools)
        {
            yield return ("Rules", AppString.W("MenuEnhancements"), "\uE945");
            yield return ("Advanced", Pick("高级工具", "Advanced"), "\uE90F");
        }
        yield return ("Guard", AppString.W("Guard"), "\uEA18");
        yield return ("History", AppString.W("ChangeHistory"), "\uE81C");
        yield return ("Settings", AppString.W("Settings"), "\uE713");
    }

    internal static IEnumerable<Route> All()
    {
        yield return new("Home", "Home", AppString.W("Overview"));
        yield return new("File", "Menus", Labels.File);
        yield return new("Folder", "Menus", Labels.Folder);
        yield return new("Directory", "Menus", Labels.Directory);
        yield return new("Background", "Menus", Labels.Background);
        yield return new("Desktop", "Menus", Labels.Desktop);
        yield return new("Drive", "Menus", Labels.Drive);
        yield return new("AllObjects", "Menus", Labels.AllObjects);
        yield return new("Computer", "Menus", Labels.Computer);
        yield return new("RecycleBin", "Menus", Labels.RecycleBin);
        yield return new("Library", "Menus", Labels.Library);
        yield return new("ShellNew", "Menus", Labels.New);
        yield return new("SendTo", "Menus", Labels.SendTo);
        yield return new("OpenWith", "Menus", Labels.OpenWith);
        yield return new("WinX", "Menus", Labels.WinX);
        yield return new("CustomExtension", "Types", Labels.CustomExtension, ".txt");
        yield return new("PerceivedType", "Types", Labels.PerceivedType, "Text");
        yield return new("DirectoryType", "Types", Labels.DirectoryType, "Document");
        yield return new("LnkFile", "Types", Labels.LnkFile);
        yield return new("UwpLnk", "Types", Labels.UwpLnk);
        yield return new("ExeFile", "Types", Labels.ExeFile);
        yield return new("UnknownType", "Types", Labels.UnknownType);
        yield return new("Analyze", "Analyze", Labels.MenuAnalysis);
        yield return new("Global", "Global", Pick("全局搜索", "Search all"));
        yield return new("Modern", "Modern", AppString.W("ModernExtensions"));
        yield return new("EnhanceMenu", "Rules", Labels.EnhanceMenu);
        yield return new("DetailedEdit", "Rules", Labels.DetailedEdit);
        yield return new("DragDrop", "Advanced", Labels.DragDrop);
        yield return new("CommandStore", "Advanced", Labels.PublicReferences);
        yield return new("CustomRegPath", "Advanced", Labels.CustomRegPath, @"HKEY_CLASSES_ROOT\Directory");
        yield return new("GuidBlocked", "Advanced", Labels.GuidBlocked);
        yield return new("IE", "Advanced", Labels.IEMenu);
        yield return new("Guard", "Guard", AppString.W("Guard"));
        yield return new("History", "History", AppString.W("ChangeHistory"));
        yield return new("Settings", "Settings", Labels.AppSetting);
        yield return new("Languages", "Settings", Labels.AppLanguage);
        yield return new("Dictionaries", "Settings", Labels.Dictionaries);
        yield return new("About", "Settings", Labels.AboutApp);
    }
}
