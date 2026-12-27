using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows7.0")]

internal static partial class Program
{
    private static readonly string Fixture = @"Software\Rmemu.Regression\" + Guid.NewGuid().ToString("N");
    private static readonly string Path = @"HKEY_CURRENT_USER\" + Fixture;

    [STAThread]
    private static int Main(string[] args)
    {
        if(args.Length == 0) return RunIsolated();
        // Child operations (including undo) are only valid in the temporary copy created below.
        string home = System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if(!string.Equals(home, Environment.GetEnvironmentVariable("RMEMU_REGRESSION_HOME"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run the regression runner without child arguments to create an isolated workspace.");
        string config = System.IO.Path.Combine(home, "Config");
        Directory.CreateDirectory(config);
        if(!string.Equals(config, AppConfig.ConfigDir, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The temporary configuration directory is not writable.");
        AppString.LoadStrings();
        if(args[0] == "--undo-child")
        {
            bool restored = ChangeHistory.TryUndoLast(out string restoreError);
            if(!restored) Console.Error.WriteLine(restoreError);
            return restored ? 0 : 1;
        }
        if(args[0] == "--invalid-journal-child")
        {
            bool rejected = ChangeHistory.Entries.Count == 0 && ChangeHistory.LastError != null && !ChangeHistory.CanUndo
                && !ChangeHistory.TrySetRegistryValue("must refuse", Path + @"\Rejected", "Value", "never", RegistryValueKind.String, out _);
            return rejected ? 0 : 1;
        }
        if(args[0] == "--instance-owner-child")
        {
            if(SingleInstance.IsRunning()) return 1;
            Console.WriteLine("READY");
            Console.ReadLine();
            return 0;
        }
        if(args[0] == "--instance-contender-child") return SingleInstance.IsRunning() ? 0 : 1;
        if(args[0] == "--journal-writer-child")
        {
            if(args.Length != 2 || !args[1].StartsWith(@"HKEY_CURRENT_USER\Software\Rmemu.Regression\", StringComparison.Ordinal)) return 1;
            return ChangeHistory.TrySetRegistryValue("concurrent child fixture", args[1], "Value", "child", RegistryValueKind.String, out _) ? 0 : 1;
        }
        if(args[0] != "--isolated") throw new ArgumentException("Unknown regression argument.");
        try
        {
            CoreIsHeadless();
            TrustedRecoveryStoreRejectsUntrustedMetadata();
            ElevatedHistoryIgnoresUserControlledJournal();
            CatalogReadDoesNotWrite();
            RuleReadsAndExplicitEdits();
            SettingsReadDoesNotPersistConfiguration();
            VisibilityUndoPreservesData();
            RegistrySecurityIsPreservedByUndoAndMoves();
            ExternalChangesPreventUndo();
            ExtensionMoveIsReversible();
            NoOpVisibilityDoesNotWrite();
            StaleRegistrationsAreNotRecreated();
            ExtensionReadsFollowExternalMoves();
            EnablingPreservesOtherCommandFlags();
            FailedApplyRollsBackCompletedWrites();
            JournalFailureRollsBackChangeAndUndo();
            ElevatedRejectedStagingFileIsPreserved();
            CreatedAncestorsAreRemovedByUndo();
            DisabledAppearanceStillNormalizesMarkers();
            SnapshotLimitsPreventMutation();
            RegistryCopiesPreserveUnexpandedData();
            DownloadWritesPreserveExistingFiles();
            UpdateScheduleHandlesFutureDates();
            ConfigSelectionHandlesUnwritableDirectories();
            WorkspaceStringsAreComplete();
            ManifestParsingIsNamespacedAndReadOnly();
            UnpackagedScannerRequiresRegisteredInprocClass();
            SingleInstanceReservesStartupBeforeWindowCreation();
            InvalidJournalIsPreserved();
            RunDeletionAndBackupRegressions();
            RunGuardAndScopeRegressions();
            Rmemu.Regression.ShellTargetChecks.Run();
            Rmemu.Regression.CommandEditorChecks.Run();
            Rmemu.Regression.AnalysisChecks.Run();
            Rmemu.Regression.RuleChecks.Run();
            Rmemu.Regression.SceneOptionChecks.Run();
            Rmemu.Regression.BlockedCatalogChecks.Run();
            Rmemu.Regression.CascadeChecks.Run();
            Rmemu.Regression.FileVisibilityChecks.Run();
            Rmemu.Regression.ShortcutTransactionChecks.Run();
            Rmemu.Regression.ShortcutMenuChecks.Run();
            Rmemu.Regression.CatalogChecks.Run();
            Rmemu.Regression.ApplicationRegistrationChecks.Run();
            Rmemu.Regression.RemovalChecks.Run();
            Rmemu.Regression.ThemeChecks.Run();
            Rmemu.Regression.SourceChecks.Run();
            Rmemu.Regression.ShellNewChecks.Run();
            Rmemu.Regression.ShellNewOrderChecks.Run();
            Rmemu.Regression.SpecialChecks.Run();
            WorkspaceRegressions();
            Rmemu.Regression.MigrationChecks.Run();
            // This intentionally invalidates the parent process journal. It must be the last writer.
            PersistedJournalSurvivesProcessRestart();
            Console.WriteLine("PASS all isolated core regression scenarios");
            return 0;
        }
        catch(Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(Fixture, throwOnMissingSubKey: false);
            if(ChangeHistory.IsElevated && AppConfig.ConfigDir.StartsWith(System.IO.Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            {
                string leaf = System.IO.Path.GetDirectoryName(ChangeHistory.StoragePath);
                if(Directory.Exists(leaf))
                {
                    TrustedRecoveryStore.ValidateDirectory(leaf);
                    Directory.Delete(leaf, true);
                }
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        string root = AppContext.BaseDirectory;
        while(root != null && !File.Exists(System.IO.Path.Combine(root, "Rmemu.sln"))) root = System.IO.Path.GetDirectoryName(root);
        return root;
    }

    private static int RunIsolated()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Rmemu.Regression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach(string file in Directory.GetFiles(AppContext.BaseDirectory))
                File.Copy(file, System.IO.Path.Combine(directory, System.IO.Path.GetFileName(file)));
            ProcessStartInfo start = new ProcessStartInfo(System.IO.Path.Combine(directory, "Rmemu.Regression.exe"), "--isolated") { UseShellExecute = false };
            start.Environment["RMEMU_REGRESSION_HOME"] = directory;
            //隔离副本在临时目录，仓库根（languages/ 与 Rmemu.sln）只能靠环境变量告知。
            string repoRoot = FindRepositoryRoot();
            if(repoRoot != null) start.Environment["RMEMU_REPO_ROOT"] = repoRoot;
            using(var process = Process.Start(start))
            {
                if(!process.WaitForExit(60000)) { process.Kill(true); throw new TimeoutException("Regression process exceeded 60 seconds."); }
                return process.ExitCode;
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    private static ShellTarget NewVerb(string name)
    {
        using(var key = Registry.CurrentUser.CreateSubKey(Fixture + @"\shell\" + name))
        {
            key.SetValue("MUIVerb", "Regression " + name);
            key.SetValue("OriginalBinary", new byte[] { 0, 1, 127, 255 }, RegistryValueKind.Binary);
            key.SetValue("OriginalMulti", new[] { "甲", "beta" }, RegistryValueKind.MultiString);
            using(var command = key.CreateSubKey("command")) command.SetValue("", "notepad.exe \"%1\"");
        }
        return new ShellTarget(Path + @"\shell\" + name);
    }

    private static void CatalogReadDoesNotWrite()
    {
        int before = ChangeHistory.Entries.Count;
        var item = NewVerb("Bind");
        var original = ChangeHistory.CaptureSnapshot(item.RegPath);
        var row = ShellCatalog.Load("CustomRegPath", Path, default).Single(entry => entry.Source == item.RegPath);
        Check(row.Enabled == true && row.CanToggle && row.Target.ReadVisibility(), "catalog reads existing enabled state");
        Check(ChangeHistory.SameRuleTemplate(original, ChangeHistory.CaptureSnapshot(item.RegPath)), "loading the catalog preserves the entire verb");
        Check(ChangeHistory.Entries.Count == before, "loading the catalog does not create a change entry");
    }

    private static void VisibilityUndoPreservesData()
    {
        var item = NewVerb("Visibility");
        string path = item.RegPath;
        Check(ChangeHistory.TrySetShellVisibility(item, true, false, out bool actual, out string error) && !actual, "disable succeeds: " + error);
        Check(!item.ReadVisibility(), "read back confirms disabled state");
        Check(ChangeHistory.TryUndoLast(out string undoError) && new ShellTarget(path).ReadVisibility(), "undo restores enabled state: " + undoError);
        Check(Registry.GetValue(path, "LegacyDisable", null) == null && Registry.GetValue(path, "ProgrammaticAccessOnly", null) == null,
            "undo restores absent visibility values");
        Check(((byte[])Registry.GetValue(path, "OriginalBinary", null)).SequenceEqual(new byte[] { 0, 1, 127, 255 }), "undo preserves binary data");
        Check(((string[])Registry.GetValue(path, "OriginalMulti", null)).SequenceEqual(new[] { "甲", "beta" }), "undo preserves multi-string data");
        Check((string)Registry.GetValue(path + "\\command", "", null) == "notepad.exe \"%1\"", "undo preserves command child");
    }

    private static void ExternalChangesPreventUndo()
    {
        var item = NewVerb("Conflict");
        item.SetVisibility(true, false);
        Registry.SetValue(item.RegPath, "ExternalChange", "keep me");
        Check(!ChangeHistory.TryUndoLast(out string refusal) && refusal.Contains(AppString.W("UndoConflict")), "undo refuses external registry changes");
        Check((string)Registry.GetValue(item.RegPath, "ExternalChange", null) == "keep me" && !item.ReadVisibility(),
            "refused undo preserves external data and disabled state");
        using(var key = Registry.CurrentUser.OpenSubKey(Fixture + @"\shell\Conflict", true)) key.DeleteValue("ExternalChange");
        Check(ChangeHistory.TryUndoLast(out _) && item.ReadVisibility(), "undo succeeds after caller resolves conflict");
    }

    private static void ExtensionMoveIsReversible()
    {
        Guid id = Guid.NewGuid();
        string relative = Fixture + @"\shellex\ContextMenuHandlers\" + id.ToString("B");
        using(var key = Registry.CurrentUser.CreateSubKey(relative))
        {
            key.SetValue("", id.ToString("B"));
            key.SetValue("Preserve", 42, RegistryValueKind.DWord);
        }
        string original = @"HKEY_CURRENT_USER\" + relative;
        string disabled = original.Replace("\\ContextMenuHandlers\\", "\\-ContextMenuHandlers\\");
        var item = new ShellTarget(original, id);
        Check(ChangeHistory.TrySetShellVisibility(item, true, false, out bool actual, out string error) && !actual,
            "extension disable moves registration: " + error);
        Check(Registry.GetValue(original, "", null) == null && (int)Registry.GetValue(disabled, "Preserve", null) == 42, "extension move preserves original content");
        Check(ChangeHistory.TryUndoLast(out string undoError) && item.ReadVisibility(), "extension undo restores visibility: " + undoError);
        Check((int)Registry.GetValue(original, "Preserve", null) == 42 && Registry.GetValue(disabled, "", null) == null, "extension undo restores source and removes disabled copy");
    }

    private static void PersistedJournalSurvivesProcessRestart()
    {
        string relative = Fixture + @"\Persisted";
        string path = @"HKEY_CURRENT_USER\" + relative;
        using(var key = Registry.CurrentUser.CreateSubKey(relative))
        {
            key.SetValue("Value", "before");
            key.SetValue("Expandable", @"%TEMP%\literal", RegistryValueKind.ExpandString);
            key.SetValue("Qword", long.MinValue + 42, RegistryValueKind.QWord);
            using(var child = key.CreateSubKey("MixedCase")) child.SetValue("Binary", new byte[] { 0, 127, 255 }, RegistryValueKind.Binary);
        }
        Check(ChangeHistory.TrySetRegistryValue("persisted fixture", path, "Value", "after", RegistryValueKind.String, out string error), "prepare persistent change: " + error);
        using(var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--undo-child") { UseShellExecute = false }))
        {
            if(!process.WaitForExit(20000)) { process.Kill(true); throw new TimeoutException("Persisted journal child exceeded 20 seconds."); }
            Check(process.ExitCode == 0, ChangeHistory.IsElevated
                ? "second elevated process restores persisted trusted journal" : "second standard process restores persisted journal");
        }
        Check((string)Registry.GetValue(path, "Value", null) == "before", "persisted undo restores original value across restart");
        using(var key = RegistryEx.GetRegistryKey(path))
        {
            Check((string)key.GetValue("Expandable", null, RegistryValueOptions.DoNotExpandEnvironmentNames) == @"%TEMP%\literal"
                && (long)key.GetValue("Qword") == long.MinValue + 42, "persisted undo preserves expandable and signed QWord data");
            using(var child = key.OpenSubKey("mixedcase")) Check(((byte[])child.GetValue("Binary")).SequenceEqual(new byte[] { 0, 127, 255 }), "persisted undo preserves case-insensitive child data");
        }
        string concurrentPath = Path + @"\ConcurrentWriter";
        using(var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--journal-writer-child " + concurrentPath) { UseShellExecute = false }))
        {
            if(!child.WaitForExit(20000)) { child.Kill(true); throw new TimeoutException("Journal writer child exceeded 20 seconds."); }
            Check(child.ExitCode == 0, "independent process publishes a journaled fixture");
        }
        string journal = ChangeHistory.StoragePath;
        byte[] bytes = File.ReadAllBytes(journal);
        Check(!ChangeHistory.TrySetRegistryValue("stale parent must refuse", Path + @"\StaleWriter", "Value", "never", RegistryValueKind.String, out _), "stale cached journal writer refuses mutation");
        Check(File.ReadAllBytes(journal).SequenceEqual(bytes) && Registry.GetValue(Path + @"\StaleWriter", "Value", null) == null, "stale writer preserves other process history and registry");
    }

    private static void NoOpVisibilityDoesNotWrite()
    {
        int entries = ChangeHistory.Entries.Count;
        int notifications = 0;
        EventHandler handler = (sender, e) => notifications++;
        ChangeHistory.Changed += handler;
        try
        {
            var item = NewVerb("NoOp");
            Check(ChangeHistory.TrySetShellVisibility(item, true, true, out bool actual, out string error) && actual,
                "same visibility is successful: " + error);
            Check(Registry.GetValue(item.RegPath, "LegacyDisable", null) == null, "same visibility does not add marker values");
            Guid id = Guid.NewGuid();
            string relative = Fixture + @"\shellex\ContextMenuHandlers\NoOp";
            using(var key = Registry.CurrentUser.CreateSubKey(relative)) key.SetValue("", id.ToString("B"));
            var extension = new ShellTarget(@"HKEY_CURRENT_USER\" + relative, id);
            extension.SetVisibility(true, true);
            Check(extension.Resolve() == (extension.RegPath, true), "same extension visibility does not move registration");
            Check(ChangeHistory.Entries.Count == entries && notifications == 0, "no-op toggles do not journal or notify");
            string absent = Path + @"\NeverCreated";
            Check(ChangeHistory.TrySetRegistryValue("absent delete", absent, "Missing", null, RegistryValueKind.String, out _), "deleting absent value succeeds");
            using(var key = RegistryEx.GetRegistryKey(absent)) Check(key == null, "deleting absent value does not create a key");
        }
        finally { ChangeHistory.Changed -= handler; }
    }

    private static void StaleRegistrationsAreNotRecreated()
    {
        var deleted = NewVerb("Deleted");
        Registry.CurrentUser.DeleteSubKeyTree(Fixture + @"\shell\Deleted");
        Check(!ChangeHistory.TrySetShellVisibility(deleted, true, false, out _, out string error) && !string.IsNullOrWhiteSpace(error),
            "deleted shell registration is refused");
        using(var missing = RegistryEx.GetRegistryKey(deleted.RegPath)) Check(missing == null, "failed stale toggle does not recreate key");
        Guid id = Guid.NewGuid();
        string relative = Fixture + @"\shellex\ContextMenuHandlers\Replaced";
        using(var key = Registry.CurrentUser.CreateSubKey(relative)) key.SetValue("", id.ToString("B"));
        var item = new ShellTarget(@"HKEY_CURRENT_USER\" + relative, id);
        Guid replacement = Guid.NewGuid();
        Registry.SetValue(item.RegPath, "", replacement.ToString("B"));
        Check(!ChangeHistory.TrySetShellVisibility(item, true, false, out _, out _), "replacement extension CLSID is refused");
        Check((string)Registry.GetValue(item.RegPath, "", null) == replacement.ToString("B"), "stale extension does not overwrite replacement");
    }

    private static void ExtensionReadsFollowExternalMoves()
    {
        Guid id = Guid.NewGuid();
        string original = Path + @"\shellex\ContextMenuHandlers\ExternalMove";
        string disabled = Path + @"\shellex\-ContextMenuHandlers\ExternalMove";
        using(var key = RegistryEx.GetRegistryKey(original, true, true)) key.SetValue("", id.ToString("B"));
        var item = new ShellTarget(original, id);
        RegistryEx.MoveTo(original, disabled);
        int entries = ChangeHistory.Entries.Count;
        Check(item.Resolve() == (disabled, false) && item.RegPath == original && ChangeHistory.Entries.Count == entries,
            "extension read follows external move without writing or changing the bound identity");
        using(var duplicate = RegistryEx.GetRegistryKey(original, true, true)) duplicate.SetValue("", id.ToString("B"));
        Check(!ChangeHistory.TrySetShellVisibility(item, false, true, out _, out _), "ambiguous enabled and disabled copies are refused");
        Check(Registry.GetValue(original, "", null) != null && Registry.GetValue(disabled, "", null) != null
            && ChangeHistory.Entries.Count == entries, "ambiguous toggle preserves both copies and history");
    }

    private static void EnablingPreservesOtherCommandFlags()
    {
        var item = NewVerb("Flags");
        Registry.SetValue(item.RegPath, "CommandFlags", 0x38, RegistryValueKind.DWord);
        Check(ChangeHistory.TrySetShellVisibility(item, false, true, out bool actual, out string error) && actual,
            "enable hidden CommandFlags verb: " + error);
        Check((int)Registry.GetValue(item.RegPath, "CommandFlags", 0) == 0x30, "enable clears only hidden flag and preserves unrelated bits");
        Check(ChangeHistory.TryUndoLast(out _), "flag change is undoable");
        Check((int)Registry.GetValue(item.RegPath, "CommandFlags", 0) == 0x38, "undo restores exact original flag bits");
    }

    private static void FailedApplyRollsBackCompletedWrites()
    {
        string path = Path + @"\AtomicFailure\NewParent\Target";
        int entries = ChangeHistory.Entries.Count;
        var desired = new RegistryHistoryNode();
        desired.Values.Add(new RegistryHistoryValue { Name = "CompletedFirst", Kind = RegistryValueKind.String, Data = new[] { "temporary" } });
        desired.Values.Add(new RegistryHistoryValue { Name = new string('x', 16384), Kind = RegistryValueKind.String, Data = new[] { "invalid value name" } });
        Check(!ChangeHistory.ExecuteRegistryChange("atomic failure fixture", path,
            new[] { new RegistryHistoryChange { Path = path, Before = null, After = desired } }, out string error), "mid-apply native failure is reported");
        Check(error.Contains(AppString.W("RolledBack")), "failed transaction reports rollback result");
        using(var parent = RegistryEx.GetRegistryKey(Path + @"\AtomicFailure")) Check(parent == null, "failed creation removes completed values and created ancestor keys");
        Check(ChangeHistory.Entries.Count == entries, "failed transaction does not create a history entry");
        string existing = Path + @"\AtomicExisting";
        using(var key = RegistryEx.GetRegistryKey(existing, true, true)) key.SetValue("CompletedFirst", @"%TEMP%\before", RegistryValueKind.ExpandString);
        var original = new RegistryHistoryNode();
        original.Values.Add(new RegistryHistoryValue { Name = "CompletedFirst", Kind = RegistryValueKind.ExpandString, Data = new[] { @"%TEMP%\before" } });
        Check(!ChangeHistory.ExecuteRegistryChange("overwrite failure fixture", existing,
            new[] { new RegistryHistoryChange { Path = existing, Before = original, After = desired } }, out _), "failure after overwriting an existing value is reported");
        using(var key = RegistryEx.GetRegistryKey(existing))
            Check(key.GetValueKind("CompletedFirst") == RegistryValueKind.ExpandString
                && (string)key.GetValue("CompletedFirst", null, RegistryValueOptions.DoNotExpandEnvironmentNames) == @"%TEMP%\before", "rollback restores original value kind and unexpanded data");
    }

    private static void JournalFailureRollsBackChangeAndUndo()
    {
        var item = NewVerb("PersistenceFailure");
        string journal = ChangeHistory.StoragePath;
        int entries = ChangeHistory.Entries.Count;
        byte[] originalJournal = File.ReadAllBytes(journal);
        using(var locked = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(!ChangeHistory.TrySetShellVisibility(item, true, false, out bool actual, out string error)
                && !string.IsNullOrWhiteSpace(error) && actual && item.ReadVisibility(), "journal replace failure restores enabled visibility");
            Check(ChangeHistory.Entries.Count == entries, "failed journal save removes in-memory entry");
        }
        Check(File.ReadAllBytes(journal).SequenceEqual(originalJournal), "failed journal save preserves previous file");
        item.SetVisibility(true, false);
        ChangeHistoryEntry entry = ChangeHistory.Entries.Last();
        using(var locked = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(!ChangeHistory.TryUndoLast(out _) && !entry.IsUndone, "failed undo save keeps entry undoable");
            Check(!item.ReadVisibility(), "failed undo save restores disabled state");
        }
        Check(ChangeHistory.TryUndoLast(out _) && item.ReadVisibility(), "undo succeeds after journal lock is released");
    }

    private static void SnapshotLimitsPreventMutation()
    {
        var item = NewVerb("TooDeep");
        string relative = Fixture + @"\shell\TooDeep";
        for(int depth = 0; depth < 25; depth++)
        {
            relative += @"\Child";
            using(var key = Registry.CurrentUser.CreateSubKey(relative)) { }
        }
        int entries = ChangeHistory.Entries.Count;
        Check(!ChangeHistory.TrySetShellVisibility(item, true, false, out bool actual, out string error)
            && !string.IsNullOrWhiteSpace(error) && actual && item.ReadVisibility(), "snapshot depth limit refuses mutation");
        Check(Registry.GetValue(item.RegPath, "LegacyDisable", null) == null && ChangeHistory.Entries.Count == entries,
            "snapshot refusal leaves registry and history unchanged");
    }

    private static void RegistryCopiesPreserveUnexpandedData()
    {
        string source = Path + @"\CopySource";
        string destination = Path + @"\CopyDestination";
        using(var key = RegistryEx.GetRegistryKey(source, true, true)) key.SetValue("Expandable", @"%TEMP%\literal", RegistryValueKind.ExpandString);
        RegistryEx.CopyTo(source, destination);
        using(var key = RegistryEx.GetRegistryKey(destination))
            Check((string)key.GetValue("Expandable", null, RegistryValueOptions.DoNotExpandEnvironmentNames) == @"%TEMP%\literal", "registry copy preserves unexpanded string bytes");
        bool refused = false;
        try { RegistryEx.CopyTo(source, source + @"\Descendant"); }
        catch(IOException) { refused = true; }
        Check(refused, "registry copy refuses descendant recursion");
        refused = false;
        try { RegistryEx.MoveTo(source, destination); }
        catch(IOException) { refused = true; }
        Check(refused && Registry.GetValue(source, "Expandable", null) != null, "registry move refuses existing destination and preserves source");
        using(var lower = RegistryEx.GetRegistryKey("hkcu\\" + Fixture)) Check(lower != null, "registry aliases ignore case");
    }

    private static void DownloadWritesPreserveExistingFiles()
    {
        string file = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-download.xml");
        File.WriteAllText(file, "<Data><Original /></Data>");
        Check(!UAWebClient.WriteDownloadedText(file, "<html>error response</html>", "Data"), "wrong dictionary root is refused");
        Check(!UAWebClient.WriteDownloadedText(file, "<Data>"), "truncated XML is refused");
        Check(!UAWebClient.WriteDownloadedText(file, "<!DOCTYPE Data [<!ENTITY text 'fixture'>]><Data>&text;</Data>", "Data"),
            "dictionary downloads reject DTDs");
        string ini = System.IO.Path.ChangeExtension(file, ".ini");
        File.WriteAllText(ini, "[Fixture]\r\nValue=original");
        byte[] prior = File.ReadAllBytes(ini);
        Check(!UAWebClient.WriteDownloadedText(ini, "") && !UAWebClient.WriteDownloadedText(ini, "abc\0def")
            && !UAWebClient.WriteDownloadedText(ini, new string('x', UAWebClient.DictionarySizeLimit / 2))
            && File.ReadAllBytes(ini).SequenceEqual(prior), "empty, NUL-containing and oversized INI downloads preserve the previous file");
        File.Delete(ini);
        Check(File.ReadAllText(file).Contains("Original"), "invalid downloads preserve existing dictionary");
        using(var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool refused = false;
            try { UAWebClient.WriteDownloadedText(file, "<Data><Updated /></Data>"); }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) { refused = true; }
            Check(refused, "locked download destination reports replacement failure");
        }
        Check(File.ReadAllText(file).Contains("Original"), "replacement failure preserves original dictionary");
        Check(UAWebClient.WriteDownloadedText(file, "<Data><Updated /></Data>", "Data") && File.ReadAllText(file).Contains("Updated"), "validated dictionary is atomically published");
        Check(UAWebClient.WriteDownloadedText(file, "<Scene><File /></Scene>", "Scene"), "UWP dictionary retains its distinct Scene schema");
        Check(Directory.GetFiles(AppConfig.ConfigDir, "regression-download.xml.*.tmp").Length == 0, "download staging files are cleaned on success and failure");
        File.Delete(file);
    }

    private static void UpdateScheduleHandlesFutureDates()
    {
        DateTime today = new DateTime(2026, 10, 26);
        Check(!Updater.IsUpdateDue(DateTime.MaxValue, 90, today), "future update date does not overflow");
        Check(!Updater.IsUpdateDue(DateTime.MinValue, -1, today), "disabled update schedule never runs");
        Check(Updater.IsUpdateDue(today.AddDays(-7), 7, today) && !Updater.IsUpdateDue(today.AddDays(-6), 7, today), "update schedule respects exact day boundary");
    }

    private static void ConfigSelectionHandlesUnwritableDirectories()
    {
        string portable = System.IO.Path.Combine(AppConfig.ConfigDir, "portable-probe");
        string roaming = System.IO.Path.Combine(AppConfig.ConfigDir, "roaming-probe");
        Directory.CreateDirectory(portable);
        Check(AppConfig.SelectConfigDirectory(portable, roaming) == portable, "writable portable config is retained");
        Check(Directory.GetFileSystemEntries(portable).Length == 0, "config write probe leaves no files");
        using(var current = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            var directory = new DirectoryInfo(portable);
            var original = System.IO.FileSystemAclExtensions.GetAccessControl(directory);
            var restricted = System.IO.FileSystemAclExtensions.GetAccessControl(directory);
            restricted.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(current.User,
                System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny));
            try
            {
                System.IO.FileSystemAclExtensions.SetAccessControl(directory, restricted);
                Check(AppConfig.SelectConfigDirectory(portable, roaming) == roaming, "unwritable portable config falls back to roaming");
            }
            finally { System.IO.FileSystemAclExtensions.SetAccessControl(directory, original); }
        }
        Directory.Delete(portable);
    }

    private static void ManifestParsingIsNamespacedAndReadOnly()
    {
        string manifest = System.IO.Path.Combine(AppConfig.ConfigDir, "regression-manifest.xml");
        Guid id = Guid.NewGuid();
        string xml = "<Package xmlns='http://schemas.microsoft.com/appx/manifest/foundation/windows10' xmlns:d='http://schemas.microsoft.com/appx/manifest/desktop/windows10/4' xmlns:fake='urn:unrelated'>"
            + "<Identity Name='Fixture' Publisher='CN=Fixture'/><Properties><DisplayName>ms-resource:Name</DisplayName></Properties><Applications><Application><Extensions>"
            + "<d:Extension Category='windows.fileExplorerContextMenus'><d:FileExplorerContextMenus><d:ItemType Type='*'><d:Verb Id='Valid' Clsid='" + id.ToString("B") + "'/><d:Verb Id='Invalid' Clsid='invalid'/></d:ItemType></d:FileExplorerContextMenus></d:Extension>"
            + "<fake:Extension Category='windows.fileExplorerContextMenus'><fake:ItemType Type='*'><fake:Verb Id='Ignore' Clsid='" + id.ToString("B") + "'/></fake:ItemType></fake:Extension>"
            + "</Extensions></Application></Applications></Package>";
        File.WriteAllText(manifest, xml);
        var catalog = new ModernExtensionCatalog();
        MethodInfo parser = typeof(ModernExtensionCatalog).GetMethod("ReadManifest", BindingFlags.Instance | BindingFlags.NonPublic);
        parser.Invoke(catalog, new object[] { "Fixture_1.0.0.0_x64__publisher", manifest });
        Check(catalog.Entries.Count == 2 && catalog.Entries.Any(entry => entry.ClassId == id), "manifest parser honors desktop namespaces and preserves declared CLSID");
        Check(catalog.Entries.All(entry => entry.IsPackaged && !entry.CanBlock) && catalog.Coverage.Warnings.Count == 1, "packaged and malformed CLSID entries remain read-only with coverage warning");
        Check(catalog.Entries[0].Package.Contains("ms-resource:Name") && File.ReadAllText(manifest) == xml, "unresolvable resource identifiers stay visible and manifest bytes are unchanged");
        File.WriteAllText(manifest, "<!DOCTYPE Package [<!ENTITY unsafe 'expanded'>]><Package>&unsafe;</Package>");
        bool refused = false;
        try { parser.Invoke(catalog, new object[] { "Fixture", manifest }); }
        catch(TargetInvocationException ex) when(ex.InnerException is XmlException) { refused = true; }
        Check(refused, "manifest parser prohibits DTD expansion");
        File.Delete(manifest);
    }

    private static void InvalidJournalIsPreserved()
    {
        string journal = ChangeHistory.StoragePath;
        byte[] original = File.ReadAllBytes(journal);
        const string invalid = "{\"Version\":1,\"Entries\":[{\"IsUndoable\":true,\"View\":256,\"RegistryChanges\":[null]}]}";
        try
        {
            File.WriteAllText(journal, invalid);
            using(var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--invalid-journal-child") { UseShellExecute = false }))
            {
                if(!child.WaitForExit(20000)) { child.Kill(true); throw new TimeoutException("Invalid journal child exceeded 20 seconds."); }
                Check(child.ExitCode == 0, "invalid persisted journal disables writes and undo");
            }
            Check(File.ReadAllText(journal) == invalid, "invalid journal remains byte-for-byte available for recovery");
        }
        finally { File.WriteAllBytes(journal, original); }
    }

    private static void CreatedAncestorsAreRemovedByUndo()
    {
        string path = Path + @"\CreatedForUndo\Nested\Target";
        Check(ChangeHistory.TrySetRegistryValue("created ancestors", path, null, "fixture", RegistryValueKind.String, out string error), "create nested registry value: " + error);
        Check((string)Registry.GetValue(path, "", null) == "fixture", "null registry value name targets default value");
        Check(ChangeHistory.TryUndoLast(out error), "undo new ancestors: " + error);
        using(var ancestor = RegistryEx.GetRegistryKey(Path + @"\CreatedForUndo")) Check(ancestor == null, "undo removes ancestors created by the transaction");
    }

    private static void DisabledAppearanceStillNormalizesMarkers()
    {
        var item = NewVerb("DisabledAppearance");
        item.SetVisibility(true, false);
        Registry.SetValue(item.RegPath, "ShowAsDisabledIfHidden", "");
        var before = ChangeHistory.CaptureSnapshot(item.RegPath);
        Check(ChangeHistory.TrySetShellVisibility(item, false, false, out bool actual, out string error, normalize: true)
            && !actual && !item.ReadVisibility() && Registry.GetValue(item.RegPath, "LegacyDisable", null) == null
            && Registry.GetValue(item.RegPath, "ProgrammaticAccessOnly", null) == null,
            "disabled appearance removes legacy hiding markers while retaining hidden state: " + error);
        Check(ChangeHistory.TryUndoLast(out _) && ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(item.RegPath)),
            "appearance normalization restores the exact previous markers on undo");
        using(var key = RegistryEx.GetRegistryKey(item.RegPath, true)) key.DeleteValue("ShowAsDisabledIfHidden");
        Check(ChangeHistory.TryUndoLast(out _) && item.ReadVisibility(), "original hide remains reversible after appearance option is restored");
    }

    private static void UnpackagedScannerRequiresRegisteredInprocClass()
    {
        using(var classes = Registry.CurrentUser.CreateSubKey(Fixture + @"\ClassesFixture"))
        {
            Guid registered = Guid.NewGuid(), packaged = Guid.NewGuid(), missing = Guid.NewGuid();
            using(var server = classes.CreateSubKey(@"CLSID\" + registered.ToString("B") + @"\InprocServer32")) server.SetValue("", "fixture-only.dll");
            using(var server = classes.CreateSubKey(@"CLSID\" + packaged.ToString("B") + @"\InprocServer32")) server.SetValue("", "fixture-only.dll");
            using(var index = classes.CreateSubKey(@"PackagedCom\ClassIndex\" + packaged.ToString("B"))) { }
            foreach(var verb in new[] { (Name: "Registered", Id: registered.ToString("B")), (Name: "Packaged", Id: packaged.ToString("B")),
                (Name: "Missing", Id: missing.ToString("B")), (Name: @"Group\shell\NestedMalformed", Id: "invalid") })
                using(var key = classes.CreateSubKey(@"*\shell\" + verb.Name)) key.SetValue("ExplorerCommandHandler", verb.Id);
            byte[] permissions = classes.GetAccessControl().GetSecurityDescriptorBinaryForm();
            var catalog = new ModernExtensionCatalog();
            MethodInfo parser = typeof(ModernExtensionCatalog).GetMethod("ReadShell", BindingFlags.Instance | BindingFlags.NonPublic);
            parser.Invoke(catalog, new object[] { classes, @"*\shell", "*" });
            Check(catalog.Entries.Count == 4 && catalog.Entries.Single(entry => entry.CanBlock).ClassId == registered,
                "unpackaged scanner permits only registered inproc class without packaged class index");
            Check(catalog.Entries.Any(entry => entry.ClassId == Guid.Empty) && catalog.Coverage.Warnings.Count == 1, "nested malformed command remains visible with a warning");
            Check(classes.GetAccessControl().GetSecurityDescriptorBinaryForm().SequenceEqual(permissions), "scanner does not alter registry ownership or permissions");
            using(var blocked = classes.OpenSubKey(ModernExtensionCatalog.BlockedKey)) Check(blocked == null, "scanner does not create blocking values");
        }
    }

    private static void SingleInstanceReservesStartupBeforeWindowCreation()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath, "--instance-owner-child")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using(var owner = Process.Start(start))
        {
            try
            {
                var ready = owner.StandardOutput.ReadLineAsync();
                if(!ready.Wait(20000)) throw new TimeoutException("Instance owner did not acquire its mutex.");
                Check(ready.Result == "READY", "first process reserves instance before creating a window");
                using(var contender = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--instance-contender-child") { UseShellExecute = false }))
                {
                    if(!contender.WaitForExit(20000)) { contender.Kill(true); throw new TimeoutException("Instance contender exceeded 20 seconds."); }
                    Check(contender.ExitCode == 0, "concurrent process recognizes reserved instance without a window");
                }
            }
            finally
            {
                if(!owner.HasExited)
                {
                    owner.StandardInput.WriteLine("exit");
                    if(!owner.WaitForExit(5000)) owner.Kill(true);
                }
            }
        }
    }

    private static void RuleReadsAndExplicitEdits()
    {
        string folder = Directory.CreateTempSubdirectory("Rmemu.Regression.Rules-").FullName;
        string ini = System.IO.Path.Combine(folder, "settings.ini");
        string path = Path + @"\Settings";
        var saved = (AppConfig.WebDetailedEditDic, AppConfig.UserDetailedEditDic);
        try
        {
            AppConfig.WebDetailedEditDic = System.IO.Path.Combine(folder, "details.xml");
            AppConfig.UserDetailedEditDic = System.IO.Path.Combine(folder, "absent.xml");
            File.WriteAllText(AppConfig.WebDetailedEditDic, $"""
                <Data><Group><RegPath>{path}</RegPath>
                  <Item><Text Value="Count"/><IsNumberItem/><Rule ValueName="Count" Min="0" Max="32767" Default="15"/></Item>
                  <Item><Text Value="Label"/><IsStringItem/><Rule ValueName="Text"/></Item>
                </Group><Group><IsIniGroup/><FilePath>{System.Security.SecurityElement.Escape(ini)}</FilePath>
                  <Item><Text Value="INI number"/><IsNumberItem/><Rule Section="Fixture" KeyName="Value" Min="0" Max="32767" Default="15"/></Item>
                  <Item><Text Value="INI text"/><IsStringItem/><Rule Section="Fixture" KeyName="Text"/></Item>
                </Group></Data>
                """);
            using var key = RegistryEx.GetRegistryKey(path, true, true);
            NumericRuleReadsAndEdits(key);
            StringRuleReadsAndEdits(key);
            IniRuleReadsAndWrites(ini);
        }
        finally
        {
            (AppConfig.WebDetailedEditDic, AppConfig.UserDetailedEditDic) = saved;
            Directory.Delete(folder, true);
        }
    }

    private static MenuEntry ReadRule(string title) => RuleCatalog.Load("DetailedEdit", default).Single(row => row.Title == title);

    private static void NumericRuleReadsAndEdits(RegistryKey key)
    {
        int entries = ChangeHistory.Entries.Count;
        foreach(int original in new[] { 40000, -20, 0, 32767 })
        {
            key.SetValue("Count", original, RegistryValueKind.DWord);
            var editor = RuleCatalog.GetEditor(ReadRule("Count"));
            // Preserve out-of-range originals in the preview. Limits apply to explicit replacements.
            Check(editor.Value == original.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && editor.Accepts(editor.Value) == (original is >= 0 and <= 32767)
                && (int)key.GetValue("Count") == original, "numeric preview preserves stored boundary " + original);
        }
        key.DeleteValue("Count");
        Check(RuleCatalog.GetEditor(ReadRule("Count")).Value == "15" && key.GetValue("Count") == null,
            "reading the numeric default does not create a registry value");
        key.SetValue("Count", long.MaxValue, RegistryValueKind.QWord);
        Check(ReadRule("Count") is { Action: null, Payload: null, ReadOnlyReason: not null }
            && key.GetValueKind("Count") == RegistryValueKind.QWord && (long)key.GetValue("Count") == long.MaxValue,
            "a large QWord in a DWORD rule stays read-only without conversion or overflow");
        key.SetValue("Count", "malformed", RegistryValueKind.String);
        Check(ReadRule("Count") is { Action: null, Payload: null, ReadOnlyReason: not null } && (string)key.GetValue("Count") == "malformed",
            "malformed numeric registry data is read-only and preserved");
        Check(ChangeHistory.Entries.Count == entries, "numeric registry browsing does not journal");
        key.SetValue("Count", 40000, RegistryValueKind.DWord);
        var row = ReadRule("Count");
        Check(RuleCatalog.Save(row, "123") && (int)key.GetValue("Count") == 123 && RuleCatalog.GetEditor(ReadRule("Count")).Value == "123",
            "explicit numeric edit persists and reads back");
        Check(ChangeHistory.TryUndoLast(out _) && (int)key.GetValue("Count") == 40000, "numeric edit undo restores original out-of-range value");
        entries = ChangeHistory.Entries.Count;
        using var locked = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool failed = false;
        try { RuleCatalog.Save(row, "124"); }
        catch(IOException ex) { failed = !string.IsNullOrWhiteSpace(ex.Message); }
        Check(failed && (int)key.GetValue("Count") == 40000 && ChangeHistory.Entries.Count == entries,
            "failed numeric edit reports an error and preserves registry data and history");
    }

    private static void StringRuleReadsAndEdits(RegistryKey key)
    {
        key.SetValue("Text", "original");
        int entries = ChangeHistory.Entries.Count;
        var row = ReadRule("Label");
        Check(RuleCatalog.GetEditor(row with { Title = "display only" }).Value == "original" && !RuleCatalog.Save(row, "original")
            && (string)key.GetValue("Text") == "original" && ChangeHistory.Entries.Count == entries,
            "renaming a display label and saving unchanged text leave the registry and history untouched");
        Check(RuleCatalog.Save(row, "explicit") && RuleCatalog.GetEditor(ReadRule("Label")).Value == "explicit"
            && (string)key.GetValue("Text") == "explicit", "explicit string registry edit reads back");
        Check(ChangeHistory.TryUndoLast(out _) && (string)key.GetValue("Text") == "original", "explicit string registry edit is reversible");
    }

    private static void IniRuleReadsAndWrites(string file)
    {
        int entries = ChangeHistory.Entries.Count;
        Check(ReadRule("INI number").ReadOnlyReason != null && !File.Exists(file), "missing INI rule stays read-only without creating a file");
        foreach(string original in new[] { "40000", "-20", "9223372036854775807", "malformed" })
        {
            File.WriteAllText(file, "[Fixture]\r\nValue=" + original + "\r\nText=original\r\n; preserve original formatting\r\n");
            byte[] bytes = File.ReadAllBytes(file);
            var number = ReadRule("INI number");
            var text = ReadRule("INI text");
            Check(number is { Action: null, Payload: null, ReadOnlyReason: not null } && number.Subtitle.Contains(original)
                && text is { Action: null, Payload: null, ReadOnlyReason: not null } && text.Subtitle.Contains("original")
                && File.ReadAllBytes(file).SequenceEqual(bytes), "read-only INI previews preserve original bytes for " + original);
        }
        Check(ChangeHistory.Entries.Count == entries, "INI browsing does not journal");

        // Dictionary INI rows have no reversible edit operation. Exercise explicit local file writes separately.
        var writer = new IniWriter(file);
        writer.SetValue("Fixture", "Value", 123);
        writer.SetValue("Fixture", "Text", "explicit");
        var reader = new IniReader(file);
        Check(reader.GetValue("Fixture", "Value") == "123" && reader.GetValue("Fixture", "Text") == "explicit",
            "explicit numeric and string INI writes persist and read back");
        byte[] previous = File.ReadAllBytes(file);
        using var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool failed = false;
        try { writer.SetValue("Fixture", "Value", 124); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { failed = !string.IsNullOrWhiteSpace(ex.Message); }
        Check(failed && File.ReadAllBytes(file).SequenceEqual(previous), "failed INI write reports an error and preserves the previous file");
    }

    private static void SettingsReadDoesNotPersistConfiguration()
    {
        bool existed = File.Exists(AppConfig.ConfigIni);
        byte[] bytes = existed ? File.ReadAllBytes(AppConfig.ConfigIni) : Array.Empty<byte>();
        AppConfig.ReloadConfig();
        _ = (AppConfig.Language, AppConfig.UpdateFrequency, AppConfig.AutoBackup, AppConfig.ProtectOpenItem,
            AppConfig.EngineUrl, AppConfig.ShowFilePath, AppConfig.ShowAdvancedTools, AppConfig.WinXSortable,
            AppConfig.HideDisabledItems, AppConfig.HideSysStoreItems, AppConfig.TopMost, AppConfig.MainFormSize);
        Check(File.Exists(AppConfig.ConfigIni) == existed && (!existed || File.ReadAllBytes(AppConfig.ConfigIni).SequenceEqual(bytes)),
            "loading settings does not create or rewrite configuration");
    }

    private static void RegistrySecurityIsPreservedByUndoAndMoves()
    {
        const System.Security.AccessControl.AccessControlSections sections = System.Security.AccessControl.AccessControlSections.Owner
            | System.Security.AccessControl.AccessControlSections.Group | System.Security.AccessControl.AccessControlSections.Access;
        var item = NewVerb("Security");
        using(var key = RegistryEx.GetRegistryKey(item.RegPath, RegistryKeyPermissionCheck.ReadWriteSubTree, System.Security.AccessControl.RegistryRights.FullControl))
        {
            var security = key.GetAccessControl(sections);
            security.SetAccessRuleProtection(true, true);
            security.AddAccessRule(new System.Security.AccessControl.RegistryAccessRule(
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null),
                System.Security.AccessControl.RegistryRights.QueryValues, System.Security.AccessControl.AccessControlType.Allow));
            key.SetAccessControl(security);
            string original = key.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections);
            item.SetVisibility(true, false);
            Check(!item.ReadVisibility() && ChangeHistory.TryUndoLast(out _) && item.ReadVisibility(), "protected DACL fixture supports disable and undo");
            Check(key.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == original, "disable and undo preserve owner group protected DACL and extra ACE");
            string destination = Path + @"\MovedSecurity\Verb";
            RegistryEx.MoveTo(item.RegPath, destination);
            using(var moved = RegistryEx.GetRegistryKey(destination))
                Check(moved.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == original, "cross-parent move preserves exact source security descriptor");
            Check(ChangeHistory.TryUndoLast(out _), "security-preserving move is reversible");
            using(var restored = RegistryEx.GetRegistryKey(item.RegPath))
                Check(restored.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == original, "move undo restores exact security descriptor");
        }
        string source = Path + @"\DeniedMoveSource", destinationPath = Path + @"\DeniedMoveDestination";
        using(var created = RegistryEx.GetRegistryKey(source + @"\DeniedChild", true, true)) { }
        using(var key = RegistryEx.GetRegistryKey(source + @"\DeniedChild", RegistryKeyPermissionCheck.ReadWriteSubTree, System.Security.AccessControl.RegistryRights.FullControl))
        using(var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            key.SetValue("Original", "preserved");
            var original = key.GetAccessControl(sections);
            var denied = key.GetAccessControl(sections);
            denied.AddAccessRule(new System.Security.AccessControl.RegistryAccessRule(identity.User,
                System.Security.AccessControl.RegistryRights.Delete, System.Security.AccessControl.AccessControlType.Deny));
            try
            {
                key.SetAccessControl(denied);
                bool refused = false;
                try { RegistryEx.MoveTo(source, destinationPath); }
                catch(IOException) { refused = true; }
                Check(refused && (string)key.GetValue("Original") == "preserved", "move preflight refuses source subtree lacking restoration permissions");
                using(var missing = RegistryEx.GetRegistryKey(destinationPath)) Check(missing == null, "refused protected move does not leave a destination copy");
            }
            finally
            {
                // A freshly read descriptor has no dirty sections. Mark only the original DACL for persistence.
                var restore = new System.Security.AccessControl.RegistrySecurity();
                restore.SetSecurityDescriptorBinaryForm(original.GetSecurityDescriptorBinaryForm(), System.Security.AccessControl.AccessControlSections.Access);
                key.SetAccessControl(restore);
                Check(key.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == original.GetSecurityDescriptorSddlForm(sections),
                    "denied-move fixture restores the original ACL before cleanup");
            }
        }
    }

    private static void TrustedRecoveryStoreRejectsUntrustedMetadata()
        // Descriptor checks run under either privilege; filesystem creation is exercised elevated.
    {
        var trusted = TrustedRecoveryStore.CreateDirectorySecurity();
        TrustedRecoveryStore.ValidateSecurity(trusted, true);
        Check(trusted.AreAccessRulesProtected, "trusted recovery descriptor has protected inheritance");
        var user = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null);
        var writable = TrustedRecoveryStore.CreateDirectorySecurity();
        writable.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(user,
            System.Security.AccessControl.FileSystemRights.Modify, System.Security.AccessControl.AccessControlType.Allow));
        bool rejected = false;
        try { TrustedRecoveryStore.ValidateSecurity(writable, true); }
        catch(IOException) { rejected = true; }
        Check(rejected, "trusted recovery rejects an ordinary-user writable ACL");
        var wrongOwner = TrustedRecoveryStore.CreateDirectorySecurity();
        wrongOwner.SetOwner(user);
        rejected = false;
        try { TrustedRecoveryStore.ValidateSecurity(wrongOwner, true); }
        catch(IOException) { rejected = true; }
        Check(rejected, "trusted recovery rejects an untrusted owner");
        string existing = System.IO.Path.Combine(AppConfig.ConfigDir, "untrusted-recovery-fixture");
        const System.Security.AccessControl.AccessControlSections sections = System.Security.AccessControl.AccessControlSections.Owner
            | System.Security.AccessControl.AccessControlSections.Group | System.Security.AccessControl.AccessControlSections.Access;
        Directory.CreateDirectory(existing);
        var directory = new DirectoryInfo(existing);
        string original = System.IO.FileSystemAclExtensions.GetAccessControl(directory, sections).GetSecurityDescriptorSddlForm(sections);
        rejected = false;
        try { TrustedRecoveryStore.EnsureTrustedDirectory(existing); }
        catch(IOException) { rejected = true; }
        Check(rejected && System.IO.FileSystemAclExtensions.GetAccessControl(directory, sections).GetSecurityDescriptorSddlForm(sections) == original,
            "precreated untrusted recovery directory is refused without changing ownership or ACL");
        Directory.Delete(existing);
        if(ChangeHistory.IsElevated)
        {
            string created = System.IO.Path.Combine(AppConfig.ConfigDir, "trusted-recovery-fixture");
            TrustedRecoveryStore.EnsureTrustedDirectory(created);
            TrustedRecoveryStore.ValidateDirectory(created);
            Check(Directory.Exists(created), "elevated recovery directory is created atomically with trusted security");
            Directory.Delete(created);
        }
    }

    private static void ElevatedRejectedStagingFileIsPreserved()
    {
        if(!ChangeHistory.IsElevated) return;
        string staging = ChangeHistory.StoragePath + ".tmp";
        File.WriteAllText(staging, "preserve rejected staging artifact");
        var file = new FileInfo(staging);
        const System.Security.AccessControl.AccessControlSections sections = System.Security.AccessControl.AccessControlSections.Owner
            | System.Security.AccessControl.AccessControlSections.Group | System.Security.AccessControl.AccessControlSections.Access;
        var original = System.IO.FileSystemAclExtensions.GetAccessControl(file, sections);
        var untrusted = System.IO.FileSystemAclExtensions.GetAccessControl(file, sections);
        untrusted.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
            System.Security.AccessControl.FileSystemRights.Modify, System.Security.AccessControl.AccessControlType.Allow));
        try
        {
            System.IO.FileSystemAclExtensions.SetAccessControl(file, untrusted);
            string descriptor = System.IO.FileSystemAclExtensions.GetAccessControl(file, sections).GetSecurityDescriptorSddlForm(sections);
            var item = NewVerb("RejectedStage");
            Check(!ChangeHistory.TrySetShellVisibility(item, true, false, out bool actual, out string error)
                && !string.IsNullOrWhiteSpace(error) && actual && item.ReadVisibility(), "untrusted elevated staging file refuses save and rolls back registry");
            Check(File.ReadAllText(staging) == "preserve rejected staging artifact"
                && System.IO.FileSystemAclExtensions.GetAccessControl(file, sections).GetSecurityDescriptorSddlForm(sections) == descriptor,
                "rejected staging file retains its original content and security descriptor");
        }
        finally
        {
            System.IO.FileSystemAclExtensions.SetAccessControl(file, original);
            File.Delete(staging);
        }
    }

    private static void ElevatedHistoryIgnoresUserControlledJournal()
    {
        string userJournal = System.IO.Path.Combine(AppConfig.BackupDir, "ChangeHistory.json");
        if(!ChangeHistory.IsElevated)
        {
            Check(ChangeHistory.StoragePath == userJournal, "ordinary history keeps its existing user configuration store");
            return;
        }
        bool existed = File.Exists(userJournal);
        byte[] original = existed ? File.ReadAllBytes(userJournal) : null;
        const string untrusted = "{\"Version\":1,\"Entries\":[{\"Description\":\"untrusted-user-journal-fixture\",\"IsUndoable\":false,\"RegistryChanges\":[]}]}";
        try
        {
            File.WriteAllText(userJournal, untrusted);
            Check(ChangeHistory.StoragePath != userJournal && ChangeHistory.Entries.All(entry => entry.Description != "untrusted-user-journal-fixture")
                && ChangeHistory.LastError == null, "elevated history does not import user-controlled legacy journal");
            TrustedRecoveryStore.ValidateDirectory(System.IO.Path.GetDirectoryName(ChangeHistory.StoragePath));
            Check(File.ReadAllText(userJournal) == untrusted, "elevated history leaves untrusted user journal untouched");
        }
        finally
        {
            if(existed) File.WriteAllBytes(userJournal, original);
            else File.Delete(userJournal);
        }
    }

    private static void Check(bool value, string description)
    {
        if(!value) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }
}
