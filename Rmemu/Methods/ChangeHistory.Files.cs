using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Rmemu.Methods;

internal static partial class ChangeHistory
{
    // File actions belong to this user's profile. Never replay a profile path in the elevated journal.
    private static void ValidateFileChange(ChangeHistoryEntry entry, bool planning = false)
    {
        if(IsElevated || !entry.IsUndoable || entry.RegistryChanges is not { Count: 0 }
            || entry.View != Microsoft.Win32.RegistryView.Default || (entry.FileChange == null) == (entry.ShortcutChange == null))
            throw new InvalidDataException(AppString.W("JournalIncomplete"));
        entry.FileChange?.Validate();
        entry.ShortcutChange?.Validate(planning);
        if(entry.Target != (entry.FileChange?.Path ?? entry.ShortcutChange.Target))
            throw new InvalidDataException(AppString.W("JournalIncomplete"));
    }

    internal static bool TryToggleFile(FileVisibility snapshot, string description, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var entry = new ChangeHistoryEntry
        {
            FileChange = snapshot.Copy(), Target = snapshot.Path, Description = description,
            Timestamp = DateTimeOffset.Now, IsUndoable = true
        };
        return TryRecordFile(entry, null, null, out error);
    }

    internal static bool TryApplyShortcuts(ShortcutTransaction.Batch batch, string description, Action preflight,
        Action verify, out string error)
    {
        var entry = new ChangeHistoryEntry
        {
            ShortcutChange = batch, Description = description, Timestamp = DateTimeOffset.Now, IsUndoable = true
        };
        return TryRecordFile(entry, preflight, verify, out error);
    }

    private static bool TryRecordFile(ChangeHistoryEntry entry, Action preflight, Action verify, out string error)
    {
        lock(Gate)
        {
            LastFailureNeedsAdmin = false;
            try
            {
                if(IsElevated) throw new InvalidOperationException("请在普通用户窗口修改个人菜单文件。");
                if(entry.ShortcutChange is { } batch)
                {
                    if(batch.Group == null && batch.Files is { Length: 0 })
                    {
                        preflight?.Invoke();
                        verify?.Invoke();
                        error = LastError = null;
                        return true;
                    }
                    batch.Validate(true);
                    entry.Target = batch.Target;
                }
                ValidateFileChange(entry, true);
                using var lease = new JournalLease();
                EnsureAvailable();
                if(!ApplyFileEntry(entry, false, preflight, verify, out error)) return false;
            }
            catch(Exception ex)
            {
                error = LastError = AppString.W("ChangeIncomplete") + ex.Message;
                return false;
            }
        }
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    // Called under Gate and JournalLease for both directions. Even a failed journal replacement restores
    // the original objects and the previous in-memory history, including any IDs rebound during undo.
    private static bool ApplyFileEntry(ChangeHistoryEntry entry, bool undo, Action preflight, Action verify, out string error)
    {
        var rollback = new Stack<Action>();
        var cleanup = new List<Action>();
        try
        {
            ValidateFileChange(entry, !undo);
            preflight?.Invoke();
            if(entry.FileChange is { } toggle)
            {
                toggle.Apply(undo, rollback);
                if(!toggle.Matches(undo)) throw new IOException(AppString.W("VerifyFailed"));
            }
            else
            {
                var batch = entry.ShortcutChange;
                batch.Apply(undo, rollback, cleanup, (previous, current) => RebindIdentity(previous, current, rollback));
                if(verify != null)
                {
                    verify();
                    batch.Verify(undo);
                }
            }
            if(undo) entry.IsUndone = true;
            else History.Add(entry);
            try { Save(); }
            catch
            {
                if(undo) entry.IsUndone = false;
                else History.Remove(entry);
                throw;
            }
        }
        catch(Exception ex)
        {
            error = LastError = AppString.W(undo ? "UndoFailed" : "ChangeIncomplete") + ex.Message + Rollback(entry, rollback);
            return false;
        }

        // Only exact content changes should update the guard. A Hidden toggle never accepts unrelated file edits.
        if(entry.ShortcutChange != null) ContextGuard.NoteOwnFileChanges(entry.ShortcutChange.GuardChanges(undo));
        var failures = new List<string>();
        foreach(Action remove in cleanup)
        {
            try { remove(); }
            catch(Exception ex) { failures.Add(ex.Message); }
        }
        error = LastError = failures.Count == 0 ? null : "操作已保存，但部分临时文件未清理。\r\n" + string.Join("\r\n", failures);
        return true;
    }

    private static IEnumerable<FileVisibility> ActiveFileSnapshots()
    {
        foreach(var entry in History.Where(record => record.CanUndo && record.IsFileEntry))
        {
            if(entry.FileChange != null) yield return entry.FileChange;
            else foreach(var change in entry.ShortcutChange.All)
            {
                if(change.Before != null) yield return change.Before.Info;
                if(change.After != null) yield return change.After.Info;
            }
        }
    }

    // Recreating a deleted file assigns a new ID. Earlier edits and v2 Hidden records refer to the same
    // object, possibly under its older name. Rebind only that exact volume + ID + creation time lineage.
    private static void RebindIdentity(FileVisibility previous, FileVisibility current, Stack<Action> rollback)
    {
        var oldId = previous.FileId;
        var oldVolume = previous.VolumeSerialNumber;
        var records = oldId == Guid.Empty ? [previous] : ActiveFileSnapshots().Where(record => record.FileId == oldId
            && record.VolumeSerialNumber == oldVolume && record.CreationTime == previous.CreationTime).ToArray();
        void Assign(ulong volume, Guid id)
        {
            foreach(var record in records) { record.VolumeSerialNumber = volume; record.FileId = id; }
        }
        rollback.Push(() => Assign(oldVolume, oldId));
        Assign(current.VolumeSerialNumber, current.FileId);
    }
}
