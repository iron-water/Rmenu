using Rmemu.Platform;
using Microsoft.Win32;
using Rmemu.Methods;
using System;
using System.IO;
using System.Linq;

internal static partial class Program
{
    private static void RunGuardAndScopeRegressions()
    {
        PerUserRegistrationsStayInCurrentUser();
        GuardDetectsAndRestoresTampering();
        GuardBlocksHijackerWithPlaceholderLock();
        Windows11MenuModeDetectionIsReadOnly();
    }

    /// <summary>每用户安装的软件把菜单项写在 HKCU\Software\Classes：对它的移动/停用必须也落在 HKCU。</summary>
    private static void PerUserRegistrationsStayInCurrentUser()
    {
        string leaf = "Rmemu.Regression-" + Guid.NewGuid().ToString("N");
        string userPath = @"HKEY_CURRENT_USER\Software\Classes\" + leaf;
        string hkcrPath = @"HKEY_CLASSES_ROOT\" + leaf;
        try
        {
            using(var key = RegistryEx.GetRegistryKey(userPath + @"\shell\open", true, true))
                key.SetValue("", "per-user verb");
            Check(RegistryScope.TryGetClassesSubPath(hkcrPath, out string sub) && sub == leaf,
                "a HKEY_CLASSES_ROOT path maps to a Classes sub path");
            Check(RegistryScope.IsPerUser(hkcrPath),
                "a key that only exists in HKCU\\Software\\Classes is recognised as per-user");
            Check(RegistryScope.SiblingTarget(hkcrPath, hkcrPath + @"\shell\-open") == userPath + @"\shell\-open",
                "the sibling of a per-user key is created inside HKCU\\Software\\Classes");

            Check(ChangeHistory.TryMoveRegistration(hkcrPath + @"\shell\open", hkcrPath + @"\shell\renamed", false, out string error),
                "moving a per-user registration works without machine-wide rights: " + error);
            using(var moved = RegistryEx.GetRegistryKey(userPath + @"\shell\renamed"))
                Check(moved != null && (string)moved.GetValue("") == "per-user verb",
                    "the moved per-user key keeps its data in the HKCU store");
            Check(ChangeHistory.TryUndoLast(out error), "undo restores the per-user move: " + error);
            using(var restored = RegistryEx.GetRegistryKey(userPath + @"\shell\open"))
                Check(restored != null && (string)restored.GetValue("") == "per-user verb",
                    "undo puts the per-user registration back where it was");
        }
        finally { RegistryEx.DeleteKeyTree(userPath); }
    }

    /// <summary>守护：新增/修改/删除都要被识别，并能用基线快照还原。</summary>
    private static void GuardDetectsAndRestoresTampering()
    {
        string root = @"HKEY_CURRENT_USER\" + Fixture + @"\GuardRoot";
        string baselinePath = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-guard.json");
        string[] previousRoots = ContextGuard.RootOverride, previousFiles = ContextGuard.FileRootOverride;
        string previousBaseline = ContextGuard.BaselinePathOverride;
        try
        {
            ContextGuard.RootOverride = new[] { root };
            ContextGuard.FileRootOverride = new string[0];
            ContextGuard.BaselinePathOverride = baselinePath;
            ContextGuard.Invalidate();
            using(var alpha = RegistryEx.GetRegistryKey(root + @"\Alpha", true, true))
            {
                alpha.SetValue("", "alpha");
                using(var command = alpha.CreateSubKey("command")) command.SetValue("", "alpha.exe %1");
            }
            using(var beta = RegistryEx.GetRegistryKey(root + @"\Beta", true, true)) beta.SetValue("", "beta");
            Check(ContextGuard.BuildBaseline(out string error), "guard baseline is written: " + error);
            Check(ContextGuard.Check().Count == 0, "the baseline immediately matches the current menu roots");

            // 模拟安装器：新增一项、劫持一项的命令、删掉一项。
            using(var gamma = RegistryEx.GetRegistryKey(root + @"\Gamma", true, true)) gamma.SetValue("", "gamma");
            using(var hijacked = RegistryEx.GetRegistryKey(root + @"\Alpha\command", true)) hijacked.SetValue("", "hijacked.exe %1");
            RegistryEx.DeleteKeyTree(root + @"\Beta");

            var changes = ContextGuard.Check();
            Check(changes.Any(change => change.Kind == GuardChangeKind.Added && change.Name == "Gamma"),
                "guard reports a newly added menu item");
            Check(changes.Any(change => change.Kind == GuardChangeKind.Changed && change.Name == "Alpha"),
                "guard reports a modified menu item");
            Check(changes.Any(change => change.Kind == GuardChangeKind.Removed && change.Name == "Beta"),
                "guard reports a removed menu item");

            Check(ContextGuard.Restore(changes, out error), "guard restores every detected change: " + error);
            using(var gamma = RegistryEx.GetRegistryKey(root + @"\Gamma")) Check(gamma == null, "restore removes the item added after the baseline");
            using(var command = RegistryEx.GetRegistryKey(root + @"\Alpha\command"))
                Check((string)command.GetValue("") == "alpha.exe %1", "restore rewrites the hijacked command");
            using(var beta = RegistryEx.GetRegistryKey(root + @"\Beta"))
                Check(beta != null && (string)beta.GetValue("") == "beta", "restore recreates the removed item from the baseline snapshot");
            Check(ContextGuard.Check().Count == 0, "the menu roots match the baseline again after restoring");
        }
        finally
        {
            ContextGuard.RootOverride = previousRoots;
            ContextGuard.FileRootOverride = previousFiles;
            ContextGuard.BaselinePathOverride = previousBaseline;
            ContextGuard.Invalidate();
            RegistryEx.DeleteKeyTree(root);
            if(File.Exists(baselinePath)) File.Delete(baselinePath);
        }
    }

    /// <summary>防劫持占位锁：被阻止的菜单项路径拒绝写入；来源应用可识别；守护忽略占位键；解锁后恢复可写。</summary>
    private static void GuardBlocksHijackerWithPlaceholderLock()
    {
        string classes = Fixture + @"\Classes";
        string classesRoot = @"HKEY_CURRENT_USER\" + classes;
        string locksPath = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-guard-locks.json");
        string baselinePath = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-guard-block.json");
        string[] previousRoots = ContextGuard.RootOverride, previousFiles = ContextGuard.FileRootOverride;
        string previousBaseline = ContextGuard.BaselinePathOverride;
        string previousStore = GuardLocks.StoreRootOverride, previousLocks = GuardLocks.LocksPathOverride, previousSource = HijackSource.ClassesRootOverride;
        string menuRoot = @"HKEY_CLASSES_ROOT\*\shell";
        string hijackMenuPath = menuRoot + @"\RmemuHijackDemo";
        string fixtureRoot = classesRoot + @"\*\shell";
        string fixtureStorePath = fixtureRoot + @"\RmemuHijackDemo";
        try
        {
            // 存储、锁文件、来源解析全部指到测试夹子，不碰真实 Classes 与真实锁文件。
            GuardLocks.StoreRootOverride = classesRoot;
            GuardLocks.LocksPathOverride = locksPath;
            HijackSource.ClassesRootOverride = classesRoot;
            HijackSource.ResetCache();
            ContextGuard.RootOverride = new[] { fixtureRoot };
            ContextGuard.FileRootOverride = new string[0];
            ContextGuard.BaselinePathOverride = baselinePath;
            ContextGuard.Invalidate();
            GuardLocks.Invalidate();

            using(var good = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good", true, true)) good.SetValue("", "good");
            Check(ContextGuard.BuildBaseline(out string error), "guard baseline (hijack fixture) is written: " + error);

            // 模拟劫持：应用把菜单项加到 HKCU\Software\Classes\*\shell，并写入指向 notepad.exe 的命令。
            string notepad = System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe");
            using(var bad = RegistryEx.GetRegistryKey(fixtureStorePath, true, true))
            {
                bad.SetValue("", "hijack");
                using(var command = bad.CreateSubKey("command")) command.SetValue("", "\"" + notepad + "\" \"%1\"");
            }
            var changes = ContextGuard.Check();
            GuardChange hijack = changes.FirstOrDefault(c => c.Kind == GuardChangeKind.Added && c.Name == "RmemuHijackDemo");
            Check(hijack != null, "guard reports the hijack item added under the user classes store");
            Check(hijack != null && !string.IsNullOrEmpty(hijack.SourceApp) && string.Equals(hijack.SourcePath, notepad, StringComparison.OrdinalIgnoreCase),
                "guard resolves the hijacking app from the command executable: " + (hijack?.SourceApp ?? "<none>") + " / " + (hijack?.SourcePath ?? "<none>"));

            // 移除劫持项，并在原路径建占位锁（防劫持）。
            Check(ContextGuard.Restore(new[] { hijack }, out error), "the reported hijack item can be removed: " + error);
            Check(GuardLocks.Lock(hijackMenuPath, hijack.SourceApp, hijack.SourcePath, out error), "the hijack path can be placeholder-locked: " + error);
            Check(GuardLocks.IsPlaceholderPath(hijackMenuPath), "the locked hijack path is recognized as a placeholder");
            Check(GuardLocks.List().Any(r => r.Path == hijackMenuPath && r.AppName == hijack.SourceApp && r.StorePath == fixtureStorePath),
                "the placeholder lock is persisted with its source app");

            // 占位键拒绝写入：写值 / 建子键 / 删除。
            string raw = RegistryEx.GetPathWithoutRoot(fixtureStorePath);
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(raw, true); key.SetValue("", "again"); }),
                "a placeholder-locked key rejects value writes");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(raw, true); using var sub = key.CreateSubKey("command"); }),
                "a placeholder-locked key rejects new subkeys");
            bool deleteDenied = false;
            try { Registry.CurrentUser.DeleteSubKeyTree(raw); }
            catch(UnauthorizedAccessException) { deleteDenied = true; }
            catch(System.Security.SecurityException) { deleteDenied = true; }
            catch(ArgumentException) { deleteDenied = RegistryEx.GetRegistryKey(fixtureStorePath) != null; } // .NET 把被拒绝的打开报成“子键不存在”
            Check(deleteDenied, "a placeholder-locked key rejects deletion");
            Check(RegistryEx.GetRegistryKey(fixtureStorePath) != null, "the placeholder key still exists after the denied delete");
            Check(ContextGuard.Check().Count(c => c.Kind == GuardChangeKind.Added) == 0,
                "guard ignores the placeholder key instead of reporting it as a hijack");

            // 解锁后恢复可写。
            Check(GuardLocks.Unlock(hijackMenuPath, out error), "the placeholder lock can be removed: " + error);
            Check(!GuardLocks.IsPlaceholderPath(hijackMenuPath) && RegistryEx.GetRegistryKey(fixtureStorePath) == null,
                "unlock deletes the empty placeholder key");
            using(var again = RegistryEx.GetRegistryKey(fixtureStorePath, true, true)) again.SetValue("", "write after unlock");
            using(var reread = RegistryEx.GetRegistryKey(fixtureStorePath)) Check((string)reread.GetValue("") == "write after unlock", "the path accepts writes again after unlocking");
        }
        finally
        {
            try { GuardLocks.Unlock(hijackMenuPath, out _); }
            catch(Exception) { }
            GuardLocks.StoreRootOverride = previousStore;
            GuardLocks.LocksPathOverride = previousLocks;
            GuardLocks.Invalidate();
            HijackSource.ClassesRootOverride = previousSource;
            HijackSource.ResetCache();
            ContextGuard.RootOverride = previousRoots;
            ContextGuard.FileRootOverride = previousFiles;
            ContextGuard.BaselinePathOverride = previousBaseline;
            ContextGuard.Invalidate();
            if(File.Exists(locksPath)) File.Delete(locksPath);
            if(File.Exists(baselinePath)) File.Delete(baselinePath);
            RegistryEx.DeleteKeyTree(classesRoot);
        }
    }

    private static bool WriteDenied(Action write)
    {
        try { write(); return false; }
        catch(UnauthorizedAccessException) { return true; }
        catch(System.Security.SecurityException) { return true; }
    }

    /// <summary>Windows 11 经典菜单开关：只验证只读检测（测试绝不碰用户真实设置）。</summary>
    private static void Windows11MenuModeDetectionIsReadOnly()
    {
        bool windows11 = Win11MenuMode.IsWindows11;
        Check(windows11 == (Environment.OSVersion.Version.Build >= 22000), "Windows 11 detection follows the build number");
        bool classic = Win11MenuMode.ClassicMenuEnabled;
        Check(classic == Win11MenuMode.ClassicMenuEnabled, "the classic menu state can be read without side effects");
    }
}
