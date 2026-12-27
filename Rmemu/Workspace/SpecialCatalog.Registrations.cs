using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace Rmemu.Workspace;

internal static partial class SpecialCatalog
{
    private const string NewOrder = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew";
    private const string InternetExplorer = @"HKEY_CURRENT_USER\Software\Microsoft\Internet Explorer";
    private static readonly string[] TemplateValues = { "NullFile", "Data", "FileName", "Directory", "Command" };

    private static bool HasTemplate(RegistryKey key) => key != null && key.GetValueNames().Any(name => TemplateValues.Contains(name, Names));

    private static void LoadShellNew(List<MenuEntry> rows, CancellationToken token)
    {
        string[] order = null;
        ReadItem(rows, NewOrder, () =>
        {
            using RegistryKey key = RegistryEx.GetRegistryKey(NewOrder);
            bool locked = key != null && key.GetAccessControl(AccessControlSections.Access)
                .GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<RegistryAccessRule>()
                .Any(rule => rule.AccessControlType == AccessControlType.Deny
                    && ((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.WorldSid));
            if(locked) order = key.GetValue("Classes") as string[];
            rows.Add(Row(NewOrder, AppString.Other.LockNewMenu ?? "锁定新建菜单并启用排序功能",
                locked && order == null ? "排序列表不可读，以下列出已注册的模板" : "Classes", NewOrder, locked,
                reason: "锁定和排序需要同时修改访问权限与顺序，目前无法安全撤销。"));
        });

        var afterSeparator = new List<MenuEntry>();
        IEnumerable<string> extensions = order ?? Registry.ClassesRoot.GetSubKeyNames().Prepend("Folder");
        foreach(string extension in extensions.Distinct(Names))
        {
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(extension) || extension.Contains('\\') || extension.Length > 255) continue;
            if(!extension.StartsWith('.') && !Names.Equals(extension, "Folder") && !Names.Equals(extension, "Briefcase")) continue;
            ReadItem(rows, @"HKEY_CLASSES_ROOT\" + extension, () =>
            {
                using RegistryKey ext = Registry.ClassesRoot.OpenSubKey(extension);
                if(ext == null) return;
                string progId = ext.GetValue("") as string;
                if(string.IsNullOrWhiteSpace(progId) || progId.Length > 255 || progId.Contains('\\')) return;
                // Current Windows installations use both <extension>\<ProgID>\ShellNew and <extension>\ShellNew.
                using RegistryKey nested = ext.OpenSubKey(progId);
                if(nested != null && AddTemplate(nested, extension, progId, rows, afterSeparator)) return;
                AddTemplate(ext, extension, progId, rows, afterSeparator);
            });
        }
        rows.AddRange(afterSeparator);
    }

    private static bool AddTemplate(RegistryKey parent, string extension, string progId, List<MenuEntry> first, List<MenuEntry> last)
    {
        using var active = parent.OpenSubKey("ShellNew");
        using var inactive = parent.OpenSubKey("-ShellNew");
        RegistryKey template = HasTemplate(active) ? active : HasTemplate(inactive) ? inactive : null;
        if(template == null) return false;
        using RegistryKey type = Registry.ClassesRoot.OpenSubKey(progId);
        string title = ShellLabels.Resolve(type?.GetValue("FriendlyTypeName") as string)
            ?? ShellLabels.Resolve(type?.GetValue("") as string);
        if(string.IsNullOrWhiteSpace(title)) return false;
        if(template.GetValue("MenuText") is string text && text.StartsWith('@'))
            title = ShellLabels.Resolve(text) ?? title;
        using RegistryKey config = template.OpenSubKey("Config");
        bool before = Names.Equals(extension, "Folder") || Names.Equals(extension, ".library-ms")
            || Names.Equals(extension, ".lnk") || HasValue(config, "BeforeSeparator");
        (before ? first : last).Add(MoveRow(title, extension + " · " + progId, parent.Name + @"\ShellNew",
            parent.Name + @"\-ShellNew", active, inactive, progId, extension));
        return true;
    }

    private static void LoadIE(List<MenuEntry> rows, CancellationToken token)
    {
        const string on = InternetExplorer + @"\MenuExt";
        const string off = InternetExplorer + @"\-MenuExt";
        using var enabled = RegistryEx.GetRegistryKey(on);
        using var disabled = RegistryEx.GetRegistryKey(off);
        var names = (enabled?.GetSubKeyNames() ?? Array.Empty<string>()).Union(disabled?.GetSubKeyNames() ?? Array.Empty<string>(), Names);
        foreach(string name in names)
        {
            token.ThrowIfCancellationRequested();
            ReadItem(rows, on + "\\" + name, () =>
            {
                using var active = enabled?.OpenSubKey(name);
                using var inactive = disabled?.OpenSubKey(name);
                string command = (active ?? inactive)?.GetValue("") as string;
                if(string.IsNullOrWhiteSpace(command) && (active == null || inactive == null)) return;
                rows.Add(MoveRow(name, command ?? string.Empty, on + "\\" + name, off + "\\" + name,
                    active, inactive, command));
            });
        }
    }

    private static MenuEntry MoveRow(string title, string subtitle, string on, string off,
        RegistryKey active, RegistryKey inactive, string expectedValue, string extension = null)
    {
        if(active != null && inactive != null)
            return Row(on, title, subtitle, on + " · " + off, null, reason: AppString.W("BothLocations"));
        return RegistrationRow(title, subtitle, Stores.Registration(on), Stores.Registration(off), active != null,
            expectedValue, extension == null ? null : RegistryEx.CLASSES_ROOT + "\\" + extension);
    }

    private static void LoadOpenWith(List<MenuEntry> rows, CancellationToken token)
    {
        AddPolicy(rows, ShellLabels.Resolve("@shell32.dll,-5383") ?? "在 Microsoft Store 中查找应用",
            @"Software\Policies\Microsoft\Windows\Explorer", "NoUseStoreOpenWith");
        using RegistryKey applications = Registry.ClassesRoot.OpenSubKey("Applications");
        if(applications == null) return;
        var programs = new List<MenuEntry>();
        foreach(string name in applications.GetSubKeyNames())
        {
            token.ThrowIfCancellationRequested();
            if(!name.Contains('.')) continue;
            ReadItem(programs, applications.Name + "\\" + name, () =>
            {
                using RegistryKey app = applications.OpenSubKey(name);
                if(app == null) return;
                string command = OpenCommand(app);
                string file = ObjectPath.ExtractFilePath(command);
                if(string.IsNullOrEmpty(file)) return;
                string title = Names.Equals(name, Path.GetFileName(file))
                    ? ShellLabels.Resolve(app.GetValue("FriendlyAppName") as string) : null;
                if(string.IsNullOrWhiteSpace(title))
                {
                    try { title = FileVersionInfo.GetVersionInfo(file).FileDescription; }
                    catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { }
                }
                if(string.IsNullOrWhiteSpace(title)) title = Path.GetFileName(file);
                programs.Add(ApplicationRow(title, command, Stores.Registration(app.Name), !HasValue(app, "NoOpenWith")));
            });
        }
        rows.AddRange(programs.OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase));
    }

    private static string OpenCommand(RegistryKey app)
    {
        using var shell = app.OpenSubKey("shell");
        if(shell == null) return null;
        foreach(string name in shell.GetSubKeyNames().OrderByDescending(name => Names.Equals(name, "open")))
        {
            using var verb = shell.OpenSubKey(name);
            if(verb == null || HasValue(verb, "NeverDefault")) continue;
            using var command = verb.OpenSubKey("command");
            return command?.GetValue("") as string;
        }
        return null;
    }
}
