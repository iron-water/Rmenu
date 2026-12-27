using Rmemu.Methods;
using System.Collections.Generic;
using static Rmemu.WinUI.Texts;
using Labels = Rmemu.Methods.AppString.SideBar;

namespace Rmemu.WinUI;

internal sealed record Route(string Id, string Group, string Name, int ClassicGroup, int ClassicIndex, string DefaultArgument = null)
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
        yield return new("Home", "Home", AppString.W("Overview"), -1, 0);
        yield return new("File", "Menus", Labels.File, 0, 0);
        yield return new("Folder", "Menus", Labels.Folder, 0, 1);
        yield return new("Directory", "Menus", Labels.Directory, 0, 2);
        yield return new("Background", "Menus", Labels.Background, 0, 3);
        yield return new("Desktop", "Menus", Labels.Desktop, 0, 4);
        yield return new("Drive", "Menus", Labels.Drive, 0, 5);
        yield return new("AllObjects", "Menus", Labels.AllObjects, 0, 6);
        yield return new("Computer", "Menus", Labels.Computer, 0, 7);
        yield return new("RecycleBin", "Menus", Labels.RecycleBin, 0, 8);
        yield return new("Library", "Menus", Labels.Library, 0, 9);
        yield return new("ShellNew", "Menus", Labels.New, 0, 11);
        yield return new("SendTo", "Menus", Labels.SendTo, 0, 12);
        yield return new("OpenWith", "Menus", Labels.OpenWith, 0, 13);
        yield return new("WinX", "Menus", Labels.WinX, 0, 15);
        yield return new("CustomExtension", "Types", Labels.CustomExtension, 1, 4, ".txt");
        yield return new("PerceivedType", "Types", Labels.PerceivedType, 1, 5, "Text");
        yield return new("DirectoryType", "Types", Labels.DirectoryType, 1, 6, "Document");
        yield return new("LnkFile", "Types", Labels.LnkFile, 1, 0);
        yield return new("UwpLnk", "Types", Labels.UwpLnk, 1, 1);
        yield return new("ExeFile", "Types", Labels.ExeFile, 1, 2);
        yield return new("UnknownType", "Types", Labels.UnknownType, 1, 8);
        yield return new("Analyze", "Analyze", Labels.MenuAnalysis, 1, 9);
        yield return new("Global", "Global", Pick("全局搜索", "Search all"), -1, 0);
        yield return new("Modern", "Modern", AppString.W("ModernExtensions"), -2, 0);
        yield return new("EnhanceMenu", "Rules", Labels.EnhanceMenu, 2, 0);
        yield return new("DetailedEdit", "Rules", Labels.DetailedEdit, 2, 1);
        yield return new("DragDrop", "Advanced", Labels.DragDrop, 2, 3);
        yield return new("CommandStore", "Advanced", Labels.PublicReferences, 2, 4);
        yield return new("CustomRegPath", "Advanced", Labels.CustomRegPath, 2, 5, @"HKEY_CLASSES_ROOT\Directory");
        yield return new("GuidBlocked", "Advanced", Labels.GuidBlocked, 2, 7);
        yield return new("IE", "Advanced", Labels.IEMenu, 2, 8);
        yield return new("Guard", "Guard", AppString.W("Guard"), -4, 0);
        yield return new("History", "History", AppString.W("ChangeHistory"), -3, 0);
        yield return new("Settings", "Settings", Labels.AppSetting, 4, 0);
        yield return new("Languages", "Settings", Labels.AppLanguage, 4, 1);
        yield return new("Dictionaries", "Settings", Labels.Dictionaries, 4, 2);
        yield return new("About", "Settings", Labels.AboutApp, 4, 3);
    }
}
