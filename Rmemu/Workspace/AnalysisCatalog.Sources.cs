using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace Rmemu.Workspace;

internal static partial class AnalysisCatalog
{
    private static bool IsReadError(Exception ex) => ex is COMException || ShellCatalog.IsReadError(ex);

    private static Association ReadAssociation(string extension)
    {
        using var key = Registry.ClassesRoot.OpenSubKey(extension);
        string perceived = key?.GetValue("PerceivedType") as string;
        // FileExtension.GetOpenMode deliberately excludes Applications\*.exe associations.
        const string prefix = @"Applications\";
        string choice = Registry.GetValue($@"{FileExtension.FILEEXTSPATH}\{extension}\UserChoice", "ProgId", null) as string;
        if(choice?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true && choice.Length <= 255
            && choice.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && DictionarySafety.IsSafeKeyName(choice[prefix.Length..]))
        {
            using var application = Registry.ClassesRoot.OpenSubKey(choice);
            if(application != null) return new Association(choice, perceived);
        }
        return new Association(FileExtension.GetOpenMode(extension), perceived);
    }

    // Platform.ShellLink.Load requests STGM_READWRITE. Read only the saved path, never Resolve or Save a link.
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkObject { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int capacity, IntPtr data, uint flags);
    }

    private static string ReadShortcut(string path)
    {
        const int StgmRead = 0;
        const uint SlgpRawPath = 4;
        var link = (IShellLinkW)new ShellLinkObject();
        try
        {
            ((IPersistFile)link).Load(path, StgmRead);
            var buffer = new StringBuilder(32768);
            link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, SlgpRawPath);
            string target = Environment.ExpandEnvironmentVariables(buffer.ToString());
            // A shortcut is untrusted. Do not follow it onto a remote share or into a device namespace.
            return target.StartsWith(@"\\", StringComparison.Ordinal) ? null : target;
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    internal static IReadOnlyList<MenuEntry> All(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return All(AppConfig.ShowAdvancedTools, RegisteredTypes(token), Load, token);

        static IReadOnlyList<MenuEntry> Load(string scene, string argument, CancellationToken token) => scene switch
        {
            "ShellNew" or "SendTo" or "OpenWith" or "WinX" or "GuidBlocked" or "IE" => SpecialCatalog.Load(scene, token),
            "EnhanceMenu" or "DetailedEdit" => RuleCatalog.Load(scene, token),
            _ => ShellCatalog.Load(scene, argument, token)
        };
    }

    private static IEnumerable<string> RegisteredTypes(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var root = Registry.ClassesRoot.OpenSubKey("SystemFileAssociations");
        if(root != null)
            foreach(string type in root.GetSubKeyNames())
            {
                token.ThrowIfCancellationRequested();
                yield return type;
            }
        token.ThrowIfCancellationRequested();
        foreach(string name in Registry.ClassesRoot.GetSubKeyNames())
        {
            token.ThrowIfCancellationRequested();
            if(name.StartsWith('.') && name.Length > 1) yield return name;
        }
    }

    internal static IReadOnlyList<MenuEntry> All(bool advanced, IEnumerable<string> registeredTypes, Loader load,
        CancellationToken token)
    {
        var results = new Results(token);
        void Scene(string scene, string label, string argument = null)
        {
            foreach(var row in results.Read(load, scene, argument)) results.Add(row, label, scene);
        }

        Scene("File", "文件");
        Scene("Folder", "文件夹");
        Scene("Directory", "目录");
        Scene("Background", "目录背景");
        Scene("Desktop", "桌面背景");
        Scene("Drive", "驱动器");
        Scene("AllObjects", "所有文件系统对象");
        Scene("Computer", "此电脑");
        Scene("RecycleBin", "回收站");
        Scene("Library", "库");
        Scene("ExeFile", "程序 .exe");
        Scene("LnkFile", "快捷方式 .lnk");
        Scene("UwpLnk", "UWP 快捷方式");
        Scene("UnknownType", "未知格式");
        Scene("Modern", "现代扩展");
        Scene("ShellNew", "新建");
        Scene("SendTo", "发送到");
        Scene("OpenWith", "打开方式");
        Scene("WinX", "Win+X");
        if(advanced)
        {
            Scene("DragDrop", "拖放");
            Scene("CommandStore", "公共引用");
            // Match the default advanced route. A user-entered registry path belongs only to its own request.
            Scene("CustomRegPath", "自定义注册表路径", @"HKEY_CLASSES_ROOT\Directory");
            Scene("IE", "IE 菜单");
            Scene("GuidBlocked", "屏蔽列表");
            Scene("EnhanceMenu", "增强菜单");
            Scene("DetailedEdit", "详细编辑");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".lnk", ".exe" };
        try
        {
            foreach(string type in registeredTypes)
            {
                token.ThrowIfCancellationRequested();
                if(!seen.Add(type)) continue;
                if(type.StartsWith('.')) Scene("CustomExtension", type, type);
                else if(type.StartsWith("Directory.", StringComparison.OrdinalIgnoreCase)) Scene("DirectoryType", type, type);
                else Scene("PerceivedType", type, type);
            }
        }
        catch(Exception ex) when(IsReadError(ex)) { results.Error("文件类型", ex); }
        return results.Finish();
    }
}
