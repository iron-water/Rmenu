using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Methods;

internal static partial class ChangeHistory
{
    internal static (ChangeHistoryEntry[] Entries, ChangeHistoryEntry Next, string Error) ReadProtectionHistory()
    {
        lock(Gate)
        {
            // Load() initializes the elevated recovery directory. Browsing an empty history must not create it.
            if(!loaded && IsElevated && !Directory.Exists(Path.GetDirectoryName(StoragePath)))
                return (Array.Empty<ChangeHistoryEntry>(), null, null);
            Load();
            return (History.ToArray(), loadError == null ? History.LastOrDefault(item => item.CanUndo) : null, loadError);
        }
    }

    internal static bool TryUndoConfirmed(ChangeHistoryEntry expected, out string error, CancellationToken token = default)
    {
        // Check identity and undo under the same journal lock. A late append must never become the dialog's target.
        lock(Gate)
        {
            token.ThrowIfCancellationRequested();
            if(expected == null || !CanUndo || !ReferenceEquals(expected, History.LastOrDefault(item => item.CanUndo)))
            {
                error = AppString.W("JournalChanged");
                return false;
            }
            token.ThrowIfCancellationRequested();
            return TryUndoLast(out error);
        }
    }

    internal static void RestoreGuardEntry(GuardChange change, string storage, RegistryHistoryNode expected, CancellationToken token)
    {
        lock(Gate)
        {
            token.ThrowIfCancellationRequested();
            string description = AppString.W(change.Kind == GuardChangeKind.Added ? "GuardRemoveDesc" : "GuardRestoreDesc", change.Name);
            // Preserve the pre-confirmation snapshot as the transaction precondition and include newly created ancestors in undo.
            RegistryHistoryChange plan = PlanChange(storage, expected, CloneNode(change.Snapshot));
            var changes = new System.Collections.Generic.List<RegistryHistoryChange> { plan };
            if(ShellTarget.OtherStorage(storage) is string other)
            {
                changes.Add(new RegistryHistoryChange { Path = other });
                if(storage.Contains(@"\shellex\", StringComparison.OrdinalIgnoreCase))
                {
                    string alternate = ShellTarget.AlternatePath(storage);
                    if(!alternate.StartsWith(plan.Path + "\\", StringComparison.OrdinalIgnoreCase))
                        changes.Add(new RegistryHistoryChange { Path = alternate });
                    changes.Add(new RegistryHistoryChange { Path = ShellTarget.AlternatePath(other) });
                }
            }
            if(!TryApplyChanges(description, storage, changes.ToArray(), out string error)) throw new IOException(error);
        }
    }
}
