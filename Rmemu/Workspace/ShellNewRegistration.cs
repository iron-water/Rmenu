using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Rmemu.Workspace
{
    /// <summary>A preview binds the extension and its existing type. A template is either an embedded file image or an explicit NullFile.</summary>
    internal sealed class ShellNewRegistration
    {
        private const string User = @"HKEY_CURRENT_USER\Software\Classes";
        private const string Machine = @"HKEY_LOCAL_MACHINE\Software\Classes";
        private const string Explorer = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer";
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        private static readonly string[] SpecialTypes = { "Folder", "Directory", "Drive", "Briefcase", "CLSID", "Applications",
            "SystemFileAssociations", "AllFilesystemObjects", "ShellNew", "lnkfile", "InternetShortcut", "LibraryFolder",
            "exefile", "batfile", "cmdfile", "comfile", "scrfile", "piffile", "regfile", "VBSFile", "JSFile", "PowerShellScript.1" };
        private static readonly string[] SpecialExtensions = { ".lnk", ".url", ".library-ms", ".search-ms", ".searchconnector-ms",
            ".exe", ".com", ".scr", ".pif", ".cpl", ".dll", ".bat", ".cmd", ".ps1", ".js", ".jse", ".vbs", ".vbe", ".wsf", ".wsh",
            ".hta", ".msi", ".msp", ".msc", ".reg", ".scf", ".appref-ms", ".application" };
        private readonly string userRoot, machineRoot, explorerRoot;
        private readonly bool isolated;
        private readonly record struct Association(string ProgId, string Title, bool UserKey, string UserType, string MachineType, string Choice);
        private readonly Association original;
        internal string Extension { get; }
        internal string ProgId => original.ProgId;
        internal string Title => original.Title;
        internal string StoragePath => userRoot + "\\" + Extension + @"\ShellNew";
        internal string Description => Pick("添加空白文件模板", "Add blank file template") + " · " + Extension;

        private readonly byte[] data;
        internal int TemplateLength => data?.Length ?? 0;

        internal static ShellNewRegistration Inspect(string extension, bool useTemplate = true) => new(extension, null, useTemplate);

        // Tests use three simulated stores strictly below one randomized HKCU fixture. No caller supplies a path.
        internal static ShellNewRegistration InspectFixture(string extension, Guid fixture, bool useTemplate = true) => new(extension, fixture, useTemplate);

        private ShellNewRegistration(string extension, Guid? fixture, bool useTemplate)
        {
            if(string.IsNullOrEmpty(extension)) throw InvalidExtension();
            Extension = extension.StartsWith('.') ? extension : "." + extension;
            if(Extension.Length is < 2 or > 255 || !char.IsAsciiLetterOrDigit(Extension[1])
                || Extension.Skip(1).Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '+'))
                || SpecialExtensions.Contains(Extension, Names)) throw InvalidExtension();
            isolated = fixture.HasValue;
            string root = $@"HKEY_CURRENT_USER\Software\Rmemu.Regression.ShellNew.{fixture:N}";
            userRoot = isolated ? root + @"\User" : User;
            machineRoot = isolated ? root + @"\Machine" : Machine;
            explorerRoot = isolated ? root + @"\Explorer" : Explorer;
            if(useTemplate)
            {
                using Stream image = typeof(ShellNewRegistration).Assembly.GetManifestResourceStream("Rmemu.ShellNew.0" + Extension.ToLowerInvariant());
                if(image != null)
                {
                    if(image.Length is <= 0 or > 65536) throw new InvalidDataException(AppString.W("VerifyFailed"));
                    data = new byte[image.Length];
                    image.ReadExactly(data);
                }
            }
            original = Read(false);
        }

        private static ArgumentException InvalidExtension() => new(Pick("请输入普通文件扩展名，例如 .txt。",
            "Enter a regular file extension, such as .txt."));
        private static InvalidOperationException MissingType() => new(Pick("此扩展名缺少已注册的 ProgID 或文件类型名称。",
            "The extension needs a registered ProgID and file type name."));
        private static IOException Conflict() => new(Pick("文件关联存在冲突或已改变，请重新检查。",
            "The file association conflicts or has changed. Check it again."));
        private static InvalidOperationException Duplicate() => new(Pick("此扩展名已有新建模板或停用的模板，请在列表中管理。",
            "An active or disabled template already exists. Manage it in the list."));
        private static string Pick(string zh, string en)
        {
            string language = AppConfig.Language;
            if(string.IsNullOrEmpty(language) || language == "default") language = CultureInfo.CurrentUICulture.Name;
            return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;
        }

        private static string ReadProgId(RegistryKey key, string name = "")
        {
            if(key == null || !key.GetValueNames().Contains(name, Names)) return null;
            if(key.GetValueKind(name) != RegistryValueKind.String || key.GetValue(name) is not string id
                || !DictionarySafety.IsSafeKeyName(id) || id.Length > 255 || !char.IsAsciiLetterOrDigit(id[0]) || id.EndsWith('.')
                || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or '+'))
                || SpecialTypes.Contains(id, Names)) throw MissingType();
            return id;
        }

        private static void RejectLock(RegistryKey key, bool ordering)
        {
            if(key == null) return;
            var rules = key.GetAccessControl(AccessControlSections.Access).GetAccessRules(true, true, typeof(SecurityIdentifier));
            if(rules.OfType<RegistryAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Deny
                && (ordering && ((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.WorldSid)
                    || (rule.RegistryRights & (RegistryRights.WriteKey | RegistryRights.Delete)) != 0)))
                throw new InvalidOperationException(Pick("新建菜单的排序或注册位置已锁定。请先解除锁定。",
                    "The New menu order or registration location is locked. Unlock it first."));
        }

        private bool MatchesTemplate(RegistryKey active) => data == null
            ? active.GetValue("NullFile") is "" && active.GetValueKind("NullFile") == RegistryValueKind.String
            : active.GetValue("Data") is byte[] actual && actual.AsSpan().SequenceEqual(data) && active.GetValueKind("Data") == RegistryValueKind.Binary;

        private void CheckTemplates(RegistryKey parent, bool allowCreated, bool nested)
        {
            if(parent == null) return;
            using var active = parent.OpenSubKey("ShellNew");
            using var disabled = parent.OpenSubKey("-ShellNew");
            if(disabled != null || active != null && !allowCreated) throw Duplicate();
            if(allowCreated && (active == null || active.ValueCount != 1 || active.SubKeyCount != 0
                || !MatchesTemplate(active)))
                throw new IOException(AppString.W("VerifyFailed"));
            if(!nested) return;
            // A disabled or older ProgID-specific template must not be hidden by a new direct one.
            foreach(string name in parent.GetSubKeyNames())
            {
                if(Names.Equals(name, "ShellNew")) continue;
                using var child = parent.OpenSubKey(name) ?? throw Conflict();
                CheckTemplates(child, false, false);
            }
        }

        private Association Read(bool created)
        {
            using var order = RegistryEx.GetRegistryKey(explorerRoot + @"\Discardable\PostSetup\ShellNew");
            RejectLock(order, true);
            using var user = RegistryEx.GetRegistryKey(userRoot + "\\" + Extension);
            using var machine = RegistryEx.GetRegistryKey(machineRoot + "\\" + Extension);
            string perUser = ReadProgId(user), system = ReadProgId(machine);
            string progId = perUser ?? system ?? throw MissingType();
            if(perUser != null && system != null && !Names.Equals(perUser, system)) throw Conflict();
            using var choice = RegistryEx.GetRegistryKey(explorerRoot + @"\FileExts\" + Extension + @"\UserChoice");
            string selected = ReadProgId(choice, "ProgId");
            if(choice != null && !Names.Equals(selected, progId)) throw Conflict();
            if(!isolated)
            {
                using var merged = Registry.ClassesRoot.OpenSubKey(Extension);
                if(!Names.Equals(ReadProgId(merged), progId)) throw Conflict();
                if(created) CheckTemplates(merged, true, false);
            }
            using var userType = RegistryEx.GetRegistryKey(userRoot + "\\" + progId);
            using var machineType = RegistryEx.GetRegistryKey(machineRoot + "\\" + progId);
            static string Label(RegistryKey key) => ShellLabels.Resolve(key?.GetValue("FriendlyTypeName") as string)
                ?? ShellLabels.Resolve(key?.GetValue("") as string);
            using var mergedType = isolated ? null : Registry.ClassesRoot.OpenSubKey(progId);
            string title = isolated ? Label(userType) ?? Label(machineType) : Label(mergedType);
            if(string.IsNullOrWhiteSpace(title)) throw MissingType();
            CheckTemplates(user, created, true);
            CheckTemplates(machine, false, true);
            CheckTemplates(userType, false, false);
            CheckTemplates(machineType, false, false);
            using var parent = RegistryEx.GetRegistryKey(user?.Name ?? userRoot, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ReadKey | RegistryRights.CreateSubKey);
            if(parent == null) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", StoragePath));
            RejectLock(parent, false);
            if(!isolated && GuardLocks.RootOf(StoragePath) != null && GuardLocks.IsLocked(StoragePath)) throw Conflict();
            return new Association(progId, title, user != null, perUser, system, selected);
        }

        internal RegistryHistoryChange[] Plan()
        {
            if(Read(false) != original) throw Conflict();
            var template = new RegistryHistoryNode();
            template.Values.Add(data == null ? ChangeHistory.EncodeValue("NullFile", RegistryValueKind.String, "")
                : ChangeHistory.EncodeValue("Data", RegistryValueKind.Binary, data));
            var change = ChangeHistory.PlanChange(StoragePath, null, template);
            string expected = original.UserKey ? StoragePath : RegistryEx.GetParentPath(StoragePath);
            if(!Names.Equals(change.Path, expected)) throw Conflict();
            // A new per-user extension container is part of the undo unit. Never add an association value to it.
            return new[] { change, new RegistryHistoryChange { Path = machineRoot + "\\" + Extension + @"\ShellNew" } };
        }

        internal void Verify()
        {
            var current = Read(true);
            if(current != (original with { UserKey = true })) throw Conflict();
        }

        internal bool Create()
        {
            ChangeHistory.AddShellNew(this);
            return true;
        }
    }
}

namespace Rmemu.Methods
{
    internal static partial class ChangeHistory
    {
        internal static void AddShellNew(Workspace.ShellNewRegistration registration)
        {
            lock(Gate)
            {
                LastFailureNeedsAdmin = false;
                // Keep association and merged-view verification inside the transaction's rollback window.
                var changes = registration.Plan();
                bool success = ExecuteRegistryChange(registration.Description, registration.StoragePath, changes,
                    out string error, () =>
                    {
                        registration.Verify();
                        // The journal has just captured the new keys and their ACLs. Check undo's actual
                        // removal requirements now, while failure can still roll back the creation.
                        PreflightRemoval(changes[0].Path, changes[0].After, null, CurrentView);
                    });
                LastError = error;
                if(!success) throw new IOException(error);
            }
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }
}
