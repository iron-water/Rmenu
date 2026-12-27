using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

internal static partial class SpecialCatalog
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const string MixedScope = "当前用户和计算机均有注册，无法安全地修改合并后的项目。";

    internal static IReadOnlyList<MenuEntry> Load(string scene, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<MenuEntry>();
        switch(scene)
        {
            case "ShellNew": LoadShellNew(rows, token); break;
            case "SendTo": LoadSendTo(rows, token); break;
            case "OpenWith": LoadOpenWith(rows, token); break;
            case "WinX": LoadWinX(rows, token); break;
            case "IE": LoadIE(rows, token); break;
            case "GuidBlocked":
                ShellLabels labels = null;
                rows.AddRange(BlockedCatalog.Load(token, id =>
                {
                    labels ??= new ShellLabels((path, ex) => rows.Add(Row("error:" + path, "无法读取字典", ex.Message,
                        path, null, reason: ex.Message)));
                    return labels.Handler(id, null);
                }));
                break;
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    // The UI gets immutable targets. Never derive a write path from display text or a search result.
    private abstract record SpecialTarget;

    private static MenuEntry Row(string id, string title, string subtitle, string source, bool? enabled,
        SpecialTarget target = null, string reason = null)
    {
        if(reason != null) target = null;
        return new MenuEntry("special:" + id, title, subtitle, source, enabled, reason,
            Action: target == null ? null : "special", Payload: target);
    }

    // Isolate an unreadable item without losing its siblings or swallowing cancellation.
    private static void ReadItem(List<MenuEntry> rows, string source, Action read)
    {
        try { read(); }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex))
        {
            rows.Add(Row("error:" + source, "无法读取项目", ex.Message, source, null, reason: ex.Message));
        }
    }

    private static string StorageRestriction(string path)
    {
        if(path == null) return MixedScope;
        if(path.StartsWith(RegistryEx.LOCAL_MACHINE + "\\", StringComparison.OrdinalIgnoreCase) && !ChangeHistory.IsElevated)
            return AppString.W("NeedAdminDetail", AppString.W("WriteAccessDenied", path));
        return null;
    }

    internal static void Toggle(MenuEntry entry, bool desired)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if(entry.Action != "special" || !entry.Enabled.HasValue || !string.IsNullOrEmpty(entry.ReadOnlyReason)
            || entry.Payload is not SpecialTarget target)
            throw new InvalidOperationException(entry.ReadOnlyReason ?? AppString.W("NoSafeRestore"));

        if(target is FileTarget file)
        {
            var snapshot = file.Snapshot;
            if(entry.Source != snapshot.Path || entry.Id != "special:" + snapshot.Path || snapshot.Visible != entry.Enabled.Value)
                throw new IOException(AppString.W("KeyChangedElsewhere"));
            if(snapshot.Visible != desired && !ChangeHistory.TryToggleFile(snapshot,
                AppString.W(desired ? "HistoryEnable" : "HistoryDisable", entry.Title), out string failure))
                throw new IOException(failure);
            return;
        }
        if(target is not RegistryTarget registration) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        ApplyRegistration(entry, registration, desired);
    }

    private static bool HasValue(RegistryKey key, string name) => key != null && key.GetValueNames().Contains(name, Names);
}
