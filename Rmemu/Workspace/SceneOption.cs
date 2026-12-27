using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.AccessControl;

namespace Rmemu.Workspace;

/// <summary>A dialog owns the original shallow snapshots, never open handles or controls.</summary>
internal sealed class SceneOption
{
    private const string Drop = "DefaultDropEffect";
    private const string Perceived = "PerceivedType";
    private static readonly int[] Effects = [0, 1, 2, 4];
    private static readonly string[] Types = [null, "Text", "Document", "Image", "Video", "Audio", "Compressed", "System"];
    private static readonly string[] DropRoots = ["*", "AllFilesystemObjects", "Folder", "Directory"];
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private sealed record Store(string Path, RegistryHistoryNode Before)
    {
        internal RegistryHistoryValue Value(string name) => Before?.Values.Find(v => Names.Equals(v.Name, name));
    }

    private readonly List<(Store User, Store Machine)> roots = new();
    private readonly string name;
    private bool machine;
    internal string[] Labels { get; }
    internal int SelectedIndex { get; private set; } = -1;
    internal string Description { get; private set; }
    internal string ReadOnlyReason { get; private set; }

    internal static SceneOption Read(string scene, string argument) => new(scene, argument,
        @"HKEY_CURRENT_USER\Software\Classes", @"HKEY_LOCAL_MACHINE\Software\Classes");

    // Both stores stay under a dedicated HKCU fixture. No caller-supplied registry path or global override.
    internal static SceneOption ReadFixture(Guid fixture, string scene, string argument = null)
    {
        string root = $@"HKEY_CURRENT_USER\Software\Rmemu.Regression\{fixture:N}";
        return new SceneOption(scene, argument, root + @"\User", root + @"\Machine");
    }

    private SceneOption(string scene, string argument, string userRoot, string machineRoot)
    {
        if(Names.Equals(scene, "DragDrop"))
        {
            name = Drop;
            Labels = [AppString.Dialog.DefaultDropEffect, AppString.Dialog.CopyDropEffect,
                AppString.Dialog.MoveDropEffect, AppString.Dialog.CreateLinkDropEffect];
            Description = Pick("同时设置文件、所有文件系统对象、文件夹和目录的默认拖放动作。",
                "Set the default drop action for files, all file system objects, folders and directories together.");
        }
        else if(Names.Equals(scene, "CustomExtension"))
        {
            name = Perceived;
            Labels = [AppString.Dialog.NoPerceivedType, AppString.Dialog.TextFile, AppString.Dialog.DocumentFile,
                AppString.Dialog.ImageFile, AppString.Dialog.VideoFile, AppString.Dialog.AudioFile,
                AppString.Dialog.CompressedFile, AppString.Dialog.SystemFile];
            argument = argument?.Trim() ?? "";
            if(!argument.StartsWith('.')) argument = "." + argument;
            if(argument.Length is < 2 or > 255 || argument.EndsWith('.') || argument.Contains("..")
                || argument.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '-' or '_' or '+')))
            {
                Description = AppString.Dialog.SelectExtension;
                ReadOnlyReason = Pick("请输入有效的扩展名，例如 .png。", "Enter a valid extension such as .png.");
                return;
            }
            Description = Pick($"设置 {argument} 文件的感知类型。选择无感知会移除此设置。",
                $"Set the perceived type for {argument} files. Select None to remove the setting.");
        }
        else throw new ArgumentOutOfRangeException(nameof(scene));

        try
        {
            int? selected = null;
            bool? owner = null;
            foreach(string leaf in name == Drop ? DropRoots : new[] { argument })
            {
                Store user = Capture(userRoot + "\\" + leaf);
                Store system = Capture(machineRoot + "\\" + leaf);
                roots.Add((user, system));
                var personal = user.Value(name);
                var shared = system.Value(name);
                if(personal == null && shared == null) continue;
                // A class can have unrelated subkeys in both stores. Resolve the value itself, never the merged key.
                if(personal != null && shared != null || owner.HasValue && owner.Value != (shared != null))
                    throw new InvalidDataException(Pick($"当前用户与计算机均有 {name} 设置，已保留各自的值。",
                        $"Both the user and machine have {name} settings. Their values have been preserved."));
                owner = shared != null;
                int index = Index(personal ?? shared);
                if(index < 0) throw new InvalidDataException(Pick($"{leaf} 的 {name} 值或类型无法识别，已保留原值。",
                    $"The {name} value or type for {leaf} is unrecognized. The original value has been preserved."));
                if(selected.HasValue && selected.Value != index)
                    throw new InvalidDataException(Pick("各位置的默认拖放动作不一致，已保留现有设置。",
                        "The default drop actions disagree across locations. Existing settings have been preserved."));
                selected = index;
            }
            SelectedIndex = selected ?? 0;
            machine = owner ?? false;
            Description += " " + (machine ? Pick("影响所有用户。", "Affects all users.") : Pick("仅影响当前用户。", "Current user only."));
            foreach(var pair in roots) CheckAccess(machine ? pair.Machine : pair.User);
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { ReadOnlyReason = ex.Message; }
    }

    private static Store Capture(string path) => new(path, ChangeHistory.CaptureSnapshot(path, shallow: true));

    private int Index(RegistryHistoryValue value) => name switch
    {
        Drop when value.Kind == RegistryValueKind.DWord => Array.IndexOf(Effects, (int)value.GetData()),
        Perceived when value.Kind == RegistryValueKind.String => Array.FindIndex(Types, type => Names.Equals(type, (string)value.GetData())),
        _ => -1
    };

    private static void CheckAccess(Store store)
    {
        // Probe exactly the rights the journal will use. The writable convenience overload lifts guard ACLs.
        string path = store.Before == null ? RegistryEx.GetParentPath(store.Path) : store.Path;
        try
        {
            if(path.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase) && !ChangeHistory.IsElevated)
                throw new UnauthorizedAccessException();
            using var key = RegistryEx.GetRegistryKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ReadKey | RegistryRights.WriteKey);
            if(key == null) throw new UnauthorizedAccessException();
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or SecurityException)
        {
            throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path), ex);
        }
    }

    internal void Apply(int selectedIndex)
    {
        if(!string.IsNullOrEmpty(ReadOnlyReason)) throw new InvalidOperationException(ReadOnlyReason);
        if(selectedIndex < 0 || selectedIndex >= Labels.Length) throw new ArgumentOutOfRangeException(nameof(selectedIndex));
        var changes = new List<RegistryHistoryChange>(roots.Count * 2);
        foreach(var pair in roots)
        {
            var (target, opposite) = machine ? (pair.Machine, pair.User) : pair;
            var after = ChangeHistory.CloneNode(target.Before);
            if(selectedIndex != SelectedIndex)
            {
                CheckAccess(target);
                after ??= new RegistryHistoryNode();
                after.Values.RemoveAll(value => Names.Equals(value.Name, name));
                if(name == Drop)
                    after.Values.Add(ChangeHistory.EncodeRuleValue(name, RegistryValueKind.DWord, Effects[selectedIndex]));
                else if(selectedIndex != 0)
                    after.Values.Add(ChangeHistory.EncodeRuleValue(name, RegistryValueKind.String, Types[selectedIndex]));
            }
            var change = ChangeHistory.PlanChange(target.Path, target.Before, after);
            if(!Names.Equals(change.Path, target.Path)) throw new IOException(AppString.W("KeyChangedElsewhere"));
            changes.Add(change);
            // The other layer is a checked precondition for both save and undo, never a write destination.
            changes.Add(ChangeHistory.PlanChange(opposite.Path, opposite.Before, opposite.Before));
        }
        string title = name == Drop ? Drop : Perceived + " · " + RegistryEx.GetKeyName(changes[0].Path);
        if(!ChangeHistory.TryApplyChanges(AppString.W("ChangeSetting", title + " · " + Labels[selectedIndex]),
            changes[0].Path, changes.ToArray(), out string error)) throw new IOException(error);
    }

    private static string Pick(string chinese, string english)
    {
        string language = AppConfig.Language;
        if(string.IsNullOrEmpty(language) || language == "default") language = CultureInfo.CurrentUICulture.Name;
        return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? chinese : english;
    }
}
