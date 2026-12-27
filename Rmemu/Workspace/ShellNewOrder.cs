using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Rmemu.Workspace;

/// <summary>Only reorder an existing, losslessly readable Classes value. No lock or association writes.</summary>
internal sealed class ShellNewOrder
{
    private const string OrderKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew";
    private const string ValueName = "Classes";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] Effects = ["NullFile", "Data", "FileName", "Directory", "Command"];
    private static readonly UnicodeEncoding Utf16 = new(false, false, true);
    private readonly Guid? fixture;
    private readonly string classesRoot;
    private readonly RegistryHistoryNode before;
    private readonly string security;
    private readonly string[] original = [];
    private readonly string[] pending = [];
    private readonly Dictionary<string, Section> sections = new(Names);
    private enum Section { Fixed, Before, After }
    private bool saved;

    internal string Path { get; }
    internal bool? Locked { get; }
    internal string ReadOnlyReason { get; }
    internal IReadOnlyList<string> Items => Array.AsReadOnly(pending);
    internal bool HasChanges => !saved && !pending.SequenceEqual(original);
    internal static ShellNewOrder Read() => new(null);
    internal static ShellNewOrder ReadFixture(Guid fixture) => new(fixture);

    private ShellNewOrder(Guid? fixture)
    {
        this.fixture = fixture;
        string branch = $@"HKEY_CURRENT_USER\Software\Rmemu.Regression.ShellNewOrder.{fixture:N}";
        Path = fixture.HasValue ? branch + @"\Order" : OrderKey;
        classesRoot = fixture.HasValue ? branch + @"\Types" : RegistryEx.CLASSES_ROOT;
        try
        {
            // Old locks may also deny READ_CONTROL. Query the value independently so its order remains visible.
            using var key = RegistryEx.GetRegistryKey(Path, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.QueryValues);
            if(key == null)
            {
                ReadOnlyReason = Pick("未找到当前用户的排序键，无法读取顺序。", "The current user has no readable order key.");
                return;
            }
            string valueError = null;
            try
            {
                original = ReadClasses(key);
                pending = (string[])original.Clone();
            }
            catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { valueError = ex.Message; }

            using var acl = RegistryEx.GetRegistryKey(Path, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.ReadPermissions);
            var descriptor = acl?.GetAccessControl(AccessControlSections.Access);
            if(descriptor == null) throw new UnauthorizedAccessException(AppString.W("NoSafeRestore"));
            security = descriptor.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            // Match ShellNewList.ShellNewLockItem and SpecialCatalog, including inherited Everyone deny rules.
            var deny = descriptor.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<RegistryAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Deny
                    && ((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.WorldSid)).ToArray();
            Locked = deny.Length > 0;
            if(valueError != null) { ReadOnlyReason = valueError; return; }
            if(Locked != true)
            {
                ReadOnlyReason = Pick("菜单未锁定。资源管理器会重新生成此顺序，当前只显示缓存内容。",
                    "The menu is unlocked. Explorer can rebuild this cached order, so it is shown for reference only.");
                return;
            }
            if(deny.Any(rule => (rule.RegistryRights & (RegistryRights.SetValue | RegistryRights.CreateSubKey)) != 0))
            {
                ReadOnlyReason = Pick("当前锁拒绝写入。旧版需临时解除锁定才能排序，当前保留访问权限并只显示顺序。",
                    "This lock prevents writes. Reordering would require unlocking the key. Its permissions are preserved.");
                return;
            }
            // Match the existing journal's read/write open without lifting locks or creating missing keys.
            using var probe = RegistryEx.GetRegistryKey(Path, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ReadKey | RegistryRights.WriteKey);
            if(probe == null) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", Path));
            if(original.Length < 2 || original.Distinct(Names).Count() != original.Length || original.Any(name => !Supported(name)))
            {
                ReadOnlyReason = Pick("Classes 包含重复、未知或无效的项目，或不足两项。原顺序已保留。",
                    "Classes contains duplicate, unknown or invalid items, or fewer than two entries. The order is preserved.");
                return;
            }
            foreach(string name in original) sections.Add(name, GetSection(name));
            if(!Enumerable.Range(1, original.Length - 1).Any(index => CanMove(index, -1)))
            {
                ReadOnlyReason = Pick("同一分隔区内没有可相邻交换的项目。", "There are no adjacent movable items in the same section.");
                return;
            }
            before = ChangeHistory.CaptureSnapshot(Path, shallow: true);
            var classes = before?.Values.Find(value => Names.Equals(value.Name, ValueName));
            if(classes?.Kind != RegistryValueKind.MultiString || !original.SequenceEqual(classes.Data))
                throw new IOException(AppString.W("KeyChangedElsewhere"));
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex))
        {
            ReadOnlyReason = Pick("无法安全核对锁定状态、写入权限或完整顺序。保留原有权限。",
                "The lock, write access or complete order could not be verified. Permissions have been preserved.") + " " + ex.Message;
        }
    }

    private static bool Supported(string name) => Names.Equals(name, "Folder") || Names.Equals(name, "Briefcase")
        || name.Length is > 1 and <= 255 && name[0] == '.' && !name.EndsWith('.') && DictionarySafety.IsSafeKeyName(name)
            && name.Skip(1).All(c => char.IsLetterOrDigit(c) || c is '+' or '-' or '_' or '.');

    private Section GetSection(string name)
    {
        if(Names.Equals(name, "Folder") || Names.Equals(name, ".library-ms")) return Section.Fixed;
        using var ext = RegistryEx.GetRegistryKey(classesRoot + "\\" + name);
        if(ext?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string progId
            || !DictionarySafety.IsSafeKeyName(progId) || progId.Length > 255 || progId == "." || progId.Any(char.IsControl))
            throw new InvalidDataException(name + " · " + AppString.W("NoSafeRestore"));
        using var type = RegistryEx.GetRegistryKey(classesRoot + "\\" + progId);
        if(type == null || ShellLabels.Resolve(type.GetValue("FriendlyTypeName") as string) == null
            && ShellLabels.Resolve(type.GetValue("") as string) == null)
            throw new InvalidDataException(name + " · " + AppString.W("NoSafeRestore"));
        using var direct = ext.OpenSubKey("ShellNew");
        using var disabled = ext.OpenSubKey("-ShellNew");
        using var nested = ext.OpenSubKey(progId + @"\ShellNew");
        using var nestedDisabled = ext.OpenSubKey(progId + @"\-ShellNew");
        var templates = new[] { direct, disabled, nested, nestedDisabled }.Where(item => item != null).ToArray();
        if(templates.Length != 1 || !templates[0].GetValueNames().Any(value => Effects.Contains(value, Names)))
            throw new InvalidDataException(name + " · " + AppString.W("NoSafeRestore"));
        using var config = templates[0].OpenSubKey("Config");
        return Names.Equals(name, ".lnk") || config?.GetValueNames().Contains("BeforeSeparator", Names) == true
            ? Section.Before : Section.After;
    }

    // RegistryKey.GetValue may normalize malformed MULTI_SZ data. Compare the complete UTF-16 payload,
    // including its terminators, before allowing that value to be encoded into the undo journal.
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(SafeRegistryHandle key, string name, IntPtr reserved,
        out RegistryValueKind kind, [Out] byte[] data, ref int bytes);

    private static string[] ReadClasses(RegistryKey key)
    {
        int size = 0;
        int result = RegQueryValueExW(key.Handle, ValueName, IntPtr.Zero, out var kind, null, ref size);
        if(result == 2) throw new InvalidDataException(Pick("尚无 Classes 排序值。", "The Classes value is missing."));
        if(result != 0) throw new Win32Exception(result);
        if(kind != RegistryValueKind.MultiString || size is < 4 or > 4194304 || size % 2 != 0)
            throw InvalidOrder();
        var raw = new byte[size];
        result = RegQueryValueExW(key.Handle, ValueName, IntPtr.Zero, out kind, raw, ref size);
        if(result != 0) throw new Win32Exception(result);
        if(kind != RegistryValueKind.MultiString || size != raw.Length || key.GetValue(ValueName) is not string[] entries
            || entries.Length == 0 || entries.Any(string.IsNullOrEmpty)
            || !raw.AsSpan().SequenceEqual(Utf16.GetBytes(string.Join('\0', entries) + "\0\0"))) throw InvalidOrder();
        return entries;
    }

    private static InvalidDataException InvalidOrder() => new(Pick("Classes 必须是可完整回读且非空的 REG_MULTI_SZ。",
        "Classes must be a nonempty REG_MULTI_SZ that can be read back without data loss."));

    internal bool CanMove(int index, int direction)
    {
        if(saved || ReadOnlyReason != null || direction is not (-1 or 1) || index < 0 || index >= pending.Length) return false;
        int other = index + direction;
        return other >= 0 && other < pending.Length && sections[pending[index]] != Section.Fixed
            && sections[pending[index]] == sections[pending[other]];
    }

    internal bool Move(int index, int direction)
    {
        if(!CanMove(index, direction)) return false;
        int other = index + direction;
        (pending[index], pending[other]) = (pending[other], pending[index]);
        return true;
    }

    internal bool Save()
    {
        if(ReadOnlyReason != null) throw new InvalidOperationException(ReadOnlyReason);
        if(!HasChanges) return false;
        var requested = (string[])pending.Clone();
        Verify(original);
        var after = ChangeHistory.CloneNode(before);
        after.Values.Find(value => Names.Equals(value.Name, ValueName)).Data = requested;
        var change = new RegistryHistoryChange { Path = Path, Before = before, After = after };
        if(!ChangeHistory.TryApplyChanges(Pick("调整新建菜单顺序", "Reorder the New menu"), Path, [change], out string error,
            () => Verify(requested))) throw new IOException(error);
        saved = true;
        return true;
    }

    private void Verify(string[] expected)
    {
        var current = new ShellNewOrder(fixture);
        if(current.ReadOnlyReason != null || current.security != security || !expected.SequenceEqual(current.original)
            || sections.Any(pair => current.sections[pair.Key] != pair.Value)) throw new IOException(AppString.W("KeyChangedElsewhere"));
    }

    private static string Pick(string zh, string en)
    {
        string language = AppConfig.Language;
        if(string.IsNullOrEmpty(language) || language == "default") language = CultureInfo.CurrentUICulture.Name;
        return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;
    }
}
