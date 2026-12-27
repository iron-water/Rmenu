using Rmemu.Platform;
using Microsoft.Win32;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

internal static partial class Program
{
    private static void RunGuardAndScopeRegressions()
    {
        PerUserRegistrationsStayInCurrentUser();
        GuardDetectsAndRestoresTampering();
        GuardAdoptsOwnFileChanges();
        GuardContainerLocksBlockHijackWrites();
        PermissionDeniedWritesAreReportedTruthfully();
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
            using(var delta = RegistryEx.GetRegistryKey(root + @"\Delta", true, true)) delta.SetValue("", "delta");
            Check(ContextGuard.BuildBaseline(out string error), "guard baseline is written: " + error);
            Check(ContextGuard.Check().Count == 0, "the baseline immediately matches the current menu roots");

            // 模拟安装器（别的程序，直接用原生注册表 API 写入，不经 Rmemu 的写入通道）：新增一项、劫持一项的命令、删掉一项。
            string rootSub = RegistryEx.GetPathWithoutRoot(root);
            using(var gamma = Registry.CurrentUser.CreateSubKey(rootSub + @"\Gamma")) gamma.SetValue("", "gamma");
            using(var hijacked = Registry.CurrentUser.OpenSubKey(rootSub + @"\Alpha\command", true)) hijacked.SetValue("", "hijacked.exe %1");
            Registry.CurrentUser.DeleteSubKeyTree(rootSub + @"\Beta");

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

            // 用户在 Rmemu 里自己的改动（RegistryEx / ChangeHistory 的写入通道）必须同步进基线，不能报成“被其他程序改了”。
            RegistryEx.SetValue(root + @"\Alpha", "OwnFlag", "1");
            Check(ContextGuard.Check().Count == 0, "the guard baseline adopts Rmemu's own RegistryEx write instead of reporting a hijack");
            Check(ChangeHistory.TryMoveRegistration(root + @"\Delta", root + @"\Delta2", false, out error),
                "Rmemu's own rename of a menu item succeeds: " + error);
            Check(ContextGuard.Check().Count == 0, "the guard baseline follows Rmemu's own move instead of reporting a hijack");
            Check(ChangeHistory.IsOwnResult(root + @"\Delta2"), "the journal recognises Rmemu's own latest result for the moved item");

            // 模拟“本机制上线前留下的旧基线”（签名还是改之前的值）：Check 能从操作记录认出是 Rmemu 自己改的并自动接管。
            string oldSignature = null;
            using(JsonDocument document = JsonDocument.Parse(File.ReadAllText(baselinePath)))
            {
                foreach(JsonElement item in document.RootElement.GetProperty("Entries").EnumerateArray())
                    if(item.GetProperty("Path").GetString() == root + @"\Delta2") oldSignature = item.GetProperty("Signature").GetString();
            }
            Check(oldSignature != null, "the baseline contains the moved item");
            string staleSignature = new string('0', 64);
            File.WriteAllText(baselinePath, File.ReadAllText(baselinePath).Replace(oldSignature, staleSignature));
            ContextGuard.Invalidate();
            Check(ContextGuard.Check().Count == 0, "a stale baseline entry that matches Rmemu's own journal result is adopted silently");
            Check(!File.ReadAllText(baselinePath).Contains(staleSignature), "the adopted baseline signature is persisted");

            // 接管之后，真正的外来改动依然被报出来并可还原。
            using(var hijack2 = Registry.CurrentUser.OpenSubKey(rootSub + @"\Alpha\command", true)) hijack2.SetValue("", "hijacked2.exe %1");
            // A second operation can depend on another key but must never adopt its external changes.
            var previouslyConfirmed = ChangeHistory.ReadProtectionHistory().Next;
            var observed = ChangeHistory.CaptureSnapshot(root + @"\Alpha");
            var next = ChangeHistory.CaptureSnapshot(root + @"\Beta");
            var updated = ChangeHistory.CloneNode(next);
            updated.Values.Add(ChangeHistory.EncodeValue("OwnSetting", RegistryValueKind.DWord, 1));
            Check(ChangeHistory.TryApplyChanges("Write Beta, observe Alpha", root + @"\Beta", [
                ChangeHistory.PlanChange(root + @"\Alpha", observed, observed),
                ChangeHistory.PlanChange(root + @"\Beta", next, updated),
                new RegistryHistoryChange { Path = root + @"\Missing" }
            ], out error), "multi-key guard fixture: " + error);
            Check(!ChangeHistory.IsOwnResult(root + @"\Alpha") && !ChangeHistory.IsOwnResult(root + @"\Missing"),
                "a read-only precondition is not an edit or a deletion");
            Check(ContextGuard.Check().Any(change => change.Name == "Alpha"), "writing Beta does not adopt the external edit to Alpha");
            var current = ChangeHistory.ReadProtectionHistory().Next;
            Check(previouslyConfirmed != null && !ChangeHistory.TryUndoConfirmed(previouslyConfirmed, out error)
                && ReferenceEquals(current, ChangeHistory.ReadProtectionHistory().Next), "stale undo confirmation cannot target a newer entry");
            Check(ChangeHistory.TryUndoConfirmed(current, out error), "undo guarded multi-key transaction: " + error);
            Check(!ChangeHistory.IsOwnResult(root + @"\Alpha"), "a state that Rmemu never wrote is not treated as an own change");
            Check(ContextGuard.Check().Any(change => change.Kind == GuardChangeKind.Changed && change.Name == "Alpha"),
                "external changes are still reported after adopting Rmemu's own changes");
            Check(ContextGuard.Restore(ContextGuard.Check().ToList(), out error), "guard restores the later external change: " + error);
            Check(ContextGuard.Check().Count == 0, "guard is clean again after restoring the later external change");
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

    /// <summary>
    /// 防劫持源头锁：锁住菜单根（容器 + 其下所有键）后，外部写入（新建/改值/删键）全部被系统拒绝；
    /// 来源应用可识别；Rmemu 自己的写入（RegistryEx/ChangeHistory）临时放行并在完成后重新上锁；解锁/关闭保护后恢复可写。
    /// </summary>
    private static void GuardContainerLocksBlockHijackWrites()
    {
        string classes = Fixture + @"\Classes";
        string classesRoot = @"HKEY_CURRENT_USER\" + classes;
        string locksPath = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-guard-locks.json");
        string baselinePath = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-guard-block.json");
        string[] previousRoots = ContextGuard.RootOverride, previousFiles = ContextGuard.FileRootOverride;
        string previousBaseline = ContextGuard.BaselinePathOverride;
        string previousStore = GuardLocks.StoreRootOverride, previousLocks = GuardLocks.LocksPathOverride, previousSource = HijackSource.ClassesRootOverride;
        string menuRoot = @"HKEY_CLASSES_ROOT\*\shell";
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

            using(var good = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good", true, true))
            {
                good.SetValue("", "good");
                using var goodCmd = good.CreateSubKey("command");
                goodCmd.SetValue("", "good.exe %1");
            }
            Check(ContextGuard.BuildBaseline(out string error), "guard baseline (hijack fixture) is written: " + error);

            // 模拟夸克网盘式劫持：应用往 HKCU\Software\Classes\*\shell 塞一个带 command 的菜单项。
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

            // 「禁止此应用」：删除该项 + 锁住它所在的菜单根（容器与全部键）。
            Check(ContextGuard.Restore(new[] { hijack }, out error), "the reported hijack item can be removed: " + error);
            Check(GuardLocks.LockRoot(GuardLocks.RootOf(hijack.Path) ?? hijack.Path, hijack.SourceApp, hijack.SourcePath, out error), "the menu root can be locked: " + error);
            Check(GuardLocks.IsLocked(fixtureRoot + @"\Anything"), "the locked root reports every path under it as locked");
            Check(GuardLocks.List().Any(r => r.Path == menuRoot && r.AppName == hijack.SourceApp && r.StorePath == fixtureRoot),
                "the root lock is persisted with its source app");

            // 源头封锁：别的程序（普通注册表写入）不能再往锁住的菜单根里新建/修改/删除任何东西。
            string rawRoot = RegistryEx.GetPathWithoutRoot(fixtureRoot); // HKCU 下的相对路径
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot, true); using var sub = key.CreateSubKey("Rogue"); }),
                "a locked menu root rejects new subkeys from other writers");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot, true); key.SetValue("", "edited"); }),
                "a locked menu root rejects value edits on the container");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot + @"\Good", true); key.SetValue("", "hijacked"); }),
                "a locked menu root rejects value edits on existing items");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot + @"\Good\command", true); key.SetValue("", "evil.exe %1"); }),
                "a locked menu root rejects command hijacks on existing items");
            bool deleteDenied = false;
            try { Registry.CurrentUser.DeleteSubKeyTree(rawRoot + @"\Good"); }
            catch(UnauthorizedAccessException) { deleteDenied = true; }
            catch(System.Security.SecurityException) { deleteDenied = true; }
            catch(ArgumentException) { deleteDenied = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good") != null; } // .NET 把被拒绝的打开报成“子键不存在”
            Check(deleteDenied && RegistryEx.GetRegistryKey(fixtureRoot + @"\Good") != null, "a locked menu root rejects deleting existing items");

            // Rmemu 自己的写入（写入期间用 WriteScope 临时放行，如 NewShellDialog/ChangeHistory 的做法）
            // 透过锁完成，完成后连同新建的键一起重新上锁。
            using(GuardLocks.WriteScope(new[] { fixtureRoot + @"\RmemuAdded" }))
            using(var key = RegistryEx.GetRegistryKey(fixtureRoot + @"\RmemuAdded", true, true))
            {
                key.SetValue("", "added by rmemu");
                using var cmd = key.CreateSubKey("command");
                cmd.SetValue("", "app.exe");
            }
            using(var added = RegistryEx.GetRegistryKey(fixtureRoot + @"\RmemuAdded\command"))
                Check((string)added?.GetValue("") == "app.exe", "Rmemu's own add-item write passes through the lock");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot, true); using var sub = key.CreateSubKey("Rogue2"); }),
                "the root is locked again right after Rmemu's write");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot + @"\RmemuAdded", true); key.SetValue("", "hijacked"); }),
                "the item Rmemu just created is locked again after the write");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot + @"\RmemuAdded", true); using var sub = key.CreateSubKey("command"); }),
                "the item Rmemu just created rejects new subkeys again after the write");

            // ChangeHistory 事务（改值）也走同一个放行作用域。
            Check(ChangeHistory.TrySetRegistryValue("regression: locked write", fixtureRoot + @"\RmemuAdded", "Flag", "1", RegistryValueKind.String, out error),
                "ChangeHistory writes work while the root is locked: " + error);
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot + @"\RmemuAdded", true); key.SetValue("Flag", "2"); }),
                "the root is locked again after the ChangeHistory write");

            // 解锁：去掉拒绝 ACE，外部写入恢复。
            GuardLockRecord record = GuardLocks.List().First(r => r.Path == menuRoot && r.AppName == hijack.SourceApp);
            Check(GuardLocks.Unlock(record, out error), "the root lock can be removed: " + error);
            Check(!GuardLocks.IsLocked(fixtureRoot + @"\Good"), "the unlocked root reports as unlocked");
            using(var key = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good", true)) key.SetValue("", "writable again");
            using(var reread = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good")) Check((string)reread.GetValue("") == "writable again", "the root accepts writes again after unlocking");

            // 全局防劫持锁定：一次锁住全部菜单根（在夹子里验证 16 个根都上了锁）。
            Check(GuardLocks.EnableProtection(out error), "global protection can be enabled: " + error);
            Check(GuardLocks.IsProtectionEnabled && GuardLocks.List().Count(r => string.IsNullOrEmpty(r.AppName)) == ContextGuard.RegistryRoots.Length,
                "global protection locks every menu root");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot, true); using var sub = key.CreateSubKey("Rogue3"); }),
                "global protection blocks writes on the menu root too");

            // 重装清空配置 / 锁文件丢失后的自愈：ACL 才是事实源。只剩 ACL 锁、锁记录没了时：
            // 外部写入仍被拒；Rmemu 自己写入仍能透锁（WriteScope 按真实 ACL 判断）；Reconcile 从 ACL 恢复记录。
            File.Delete(locksPath);
            GuardLocks.Invalidate();
            Check(!GuardLocks.IsProtectionEnabled, "without the lock record file the record-based state looks unprotected");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot, true); using var sub = key.CreateSubKey("Rogue4"); }),
                "the ACL lock still blocks other writers after the lock record file is lost");
            Check(GuardLocks.IsLocked(fixtureRoot + @"\Good"), "IsLocked falls back to the real ACL when the lock records are gone");
            using(var key = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good", true)) key.SetValue("", "write through an acl-only lock");
            using(var reread = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good"))
                Check((string)reread.GetValue("") == "write through an acl-only lock", "Rmemu writes pass through the lock even when the lock records are missing");
            Check(WriteDenied(() => { using var key = Registry.CurrentUser.OpenSubKey(rawRoot + @"\Good", true); key.SetValue("", "hijacked"); }),
                "the root is locked again right after an ACL-only lift");
            Check(GuardLocks.ReconcileFromRegistry() == ContextGuard.RegistryRoots.Length && GuardLocks.IsProtectionEnabled,
                "ReconcileFromRegistry rebuilds the lock records from the real ACLs");
            Check(GuardLocks.List().Count(r => string.IsNullOrEmpty(r.AppName)) == ContextGuard.RegistryRoots.Length,
                "the rebuilt records are persisted as global protection locks");

            Check(GuardLocks.DisableProtection(out error), "global protection can be disabled: " + error);
            Check(!GuardLocks.IsProtectionEnabled, "global protection is off after disabling");
            using(var key = RegistryEx.GetRegistryKey(fixtureRoot + @"\Good", true)) key.SetValue("", "writable after disable");
        }
        finally
        {
            try
            {
                GuardLocks.DisableProtection(out _);
                foreach(GuardLockRecord leftover in GuardLocks.List().ToList()) GuardLocks.Unlock(leftover, out _);
            }
            catch(Exception) { }
            RegistryEx.DeleteKeyTree(classesRoot);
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
        }
    }

    /// <summary>文件型菜单（SendTo/WinX）：Rmemu 自己的改动（NoteOwnFiles）同步进基线，外来的文件改动仍被报出。</summary>
    private static void GuardAdoptsOwnFileChanges()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Rmemu.Regression-GuardFiles-" + Guid.NewGuid().ToString("N"));
        string baselinePath = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-guard-files.json");
        string[] previousRoots = ContextGuard.RootOverride, previousFiles = ContextGuard.FileRootOverride;
        string previousBaseline = ContextGuard.BaselinePathOverride;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(System.IO.Path.Combine(dir, "a.lnk"), "shortcut-a");
            File.WriteAllText(System.IO.Path.Combine(dir, "b.lnk"), "shortcut-b");
            ContextGuard.RootOverride = new string[0];
            ContextGuard.FileRootOverride = new[] { dir };
            ContextGuard.BaselinePathOverride = baselinePath;
            ContextGuard.Invalidate();
            Check(ContextGuard.BuildBaseline(out string error), "file guard baseline is written: " + error);
            Check(ContextGuard.Check().Count == 0, "the file guard baseline immediately matches the folder");

            // Rmemu 自己改了一个文件、删了另一个文件（如用户删了 SendTo 快捷方式）→ 同步进基线，守护不报。
            File.WriteAllText(System.IO.Path.Combine(dir, "a.lnk"), "shortcut-a-renamed");
            File.Delete(System.IO.Path.Combine(dir, "b.lnk"));
            Check(ContextGuard.Check().Any(change => change.Kind == GuardChangeKind.FileChanged || change.Kind == GuardChangeKind.FileRemoved),
                "before adopting the committed file images the guard reports both changes");
            string unrelated = System.IO.Path.Combine(dir, "external.lnk");
            File.WriteAllText(unrelated, "unrelated external change");
            ContextGuard.NoteOwnFileChanges(new (string Path, byte[] Content)[]
            {
                (System.IO.Path.Combine(dir, "a.lnk"), System.Text.Encoding.UTF8.GetBytes("shortcut-a-renamed")),
                (System.IO.Path.Combine(dir, "b.lnk"), null),
                (System.IO.Path.Combine(dir, "outside", "c.lnk"), new byte[] { 42 })
            });
            ContextGuard.Invalidate();
            var pending = ContextGuard.Check();
            Check(pending.Count == 1 && pending[0].Kind == GuardChangeKind.FileAdded && pending[0].Path == unrelated,
                "a file batch cannot claim unrelated changes in the same directory or outside a monitored root");
            File.Delete(unrelated);
            Check(ContextGuard.Check().Count == 0, "the file guard baseline follows Rmemu's own file changes");

            // 别的程序改了文件 → 仍然报出并可还原。
            File.WriteAllText(System.IO.Path.Combine(dir, "a.lnk"), "hijacked-by-other-app");
            List<GuardChange> changes = ContextGuard.Check().ToList();
            Check(changes.Any(change => change.Kind == GuardChangeKind.FileChanged && change.Name == "a.lnk"),
                "an external file change is still reported after own file changes were adopted");
            Check(ContextGuard.Restore(changes, out error), "guard restores the external file change: " + error);
            Check(File.ReadAllText(System.IO.Path.Combine(dir, "a.lnk")) == "shortcut-a-renamed", "the restored file carries the adopted baseline content");
            Check(ContextGuard.Check().Count == 0, "the file guard is clean again after restoring");
        }
        finally
        {
            ContextGuard.RootOverride = previousRoots;
            ContextGuard.FileRootOverride = previousFiles;
            ContextGuard.BaselinePathOverride = previousBaseline;
            ContextGuard.Invalidate();
            try { Directory.Delete(dir, true); } catch(Exception) { }
            if(File.Exists(baselinePath)) File.Delete(baselinePath);
        }
    }

    private static bool WriteDenied(Action write)
    {
        try { write(); return false; }
        catch(UnauthorizedAccessException) { return true; }
        catch(System.Security.SecurityException) { return true; }
    }

    /// <summary>
    /// 权限被拒绝时要如实报“无权写入”（并提示需要管理员权限），不能谎称“注册项已被删除”：
    /// .NET 的 OpenSubKey(writable:true) 在访问被拒时返回 null，之前因此被当成键不存在。
    /// </summary>
    private static void PermissionDeniedWritesAreReportedTruthfully()
    {
        string path = @"HKEY_CURRENT_USER\" + Fixture + @"\GuardDenied";
        var deny = new RegistryAccessRule(WindowsIdentity.GetCurrent().User, RegistryRights.SetValue | RegistryRights.CreateSubKey,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        try
        {
            using(var target = RegistryEx.GetRegistryKey(path, true, true)) target.SetValue("", "denied");
            using(RegistryKey target = RegistryEx.GetRegistryKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions))
            {
                RegistrySecurity security = target.GetAccessControl(AccessControlSections.Access);
                security.AddAccessRule(deny);
                target.SetAccessControl(security);
            }
            bool written = ChangeHistory.TrySetRegistryValue("regression: denied write", path, "Flag", "1", RegistryValueKind.String, out string deniedError);
            Check(!written && ChangeHistory.LastFailureNeedsAdmin, "a write blocked by permissions is reported as a permissions problem: " + deniedError);
            Check(deniedError != null && deniedError.Contains(AppString.W("WriteAccessDenied", path)),
                "the permission failure says the key cannot be written: " + deniedError);
            Check(deniedError != null && !deniedError.Contains(AppString.W("KeyDeleted", path)),
                "a denied write is not reported as a deleted key");
        }
        finally
        {
            using(RegistryKey target = RegistryEx.GetRegistryKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions))
            {
                if(target != null)
                {
                    RegistrySecurity security = target.GetAccessControl(AccessControlSections.Access);
                    security.RemoveAccessRuleAll(deny);
                    target.SetAccessControl(security);
                }
            }
            RegistryEx.DeleteKeyTree(path);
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
