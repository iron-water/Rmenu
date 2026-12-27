using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace Rmemu.Regression;

internal static class FileVisibilityChecks
{
    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException("File visibility: " + message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("File visibility accepted " + message);
    }

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("Rmemu.FileVisibility.");
        try
        {
            FileVisibility.WithTestRoot(root.FullName, () => RunIsolated(root.FullName));
            CheckJournalIsolation(root.FullName);
        }
        finally { root.Delete(true); }
    }

    private static void CheckJournalIsolation(string root)
    {
        // Even an undone entry stores its path. A later --undo-child has no fixture root and would reject it.
        // Give both the writer and reader a fresh journal cache without resetting the regression host's state.
        string journal = ChangeHistory.StoragePath;
        var prior = ChangeHistory.Entries;
        byte[] saved = File.Exists(journal) ? File.ReadAllBytes(journal) : null;
        RunJournalContext(root, reopen: false);
        if(!ChangeHistory.IsElevated) RunJournalContext(root, reopen: true);
        Check(ChangeHistory.StoragePath == journal && prior.SequenceEqual(ChangeHistory.Entries)
            && (saved == null ? !File.Exists(journal) : saved.SequenceEqual(File.ReadAllBytes(journal))),
            "file fixture escaped into the regression host's history");
    }

    private static void RunJournalContext(string root, bool reopen)
    {
        var context = new AssemblyLoadContext("File visibility journal", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(typeof(ChangeHistory).Assembly.Location);
            var tests = context.LoadFromAssemblyPath(typeof(FileVisibilityChecks).Assembly.Location);
            var type = tests.GetType(typeof(FileVisibilityChecks).FullName, throwOnError: true);
            var run = type.GetMethod(nameof(JournalPhase), BindingFlags.Static | BindingFlags.NonPublic)
                .CreateDelegate<Action<string, bool>>();
            run(root, reopen);
        }
        finally { context.Unload(); }
    }

    private static void JournalPhase(string root, bool reopen)
    {
        FileVisibility.WithTestRoot(root, () =>
        {
            string path = Path.Combine(root, "SendTo", "Test.SendToTarget");
            if(ChangeHistory.IsElevated)
            {
                var snapshot = FileVisibility.Capture(path);
                Check(!ChangeHistory.TryToggleFile(snapshot, "reject elevated", out string error)
                    && !string.IsNullOrEmpty(error) && snapshot.Matches(true), "elevated journal accepted a profile change");
                return;
            }
            AppConfig.BackupDir = root;
            string journal = Path.Combine(root, "ChangeHistory.json");
            Check(ChangeHistory.StoragePath == journal, "journal must be inside the temporary fixture");
            if(reopen) CheckPersistedUndo(journal, path);
            else CheckJournalWrite(journal, path);
        });
    }

    private const string ToggleDescription = "SendTo visibility fixture";

    private static void CheckJournalWrite(string journal, string path)
    {
        // At 400 entries the next append stages a trim. Its failed save must retain the oldest record too.
        var seed = Enumerable.Range(1, 399).Select(i => new ChangeHistoryEntry { Description = "previous " + i });
        File.WriteAllBytes(journal, JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Entries = seed }));
        var history = ChangeHistory.Entries;
        Check(history.Count == 399 && !ChangeHistory.CanUndo, "failed to load previous v1 history");
        var snapshot = FileVisibility.Capture(path);
        int notifications = 0;
        ChangeHistory.Changed += (_, _) => notifications++;
        Check(ChangeHistory.TryToggleFile(snapshot, ToggleDescription, out string error), "journal toggle failed " + error);
        var committed = ChangeHistory.Entries;
        var last = committed[^1];
        snapshot.Path = string.Empty;
        Check(committed.Count == 400 && committed.Take(399).SequenceEqual(history) && last.Target == path
            && last.Description == ToggleDescription && last.CanUndo && last.RegistryChanges.Count == 0
            && last.FileChange?.Path == path && last.FileChange.Visible && last.FileChange.Matches(false)
            && File.GetAttributes(path).HasFlag(FileAttributes.Hidden) && notifications == 1, "unexpected committed file entry");

        byte[] saved = File.ReadAllBytes(journal);
        var next = FileVisibility.Capture(path);
        using(var locked = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(!ChangeHistory.TryToggleFile(next, "locked save", out error) && !string.IsNullOrEmpty(error)
                && next.Matches(true), "failed save did not roll back the second toggle");
            Check(!ChangeHistory.TryUndoLast(out error) && !string.IsNullOrEmpty(error)
                && next.Matches(true) && last.CanUndo, "failed undo save did not restore the toggled state");
        }
        Check(notifications == 1 && committed.SequenceEqual(ChangeHistory.Entries) && saved.SequenceEqual(File.ReadAllBytes(journal))
            && !File.Exists(journal + ".tmp"), "failed journal replacement lost history, notified, or left a staging file");
    }

    private static void CheckPersistedUndo(string journal, string path)
    {
        byte[] saved = File.ReadAllBytes(journal);
        var history = ChangeHistory.Entries;
        Check(history.Count == 400 && history[0].Description == "previous 1" && history[^1].Description == ToggleDescription
            && history[^1].CanUndo && history[^1].FileChange?.Matches(false) == true, "fresh reader lost the v2 file entry");
        var after = FileVisibility.Capture(path);
        var external = after.Attributes | FileAttributes.NotContentIndexed;
        File.SetAttributes(path, external);
        Check(!ChangeHistory.TryToggleFile(after, "stale toggle", out string error) && !string.IsNullOrEmpty(error)
            && !ChangeHistory.TryUndoLast(out error) && !string.IsNullOrEmpty(error) && history[^1].CanUndo
            && File.GetAttributes(path) == external && history.SequenceEqual(ChangeHistory.Entries)
            && saved.SequenceEqual(File.ReadAllBytes(journal)), "external edit was overwritten or lost the undo record");
        File.SetAttributes(path, after.Attributes);
        Check(ChangeHistory.TryUndoLast(out error), "undo after release failed " + error);
        Check(history[^1].IsUndone && !ChangeHistory.CanUndo && history[^1].FileChange.Matches(true)
            && history.SequenceEqual(ChangeHistory.Entries), "undo failed to restore file and history");
        using var persisted = JsonDocument.Parse(File.ReadAllBytes(journal));
        var entries = persisted.RootElement.GetProperty("Entries");
        Check(persisted.RootElement.GetProperty("Version").GetInt32() == 2 && entries.GetArrayLength() == 400
            && entries[399].GetProperty("IsUndone").GetBoolean(), "undo status did not persist");
    }

    private static void RunIsolated(string root)
    {
        string winX = Directory.CreateDirectory(Path.Combine(root, "WinX")).FullName;
        string sendTo = Directory.CreateDirectory(Path.Combine(root, "SendTo")).FullName;
        string group = Directory.CreateDirectory(Path.Combine(winX, "Group3")).FullName;
        string link = CreateFile(group, "01 - 示例.LNK");
        string recipient = CreateFile(sendTo, "Test.SendToTarget");
        string folder = Directory.CreateDirectory(Path.Combine(sendTo, "Test Folder")).FullName;
        RoundTrip(group);
        RoundTrip(link);
        RoundTrip(folder);
        File.SetAttributes(recipient, FileAttributes.Normal);
        RoundTrip(recipient);
        File.SetAttributes(recipient, FileAttributes.Hidden | FileAttributes.Archive | FileAttributes.NotContentIndexed);
        RoundTrip(recipient);
        try
        {
            File.SetAttributes(recipient, FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Archive);
            RoundTrip(recipient);
        }
        finally { File.SetAttributes(recipient, FileAttributes.Archive); }
        Check(File.ReadAllText(recipient) == "fixture" && File.ReadAllText(link) == "fixture", "file contents changed");

        foreach(string invalid in new[]
        {
            sendTo, winX, CreateFile(root, "outside.lnk"), CreateFile(winX, "loose.lnk"), CreateFile(group, "note.txt"),
            CreateFile(sendTo, "Desktop.INI"), CreateFile(folder, "nested.lnk"), Directory.CreateDirectory(Path.Combine(group, "child.lnk")).FullName,
            CreateFile(Directory.CreateDirectory(Path.Combine(group, "child")).FullName, "nested.lnk"),
            recipient + ":stream", recipient + ".", recipient + " ", Path.Combine(sendTo, "NUL.txt"),
            Path.Combine(sendTo, "..", "SendTo", Path.GetFileName(recipient)), @"\\?\" + recipient, @"\\server\share\item.lnk", "relative.lnk"
        }) Reject(() => FileVisibility.Capture(invalid), invalid);

        var original = FileVisibility.Capture(recipient);
        var corrupt = Clone(original);
        corrupt.Path = Path.Combine(root, "outside.lnk");
        Reject(corrupt.Validate, "journal path outside menu roots");
        corrupt = Clone(original);
        corrupt.FileId = Guid.Empty;
        Reject(corrupt.Validate, "missing identity");
        foreach(var extra in new[] { FileAttributes.Offline, FileAttributes.ReparsePoint, FileAttributes.Normal, (FileAttributes)0x400000 })
        {
            corrupt = Clone(original);
            corrupt.Attributes |= extra;
            Reject(corrupt.Validate, "invalid journal attributes " + extra);
        }

        var rollback = new Stack<Action>();
        using(var writer = File.Open(recipient, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            Reject(() => FileVisibility.Capture(recipient), "concurrent writer");
            Reject(() => original.Apply(false, rollback), "apply while another handle is writing");
        }
        try
        {
            File.SetAttributes(recipient, FileAttributes.Archive | FileAttributes.Offline);
            Check(File.GetAttributes(recipient).HasFlag(FileAttributes.Offline), "offline test fixture");
            Reject(() => FileVisibility.Capture(recipient), "offline file");
            Reject(() => original.Apply(false, rollback), "offline file after capture");
        }
        finally { File.SetAttributes(recipient, FileAttributes.Archive); }
        File.SetAttributes(recipient, FileAttributes.Archive | FileAttributes.NotContentIndexed);
        Check(!original.Matches(true) && !original.Matches(false), "unrelated attribute drift");
        Reject(() => original.Apply(false, rollback), "overwritten attributes");
        Check(rollback.Count == 0 && File.GetAttributes(recipient).HasFlag(FileAttributes.NotContentIndexed), "attribute preflight mutated target");
        File.SetAttributes(recipient, FileAttributes.Archive);
        string hardLink = Path.Combine(root, "other-name");
        File.CreateHardLink(hardLink, recipient);
        Reject(() => FileVisibility.Capture(recipient), "hard link at capture");
        Reject(() => original.Apply(false, rollback), "hard link after capture");
        Check(!original.Matches(true) && File.GetAttributes(hardLink) == FileAttributes.Archive, "hard link changed");
        File.Delete(hardLink);
        CheckLinks(root, winX, sendTo);
        CheckReplacement(group);
    }

    private static void RoundTrip(string path)
    {
        var saved = File.GetAttributes(path);
        var state = Clone(FileVisibility.Capture(path));
        state.Validate();
        bool visible = !saved.HasFlag(FileAttributes.Hidden);
        Check(state.Visible == visible && state.Matches(true) && !state.Matches(false) && File.GetAttributes(path) == saved,
            "capture or serialization changed state " + path);
        var undo = new Stack<Action>();
        state.Apply(false, undo);
        var changed = File.GetAttributes(path);
        Check(state.Matches(false) && !state.Matches(true) && undo.Count == 1 && changed.HasFlag(FileAttributes.Hidden) == visible
            && ((saved ^ changed) & ~(FileAttributes.Hidden | FileAttributes.Normal)) == 0, "toggle changed unrelated attributes");
        Reject(() => state.Apply(false, undo), "second apply using stale state");
        Check(undo.Count == 1, "stale apply queued an inverse");
        var after = Clone(state);
        var redo = new Stack<Action>();
        after.Apply(true, redo);
        Check(redo.Count == 1 && state.Matches(true) && File.GetAttributes(path) == saved, "undo failed");
        redo.Pop()();
        Check(state.Matches(false) && File.GetAttributes(path) == changed, "failed undo did not roll back");
        state.Path = string.Empty; // Mutating the serialized payload must never redirect a queued inverse.
        undo.Pop()();
        Check(after.Matches(true) && File.GetAttributes(path) == saved, "failed commit did not roll back");
    }

    private static void CheckReplacement(string group)
    {
        string path = CreateFile(group, "replace.lnk");
        var state = FileVisibility.Capture(path);
        var undo = new Stack<Action>();
        state.Apply(false, undo);
        File.Move(path, path + ".old");
        var copy = Clone(state);
        copy.Validate(); // History loading is independent of target existence.
        Check(!copy.Matches(false), "missing target");
        File.WriteAllText(path, "fixture");
        File.SetCreationTimeUtc(path, File.GetCreationTimeUtc(path + ".old"));
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path + ".old"));
        File.SetAttributes(path, File.GetAttributes(path + ".old"));
        Check(!copy.Matches(false), "same-name replacement with identical metadata");
        Reject(() => copy.Apply(true, new Stack<Action>()), "undo on replacement");
        Reject(undo.Pop(), "rollback on replacement");
        Check(File.GetAttributes(path).HasFlag(FileAttributes.Hidden), "replacement changed");
    }

    private static void CheckLinks(string root, string winX, string sendTo)
    {
        string target = Directory.CreateDirectory(Path.Combine(root, "outside-group")).FullName;
        string outside = CreateFile(target, "outside.lnk");
        string parent = Path.Combine(winX, "linked-group");
        string leaf = Path.Combine(sendTo, "linked-item");
        try
        {
            try
            {
                Directory.CreateSymbolicLink(parent, target);
                File.CreateSymbolicLink(leaf, outside);
            }
            catch(Exception ex) when(ex is UnauthorizedAccessException || ex is IOException io && (io.HResult & 0xffff) == 1314)
            {
                Console.WriteLine("File visibility: symbolic link fixture unavailable without symlink privilege.");
                return;
            }
            Reject(() => FileVisibility.Capture(parent), "linked group");
            Reject(() => FileVisibility.Capture(Path.Combine(parent, "outside.lnk")), "linked ancestor");
            Reject(() => FileVisibility.Capture(leaf), "linked item");
            Check(!File.GetAttributes(outside).HasFlag(FileAttributes.Hidden), "link destination changed");
        }
        finally
        {
            if(File.Exists(leaf)) File.Delete(leaf);
            if(Directory.Exists(parent)) Directory.Delete(parent);
        }
    }

    private static string CreateFile(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "fixture");
        return path;
    }

    private static FileVisibility Clone(FileVisibility value)
        => JsonSerializer.Deserialize<FileVisibility>(JsonSerializer.Serialize(value));
}
