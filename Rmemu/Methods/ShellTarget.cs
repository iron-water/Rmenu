using Microsoft.Win32;
using Rmemu.Platform;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;

namespace Rmemu.Methods
{
    /// <summary>静态菜单以路径标识，扩展还必须匹配注册的 CLSID。对象不持有控件或注册表句柄。</summary>
    internal sealed record ShellTarget(string RegPath, Guid? HandlerId = null)
    {
        internal const string CommandStorePath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\CommandStore\shell";
        internal static readonly Guid LnkOpenGuid = new Guid("00021401-0000-0000-c000-000000000046");
        private const string UserClasses = @"HKEY_CURRENT_USER\Software\Classes\";
        private const string MachineClasses = @"HKEY_LOCAL_MACHINE\Software\Classes\";
        private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
        private const int HiddenVelocityId = 0x639bc8;

        // 引用型子菜单也可能在 CommandStore，单从路径无法推断它的显示语义。
        internal bool IsSubItem { get; init; }
        // null is a legacy target without a bound verb identity. Empty explicitly expects no ExplorerCommandHandler.
        internal Guid? ExpectedCommandHandler { get; init; }
        internal bool RequiresConfirmation => (HandlerId.HasValue ? HandlerId == LnkOpenGuid
            : RegistryEx.GetKeyName(RegPath).Equals("open", IgnoreCase)) && AppConfig.ProtectOpenItem;

        internal bool ReadVisibility() => Resolve().Visible;

        internal bool CanToggle(out string reason)
        {
            try
            {
                var state = Resolve();
                EnsureCanToggle(state.Path, state.Visible, false);
                reason = null;
                return true;
            }
            catch(Exception ex) when(ex is IOException or InvalidOperationException or InvalidDataException
                or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or FormatException or OverflowException or InvalidCastException)
            {
                reason = ex.Message;
                return false;
            }
        }

        internal void SetVisibility(bool expected, bool desired)
            => ChangeHistory.SetShellVisibility(this, expected, desired);

        private void ValidatePath()
        {
            if(string.IsNullOrWhiteSpace(RegPath) || RegPath.Contains('\0') || RegPath.Contains('/'))
                throw new InvalidDataException(AppString.W("RecordPathInvalid"));
            string[] parts = RegPath.Split('\\');
            int menu = parts.Length - (HandlerId.HasValue ? 3 : 2);
            if(menu < 2 || parts.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".."))
                throw new InvalidDataException(AppString.W("RecordPathInvalid"));
            if(HandlerId.HasValue)
            {
                string group = parts[^2];
                if(group.StartsWith('-')) group = group.Substring(1);
                if(HandlerId == Guid.Empty || !parts[menu].Equals("shellex", IgnoreCase)
                    || !(group.Equals("ContextMenuHandlers", IgnoreCase) || group.Equals("DragDropHandlers", IgnoreCase)))
                    throw new InvalidDataException(AppString.W("ExtensionPathUnknown"));
            }
            else if(!parts[menu].Equals("shell", IgnoreCase))
                throw new InvalidDataException(AppString.W("RecordPathInvalid"));

            if(parts[0].Equals(RegistryEx.CLASSES_ROOT, IgnoreCase)) return;
            if(menu >= 4 && (RegPath.StartsWith(UserClasses, IgnoreCase) || RegPath.StartsWith(MachineClasses, IgnoreCase))) return;
            if(!HandlerId.HasValue && RegistryEx.GetParentPath(RegPath).Equals(CommandStorePath, IgnoreCase)) return;
            // 隔离回归和桌面检查使用每次运行独有的 HKCU 子树。
            if(menu >= 4 && parts[0].Equals(RegistryEx.CURRENT_USER, IgnoreCase) && parts[1].Equals("Software", IgnoreCase)
                && (parts[2].Equals("Rmemu.Regression", IgnoreCase) || parts[2].Equals("Rmemu.DesktopChecks", IgnoreCase))
                && Guid.TryParseExact(parts[3], "N", out _)) return;
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        }

        internal static string AlternatePath(string path)
        {
            string parent = RegistryEx.GetParentPath(path);
            string group = RegistryEx.GetKeyName(parent);
            string alternate = group.StartsWith('-') ? group.Substring(1) : "-" + group;
            return $@"{RegistryEx.GetParentPath(parent)}\{alternate}\{RegistryEx.GetKeyName(path)}";
        }

        internal static string OtherStorage(string path)
        {
            if(path.StartsWith(UserClasses, IgnoreCase)) return MachineClasses + path.Substring(UserClasses.Length);
            if(path.StartsWith(MachineClasses, IgnoreCase)) return UserClasses + path.Substring(MachineClasses.Length);
            return null;
        }

        // 不在 HKCR 合并视图上移动整棵子树。两层同时注册或指定的存储层已变更时拒绝写入。
        private static string FindStorage(string path)
        {
            bool merged = RegistryScope.TryGetClassesSubPath(path, out string subPath);
            if(!merged)
            {
                if(path.StartsWith(UserClasses, IgnoreCase)) subPath = path.Substring(UserClasses.Length);
                else if(path.StartsWith(MachineClasses, IgnoreCase)) subPath = path.Substring(MachineClasses.Length);
                else
                {
                    using var key = RegistryEx.GetRegistryKey(path);
                    return key?.Name;
                }
            }
            using var user = RegistryEx.GetRegistryKey(UserClasses + subPath);
            using var machine = RegistryEx.GetRegistryKey(MachineClasses + subPath);
            if(user != null && machine != null) throw new IOException(AppString.W("KeyChangedElsewhere"));
            string actual = user?.Name ?? machine?.Name;
            if(!merged && actual != null && !actual.Equals(path, IgnoreCase))
                throw new IOException(AppString.W("KeyChangedElsewhere"));
            return actual;
        }

        internal (string Path, bool Visible) Resolve()
        {
            ValidatePath();
            string path = FindStorage(RegPath);
            if(HandlerId.HasValue)
            {
                string alternate = FindStorage(AlternatePath(RegPath));
                if(path != null && alternate != null) throw new InvalidOperationException(AppString.W("BothLocations"));
                path ??= alternate;
            }
            if(path == null) throw new IOException(AppString.W("MenuKeyDeleted"));
            using var key = RegistryEx.GetRegistryKey(path);
            if(key == null) throw new IOException(AppString.W("MenuKeyDeleted"));
            return (path, ReadVisibility(path, name => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)));
        }

        internal bool ReadVisibility(string path, RegistryHistoryNode snapshot)
            => ReadVisibility(path, name => snapshot.Values.Find(v => v.Name.Equals(name, IgnoreCase))?.GetData());

        private bool ReadVisibility(string path, Func<string, object> read)
        {
            if(HandlerId.HasValue)
            {
                // 默认值可为显示名，此时由键名提供 CLSID。两处都给出 GUID 时不能相互矛盾。
                object value = read("");
                bool byName = Guid.TryParse(RegistryEx.GetKeyName(path), out Guid keyId);
                bool byValue = Guid.TryParse(value as string, out Guid valueId);
                if(value is not (null or string) || !byName && !byValue || byName && keyId != HandlerId || byValue && valueId != HandlerId)
                    throw new IOException(AppString.W("ExtensionClassChanged"));
                return !RegistryEx.GetKeyName(RegistryEx.GetParentPath(path)).StartsWith('-');
            }
            if(ExpectedCommandHandler is Guid expected)
            {
                object registration = read("ExplorerCommandHandler");
                if(expected == Guid.Empty ? registration != null : !Guid.TryParse(registration as string, out Guid actual) || actual != expected)
                    throw new IOException(AppString.W("ExtensionClassChanged"));
            }
            if(WinOsVersion.Current >= WinOsVersion.Win10_1703 && Convert.ToInt32(read("HideBasedOnVelocityId")) == HiddenVelocityId) return false;
            if(IsSubItem) return true;
            if(read("LegacyDisable") != null || read("ProgrammaticAccessOnly") != null) return false;
            return WinOsVersion.Current <= WinOsVersion.Vista || (Convert.ToInt32(read("CommandFlags")) & 8) == 0;
        }

        internal void EnsureCanToggle(string path, bool visible, bool confirmed, RegistryHistoryNode snapshot = null)
        {
            if(visible && !confirmed && RequiresConfirmation)
                throw new InvalidOperationException(AppString.Other.ProtectOpenItem ?? AppString.W("VisibilityRejected"));
            if(visible && IsSubItem && WinOsVersion.Current < WinOsVersion.Win10_1703)
                throw new InvalidOperationException(AppString.Message.CannotHideSubItem);
            Guid? handler = HandlerId;
            if(!handler.HasValue)
            {
                const string name = "ExplorerCommandHandler";
                using var current = snapshot == null ? RegistryEx.GetRegistryKey(path) : null;
                if(current == null && snapshot == null) throw new IOException(AppString.W("MenuKeyDeleted"));
                object raw = snapshot == null ? current.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                    : snapshot.Values.Find(v => v.Name.Equals(name, IgnoreCase))?.GetData();
                if(raw != null)
                {
                    if(!Guid.TryParse(raw as string, out Guid id) || id == Guid.Empty)
                        throw new InvalidDataException(AppString.W("InvalidClsid"));
                    if(visible && id == LnkOpenGuid && AppConfig.ProtectOpenItem)
                        throw new InvalidOperationException(AppString.Other.ProtectOpenItem ?? AppString.W("VisibilityRejected"));
                    handler = id;
                }
            }
            if(handler.HasValue)
            {
                using var packaged = Registry.ClassesRoot.OpenSubKey($@"PackagedCom\ClassIndex\{handler.Value:B}");
                if(packaged != null) throw new InvalidOperationException(AppString.W("PackagedNote"));
                bool Blocked(RegistryKey root)
                {
                    using var blocked = root.OpenSubKey(ModernExtensionCatalog.BlockedKey);
                    return blocked?.GetValueNames().Any(name => Guid.TryParse(name, out Guid id) && id == handler) == true;
                }
                if(Blocked(Registry.LocalMachine)) throw new InvalidOperationException(AppString.W("BlockedMachine"));
                if(Blocked(Registry.CurrentUser)) throw new InvalidOperationException(AppString.W("BlockedUser"));
            }
            // 只探测访问权。不能使用会临时放行防劫持锁的可写重载。
            bool machine = path.StartsWith(RegistryEx.LOCAL_MACHINE + "\\", IgnoreCase);
            if(machine && !ChangeHistory.IsElevated) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path));
            if(!machine && GuardLocks.RootOf(path) != null && GuardLocks.IsLocked(path)) return;
            using var key = RegistryEx.GetRegistryKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
                HandlerId.HasValue ? RegistryRights.FullControl : RegistryRights.ReadKey | RegistryRights.WriteKey);
            if(key == null) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path));
        }

        internal RegistryHistoryNode CreateVisibilitySnapshot(RegistryHistoryNode original, bool visible)
        {
            RegistryHistoryNode result = ChangeHistory.CloneNode(original);
            void Remove(string name) => result.Values.RemoveAll(value => value.Name.Equals(name, IgnoreCase));
            void Set(string name, RegistryValueKind kind, string data)
            {
                Remove(name);
                result.Values.Add(new RegistryHistoryValue { Name = name, Kind = kind, Data = new[] { data } });
            }
            void RemoveLegacyValues()
            {
                Remove("LegacyDisable");
                Remove("ProgrammaticAccessOnly");
                RegistryHistoryValue flags = result.Values.Find(value => value.Name.Equals("CommandFlags", IgnoreCase));
                if(WinOsVersion.Current > WinOsVersion.Vista && flags != null && (Convert.ToInt32(flags.GetData()) & 8) != 0)
                {
                    int remaining = Convert.ToInt32(flags.GetData()) & ~8;
                    if(remaining == 0) Remove("CommandFlags");
                    else Set("CommandFlags", RegistryValueKind.DWord, remaining.ToString(CultureInfo.InvariantCulture));
                }
            }
            if(visible)
            {
                Remove("HideBasedOnVelocityId");
                RemoveLegacyValues();
            }
            else
            {
                if(WinOsVersion.Current >= WinOsVersion.Win10_1703)
                    Set("HideBasedOnVelocityId", RegistryValueKind.DWord, HiddenVelocityId.ToString(CultureInfo.InvariantCulture));
                else if(IsSubItem) throw new InvalidOperationException(AppString.Message.CannotHideSubItem);
                if(!IsSubItem)
                {
                    if(!GuardLocks.TryMapClassesSubPath(RegPath, out string subPath) || !subPath.Equals(@"Folder\shell\opennewwindow", IgnoreCase))
                        Set("LegacyDisable", RegistryValueKind.String, "");
                    Set("ProgrammaticAccessOnly", RegistryValueKind.String, "");
                }
                if(result.Values.Exists(value => value.Name.Equals("ShowAsDisabledIfHidden", IgnoreCase))) RemoveLegacyValues();
            }
            result.Values.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            return result;
        }
    }
}
