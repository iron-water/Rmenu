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

    /// <summary>Windows 11 经典菜单开关：只验证只读检测（测试绝不碰用户真实设置）。</summary>
    private static void Windows11MenuModeDetectionIsReadOnly()
    {
        bool windows11 = Win11MenuMode.IsWindows11;
        Check(windows11 == (Environment.OSVersion.Version.Build >= 22000), "Windows 11 detection follows the build number");
        bool classic = Win11MenuMode.ClassicMenuEnabled;
        Check(classic == Win11MenuMode.ClassicMenuEnabled, "the classic menu state can be read without side effects");
    }
}
