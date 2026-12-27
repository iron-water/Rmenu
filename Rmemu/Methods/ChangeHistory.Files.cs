using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;

namespace Rmemu.Methods;

internal static partial class ChangeHistory
{
    // File attributes belong to this user's profile. Never replay a profile path in the elevated journal.
    private static void ValidateFileChange(ChangeHistoryEntry entry)
    {
        if(IsElevated || !entry.IsUndoable || entry.RegistryChanges is not { Count: 0 }
            || entry.View != Microsoft.Win32.RegistryView.Default || entry.FileChange == null
            || entry.Target != entry.FileChange.Path)
            throw new InvalidDataException(AppString.W("JournalIncomplete"));
        entry.FileChange.Validate();
    }

    internal static bool TryToggleFile(FileVisibility snapshot, string description, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var entry = new ChangeHistoryEntry
        {
            FileChange = snapshot.Copy(), Target = snapshot.Path, Description = description,
            Timestamp = DateTimeOffset.Now, IsUndoable = true
        };
        lock(Gate)
        {
            LastFailureNeedsAdmin = false;
            var rollback = new Stack<Action>();
            try
            {
                ValidateFileChange(entry);
                using var lease = new JournalLease();
                EnsureAvailable();
                Apply(entry, false, rollback);
                if(!Matches(entry, false)) throw new IOException(AppString.W("VerifyFailed"));
                History.Add(entry);
                try { Save(); }
                catch { History.Remove(entry); throw; }
                // ContextGuard tracks file names and contents only. Rescanning the directory for a Hidden bit
                // would accept unrelated edits of other files into the baseline, including during undo.
                error = LastError = null;
            }
            catch(Exception ex)
            {
                error = LastError = AppString.W("ChangeIncomplete") + DescribeFailure(ex) + Rollback(entry, rollback);
                return false;
            }
        }
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }
}
