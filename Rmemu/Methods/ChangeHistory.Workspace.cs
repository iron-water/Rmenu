using System;
using System.IO;
using System.Linq;

namespace Rmemu.Methods;

internal static partial class ChangeHistory
{
    internal static RegistryHistoryNode CaptureSnapshot(string path, bool shallow)
    {
        ValidatePath(path);
        return Capture(path, CurrentView, shallow);
    }

    // Keep a dialog's original snapshot intact. A second read here must never become the new before state.
    internal static bool TryApplyChanges(string description, string target, RegistryHistoryChange[] changes, out string error, Action verify = null)
    {
        bool success;
        lock(Gate)
        {
            LastFailureNeedsAdmin = false;
            try
            {
                ValidatePath(target);
                if(changes == null || changes.Length == 0) throw new InvalidDataException(nameof(changes));
                ValidateChanges(changes.ToList());
                var plan = changes.Select(item => new RegistryHistoryChange
                {
                    Path = item.Path, Before = CloneNode(item.Before), After = CloneNode(item.After)
                }).ToArray();
                if(plan.All(item => Equal(item.Before, item.After)))
                {
                    if(plan.Any(item => !MatchesSnapshot(item, CurrentView, true)))
                        throw new IOException(AppString.W("KeyChangedElsewhere"));
                    verify?.Invoke();
                    error = LastError = null;
                    return true;
                }
                success = ExecuteRegistryChange(description, target, plan, out error, verify);
            }
            catch(Exception ex)
            {
                error = AppString.W("ValueChangeFailed") + DescribeFailure(ex);
                success = false;
            }
            LastError = error;
        }
        if(success) Changed?.Invoke(null, EventArgs.Empty);
        return success;
    }
}
