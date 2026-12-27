using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.IO;

namespace Rmemu.Workspace;

internal enum CommandPosition { Default, Top, Bottom }

// null 表示原始数据无法安全解释或当前系统不支持。调用方也不能将它替换成默认值。
internal sealed record CommandEditorOptions(CommandPosition? Position, bool? OnlyWithShift, bool? OnlyInExplorer,
    bool? NoWorkingDirectory, bool? NeverDefault, bool? HasLUAShield, bool? ShowAsDisabledIfHidden,
    bool? SeparatorBefore, bool? SeparatorAfter);

internal sealed partial class CommandEditorSession
{
    // ECF_SEPARATORBEFORE / ECF_SEPARATORAFTER。0x08 表示独立分隔线，不能用它给普通命令加分隔线。
    private const int BeforeSeparator = 0x20, AfterSeparator = 0x40;
    internal CommandEditorOptions Options { get; }

    private static RegistryHistoryValue FindOption(RegistryHistoryNode node, string name)
        => node?.Values.Find(value => Names.Equals(value.Name, name));

    private static bool? Marker(RegistryHistoryNode node, string name)
    {
        var value = FindOption(node, name);
        if(value == null) return false;
        return value.Kind == RegistryValueKind.String && value.GetData() is "" ? true : null;
    }

    private CommandEditorOptions ReadOptions()
    {
        var position = FindOption(before, "Position");
        CommandPosition? location = position == null ? CommandPosition.Default : null;
        if(position?.Kind == RegistryValueKind.String)
        {
            string text = (string)position.GetData();
            if(Names.Equals(text, "top")) location = CommandPosition.Top;
            else if(Names.Equals(text, "bottom")) location = CommandPosition.Bottom;
        }
        var raw = FindOption(before, "CommandFlags");
        int? flags = raw == null ? 0 : raw.Kind == RegistryValueKind.DWord ? (int)raw.GetData() : null;
        bool? Separator(int mask) => flags.HasValue ? (flags.Value & mask) != 0 : null;
        bool? gray = Marker(before, "ShowAsDisabledIfHidden");
        if(WinOsVersion.Current < WinOsVersion.Win10_1703 || gray == false && entry?.Enabled == false && !CanNormalizeHidden(flags))
            gray = null;
        return new CommandEditorOptions(IsChild ? null : location, IsChild ? null : Marker(before, "Extended"),
            IsChild ? null : Marker(before, "OnlyInBrowserWindow"), Marker(before, "NoWorkingDirectory"),
            IsChild ? null : IsNew ? true : Marker(before, "NeverDefault"),
            Marker(before, "HasLUAShield"), gray, Separator(BeforeSeparator), Separator(AfterSeparator));
    }

    private bool CanNormalizeHidden(int? flags)
    {
        // 灰显需要把旧隐藏方式转换为 ShellTarget 使用的隐藏标记。不能丢失第三方数据或改写独立分隔线。
        if(!flags.HasValue || (flags.Value & 8) != 0 || !Marker(before, "LegacyDisable").HasValue
            || !Marker(before, "ProgrammaticAccessOnly").HasValue) return false;
        var velocity = FindOption(before, "HideBasedOnVelocityId");
        if(velocity == null) return true;
        if(velocity.Kind != RegistryValueKind.DWord) return false;
        var normalized = entry.Target.CreateVisibilitySnapshot(before, false);
        return Equals(velocity.GetData(), FindOption(normalized, velocity.Name)?.GetData());
    }

    private RegistryHistoryNode ApplyOptions(RegistryHistoryNode desired, CommandEditorOptions options)
    {
        void CheckEditable(bool editable)
        {
            if(!editable) throw new ArgumentException(AppString.W("NoSafeRestore"), nameof(options));
        }
        void Update(string name, RegistryValueKind kind, object data)
        {
            var original = FindOption(desired, name);
            if(original != null) desired.Values.Remove(original);
            if(data != null) desired.Values.Add(ChangeHistory.EncodeValue(original?.Name ?? name, kind, data));
        }
        void SetMarker(string name, bool? original, bool? value)
        {
            if(original == value) return;
            CheckEditable(original.HasValue && value.HasValue);
            Update(name, RegistryValueKind.String, value == true ? "" : null);
        }
        if(Options.Position != options.Position)
        {
            CheckEditable(Options.Position.HasValue);
            Update("Position", RegistryValueKind.String, options.Position switch
            {
                CommandPosition.Default => null,
                CommandPosition.Top => "top",
                CommandPosition.Bottom => "bottom",
                _ => throw new ArgumentException(AppString.W("SnapshotValuesBad"), nameof(options))
            });
        }
        CheckEditable(!IsNew || IsChild || options.NeverDefault == true);
        SetMarker("NeverDefault", IsNew && !IsChild ? false : Options.NeverDefault, options.NeverDefault);
        SetMarker("Extended", Options.OnlyWithShift, options.OnlyWithShift);
        SetMarker("OnlyInBrowserWindow", Options.OnlyInExplorer, options.OnlyInExplorer);
        SetMarker("NoWorkingDirectory", Options.NoWorkingDirectory, options.NoWorkingDirectory);
        SetMarker("HasLUAShield", Options.HasLUAShield, options.HasLUAShield);
        SetMarker("ShowAsDisabledIfHidden", Options.ShowAsDisabledIfHidden, options.ShowAsDisabledIfHidden);
        if(Options.SeparatorBefore != options.SeparatorBefore || Options.SeparatorAfter != options.SeparatorAfter)
        {
            CheckEditable(Options.SeparatorBefore.HasValue && Options.SeparatorAfter.HasValue
                && options.SeparatorBefore.HasValue && options.SeparatorAfter.HasValue);
            int flags = (int)(FindOption(before, "CommandFlags")?.GetData() ?? 0) & ~(BeforeSeparator | AfterSeparator);
            if(options.SeparatorBefore == true) flags |= BeforeSeparator;
            if(options.SeparatorAfter == true) flags |= AfterSeparator;
            Update("CommandFlags", RegistryValueKind.DWord, flags == 0 ? null : flags);
        }
        if(entry?.Enabled == false && Options.ShowAsDisabledIfHidden == false && options.ShowAsDisabledIfHidden == true)
            desired = entry.Target.CreateVisibilitySnapshot(desired, false);
        if(!IsNew && entry.Target.ReadVisibility(StoragePath, desired) != entry.Enabled)
            throw new IOException(AppString.W("VisibilityRejected"));
        return desired;
    }
}
