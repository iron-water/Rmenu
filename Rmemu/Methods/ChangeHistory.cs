using Rmemu.Ui;
using Rmemu.Workspace;
using Rmemu.Platform;
using Microsoft.Win32;
using Rmemu.Controls;
using Rmemu.Controls.Interfaces;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Security.AccessControl;

namespace Rmemu.Methods
{
    internal sealed class ChangeHistoryEntry
    {
        public ChangeHistoryEntry() { }
        public string Description { get; set; }
        public DateTimeOffset Timestamp { get; set; }
        public string Target { get; set; }
        public bool IsUndoable { get; set; }
        public bool IsUndone { get; set; }
        public string NonUndoableReason { get; set; }
        public RegistryView View { get; set; }
        public List<RegistryHistoryChange> RegistryChanges { get; set; } = new List<RegistryHistoryChange>();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FileVisibility FileChange { get; set; }
        [JsonIgnore] public bool HasSecuritySnapshots => RegistryChanges.All(change => Complete(change.Before) && Complete(change.After));
        private static bool Complete(RegistryHistoryNode node) => node == null || node.SecurityDescriptor != null && node.Children.Values.All(Complete);
        [JsonIgnore] public bool CanUndo => IsUndoable && !IsUndone && HasSecuritySnapshots;
        [JsonIgnore] public string Status => IsUndone ? AppString.W("StatusUndone")
            : IsUndoable && !HasSecuritySnapshots ? AppString.W("StatusNoSecurity")
            : IsUndoable ? AppString.W("StatusUndoable") : AppString.W("StatusNotUndoable", NonUndoableReason);
        public override string ToString() => $"{Timestamp:yyyy-MM-dd HH:mm:ss}  {Description}  ·  {Status}";
    }

    internal sealed class RegistryHistoryChange
    {
        public RegistryHistoryChange() { }
        public string Path { get; set; }
        public RegistryHistoryNode Before { get; set; }
        public RegistryHistoryNode After { get; set; }
    }

    internal sealed class RegistryHistoryNode
    {
        public RegistryHistoryNode() { }
        public string SecurityDescriptor { get; set; }
        public List<RegistryHistoryValue> Values { get; set; } = new List<RegistryHistoryValue>();
        public SortedDictionary<string, RegistryHistoryNode> Children { get; set; }
            = new SortedDictionary<string, RegistryHistoryNode>(StringComparer.OrdinalIgnoreCase);
        //单值编辑只关心目标键自身的值与权限；子树交给写入校验，避免把整棵 HKCU 子树拉进快照。
        public bool Shallow { get; set; }
    }

    internal sealed class RegistryHistoryValue
    {
        public RegistryHistoryValue() { }
        public string Name { get; set; }
        public RegistryValueKind Kind { get; set; }
        public string[] Data { get; set; }

        public object GetData()
        {
            switch(Kind)
            {
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString: return Data[0];
                case RegistryValueKind.MultiString: return Data;
                case RegistryValueKind.DWord: return int.Parse(Data[0], CultureInfo.InvariantCulture);
                case RegistryValueKind.QWord: return long.Parse(Data[0], CultureInfo.InvariantCulture);
                case RegistryValueKind.Binary:
                case RegistryValueKind.None: return Convert.FromBase64String(Data[0]);
                default: throw new InvalidDataException(AppString.W("UnsupportedValueKind", Kind));
            }
        }
    }

    // The journal contains data only. It never retains list items, forms, or undo delegates.
    internal static partial class ChangeHistory
    {
        private sealed class Journal
        {
            public Journal() { }
            public int Version { get; set; } = 1;
            public List<ChangeHistoryEntry> Entries { get; set; } = new List<ChangeHistoryEntry>();
        }

        private sealed class SnapshotBudget
        {
            private int keys;
            private int values;
            private long bytes;
            public void AddKey(int depth)
            {
                if(++keys > 512 || depth > 24) throw new IOException(AppString.W("SnapshotTooDeep"));
            }
            public void AddValue(string name, string[] data)
            {
                bytes += name.Length * 2L + data.Sum(text => text.Length * 2L);
                if(++values > 4096 || bytes > 4 * 1024 * 1024)
                    throw new IOException(AppString.W("SnapshotTooLarge"));
            }
            public void AddSecurity(string descriptor)
            {
                bytes += descriptor.Length * 2L;
                if(bytes > 4 * 1024 * 1024) throw new IOException(AppString.W("SecuritySnapshotTooLarge"));
            }
        }

        private static readonly object Gate = new object();
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions();
        private const int MaxEntries = 400;
        private static string storagePath;
        internal static string StoragePath => storagePath ??= IsElevated ? TrustedRecoveryStore.GetJournalPath(AppConfig.ConfigDir)
            : System.IO.Path.Combine(AppConfig.BackupDir, "ChangeHistory.json");
        private static string JournalPath => StoragePath;
        private static readonly List<ChangeHistoryEntry> History = new List<ChangeHistoryEntry>();
        private static bool loaded;
        private static string loadError;
        private static byte[] journalFingerprint;
        internal static bool IsElevated
        {
            get
            {
                using(WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        private sealed class JournalLease : IDisposable
        {
            private readonly Mutex mutex;
            public JournalLease()
            {
                string identity = System.IO.Path.GetFullPath(JournalPath).ToUpperInvariant();
                //Global\ 命名对象需要 SeCreateGlobalPrivilege；标准用户下只能用会话内的 Local\。
                string scope = IsElevated ? @"Global\" : @"Local\";
                mutex = new Mutex(false, scope + "Rmemu-Journal-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity))));
                try
                {
                    try { if(!mutex.WaitOne(10000)) throw new IOException(AppString.W("JournalBusy")); }
                    catch(AbandonedMutexException) { }
                }
                catch { mutex.Dispose(); throw; }
            }
            public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
        }

        private static void EnsureStorage()
        {
            if(IsElevated) TrustedRecoveryStore.Ensure(AppConfig.ConfigDir);
        }

        private static void EnsureJournalUnchanged()
        {
            EnsureStorage();
            byte[] current = File.Exists(JournalPath) ? SHA256.HashData(File.ReadAllBytes(JournalPath)) : null;
            if(!(current == null && journalFingerprint == null) &&
                (current == null || journalFingerprint == null || !current.SequenceEqual(journalFingerprint)))
                throw new IOException(AppString.W("JournalChanged"));
        }
        private static RegistryView CurrentView => Environment.Is64BitProcess ? RegistryView.Registry64 : RegistryView.Registry32;

        public static event EventHandler Changed;
        public static string LastError { get; private set; }
        public static IReadOnlyList<ChangeHistoryEntry> Entries
        {
            //锁内返回快照：调用方遍历时不会与另一线程的追加/裁剪相接。
            get { lock(Gate) { Load(); return History.ToArray(); } }
        }
        public static bool CanUndo
        {
            get { lock(Gate) { Load(); return loadError == null && History.Any(entry => entry.CanUndo); } }
        }

        private static void Load()
        {
            if(loaded) return;
            loaded = true;
            try
            {
                EnsureStorage();
                if(!File.Exists(JournalPath)) return;
                if(new FileInfo(JournalPath).Length > 64L * 1024 * 1024)
                    throw new InvalidDataException(AppString.W("JournalTooLarge"));
                byte[] bytes = File.ReadAllBytes(JournalPath);
                Journal journal = JsonSerializer.Deserialize<Journal>(bytes, JsonOptions);
                journalFingerprint = SHA256.HashData(bytes);
                if(journal == null || journal.Version is not (1 or 2) || journal.Entries == null)
                    throw new InvalidDataException(AppString.W("JournalUnsupported"));
                foreach(ChangeHistoryEntry entry in journal.Entries)
                {
                    if(entry == null || entry.RegistryChanges == null) throw new InvalidDataException(AppString.W("JournalIncomplete"));
                    if(entry.FileChange != null)
                    {
                        if(journal.Version != 2) throw new InvalidDataException(AppString.W("JournalIncomplete"));
                        ValidateFileChange(entry);
                        continue;
                    }
                    if(entry.IsUndoable && (entry.RegistryChanges.Count == 0 ||
                        entry.View != RegistryView.Registry32 && entry.View != RegistryView.Registry64))
                        throw new InvalidDataException(AppString.W("JournalIncomplete"));
                    ValidateChanges(entry.RegistryChanges);
                }
                History.AddRange(journal.Entries);
            }
            catch(Exception ex)
            {
                loadError = AppString.W("JournalUnreadable", JournalPath) + "\r\n" + ex.Message;
                LastError = loadError;
            }
        }

        private static void ValidateNode(RegistryHistoryNode node) => ValidateNode(node, new SnapshotBudget(), 0);

        private static void ValidateNode(RegistryHistoryNode node, SnapshotBudget budget, int depth)
        {
            if(node == null) return;
            budget.AddKey(depth);
            if(node.Values == null || node.Children == null) throw new InvalidDataException(AppString.W("SnapshotIncomplete"));
            if(node.SecurityDescriptor != null)
            {
                var security = new RegistrySecurity();
                security.SetSecurityDescriptorSddlForm(node.SecurityDescriptor, SecuritySections);
                budget.AddSecurity(node.SecurityDescriptor);
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(RegistryHistoryValue value in node.Values)
            {
                if(value == null || value.Name == null || !names.Add(value.Name) || value.Data == null ||
                    value.Data.Any(text => text == null) || value.Kind != RegistryValueKind.MultiString && value.Data.Length != 1)
                    throw new InvalidDataException(AppString.W("SnapshotValuesBad"));
                value.GetData();
                budget.AddValue(value.Name, value.Data);
            }
            node.Values.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            var children = new SortedDictionary<string, RegistryHistoryNode>(StringComparer.OrdinalIgnoreCase);
            foreach(var child in node.Children)
            {
                if(string.IsNullOrEmpty(child.Key) || child.Key.Contains('\\') || child.Value == null || !children.TryAdd(child.Key, child.Value))
                    throw new InvalidDataException(AppString.W("SnapshotKeysBad"));
                ValidateNode(child.Value, budget, depth + 1);
            }
            node.Children = children;
        }

        private static void Save()
        {
            EnsureJournalUnchanged();
            // Trim only the staged copy. A failed save must not evict the entry being undone.
            var saved = History.ToList();
            TrimHistory(saved);
            if(!IsElevated) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(JournalPath));
            string temporaryPath = JournalPath + ".tmp";
            if(IsElevated) TrustedRecoveryStore.ValidateFileIfPresent(temporaryPath);
            try
            {
                using(FileStream stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write,
                    FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    int version = saved.Any(entry => entry.FileChange != null) ? 2 : 1;
                    JsonSerializer.Serialize(stream, new Journal { Version = version, Entries = saved }, JsonOptions);
                    if(stream.Length > 64L * 1024 * 1024) throw new IOException(AppString.W("JournalFull"));
                    stream.Flush(true);
                }
                byte[] writtenFingerprint = SHA256.HashData(File.ReadAllBytes(temporaryPath));
                EnsureJournalUnchanged();
                File.Move(temporaryPath, JournalPath, true);
                journalFingerprint = writtenFingerprint;
                if(saved.Count != History.Count)
                {
                    History.Clear();
                    History.AddRange(saved);
                }
            }
            finally
            {
                if(File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }

        private static void EnsureAvailable()
        {
            Load();
            if(loadError != null) throw new InvalidOperationException(loadError);
            EnsureJournalUnchanged();
        }

        /// <summary>
        /// 日志只保留最近的使用记录：优先剔除已结束（不可撤销或已撤销）的最旧条目，
        /// 可撤销条目一律保留，否则用户会失去本可恢复的历史。
        /// </summary>
        private static void TrimHistory(List<ChangeHistoryEntry> entries)
        {
            int excess = entries.Count - MaxEntries;
            if(excess <= 0) return;
            entries.RemoveAll(entry =>
            {
                if(excess == 0 || entry.CanUndo) return false;
                excess--;
                return true;
            });
        }

        public static bool ReadVisibility(IChkVisibleItem item) => item.ItemVisible;

        internal static void SetShellVisibility(ShellTarget target, bool expected, bool desired)
        {
            if(!TrySetShellVisibility(target, expected, desired, out _, out string error))
                throw new IOException(error);
        }

        private static bool TrySetShellVisibility(ShellTarget target, bool? expected, bool desired,
            out bool actual, out string error, string text = null, bool normalize = false, (ShellTarget Target, bool Confirmed) click = default)
        {
            actual = false;
            error = null;
            bool changed = false;
            lock(Gate)
            {
                LastFailureNeedsAdmin = false;
                try
                {
                    using var lease = new JournalLease();
                    var state = target.Resolve();
                    actual = state.Visible;
                    if(click.Target != null && click.Target != target || expected.HasValue && expected.Value != actual)
                        throw new IOException(AppString.W("KeyChangedElsewhere"));
                    if(actual == desired && !normalize) { LastError = null; return true; }
                    EnsureAvailable();
                    string source = state.Path;
                    RegistryHistoryNode original = Capture(source, CurrentView);
                    if(original == null) throw new IOException(AppString.W("MenuKeyDeleted"));
                    // 验证将交给 Apply 的同一份快照。捕获期间发生的状态或 CLSID 替换也必须拒绝。
                    if(target.ReadVisibility(source, original) != actual) throw new IOException(AppString.W("KeyChangedElsewhere"));
                    target.EnsureCanToggle(source, actual, click.Confirmed, original);
                    string destination = target.HandlerId.HasValue ? ShellTarget.AlternatePath(source) : source;
                    var changes = new List<RegistryHistoryChange>();
                    if(target.HandlerId.HasValue)
                    {
                        changes.Add(new RegistryHistoryChange { Path = source, Before = original, After = null });
                        changes.Add(PlanChange(destination, null, CloneNode(original)));
                    }
                    else changes.Add(new RegistryHistoryChange
                    {
                        Path = source, Before = original, After = target.CreateVisibilitySnapshot(original, desired)
                    });
                    // 另一存储层必须保持为空，写入和撤销均由 Matches 验证，不能覆盖后来出现的同名项。
                    if(ShellTarget.OtherStorage(source) is string other)
                    {
                        changes.Add(new RegistryHistoryChange { Path = other });
                        if(target.HandlerId.HasValue) changes.Add(new RegistryHistoryChange { Path = ShellTarget.AlternatePath(other) });
                    }
                    string description = AppString.W(desired ? "HistoryEnable" : "HistoryDisable", text ?? RegistryEx.GetKeyName(source));
                    changed = ExecuteRegistryChange(description, source, changes.ToArray(), out error, () =>
                    {
                        // 在持有回滚栈、日志尚未落盘时校验菜单语义和存储层，含另一位置并发出现的副本。
                        var result = target.Resolve();
                        if(result.Visible != desired || !result.Path.Equals(destination, StringComparison.OrdinalIgnoreCase))
                            throw new IOException(AppString.W("VisibilityRejected"));
                    });
                    if(changed) actual = desired;
                }
                catch(Exception ex) { error = AppString.W("VisibilityIncomplete") + DescribeFailure(ex); }
                if(!changed)
                {
                    try { actual = target.ReadVisibility(); }
                    catch(Exception readError) { error += "\r\n" + AppString.W("RereadFailed", readError.Message); }
                }
                LastError = error;
            }
            if(changed) Changed?.Invoke(null, EventArgs.Empty);
            return changed;
        }

        public static bool TryChangeVisibility(IChkVisibleItem item, bool requested, out bool actual, out string error)
            => TryChangeVisibility(item, requested, out actual, out error, false);

        internal static bool TryChangeVisibility(IChkVisibleItem item, bool requested, out bool actual, out string error, bool normalize)
        {
            // 旧控件的确认只对这次点击有效。数据入口不接受绕过保护的参数。
            if(item is ShellItem shell)
            {
                var click = shell.PendingToggle;
                shell.PendingToggle = default;
                bool? expected = click.Target != null ? !requested : normalize ? requested : null;
                return TrySetShellVisibility(shell.CreateVisibilityTarget(), expected, requested, out actual, out error, shell.Text, normalize, click);
            }
            if(item is ShellExItem extension)
            {
                var click = extension.PendingToggle;
                extension.PendingToggle = default;
                bool success = TrySetShellVisibility(extension.CreateVisibilityTarget(), click.Target != null ? !requested : null,
                    requested, out actual, out error, extension.Text, click: click);
                if(success) extension.FollowVisibility(actual);
                return success;
            }
            actual = false;
            error = null;
            bool changed = false;
            LastFailureNeedsAdmin = false;
            lock(Gate)
            {
                try
                {
                    using var lease = new JournalLease();
                    actual = ReadVisibility(item);
                    if(actual == requested) { LastError = null; return true; }
                    EnsureAvailable();
                    string text = ((MyListItem)item).Text;
                    string description = AppString.W(requested ? "HistoryEnable" : "HistoryDisable", text);
                    int previousCount = History.Count;
                    item.ItemVisible = requested;
                    actual = ReadVisibility(item);
                    if(actual != requested) throw new InvalidOperationException(AppString.W("VisibilityRejected"));
                    if(History.Count == previousCount)
                    {
                        var entry = new ChangeHistoryEntry
                        {
                            Description = description, Timestamp = DateTimeOffset.Now, Target = text,
                            IsUndoable = false, NonUndoableReason = AppString.W("NoSafeRestore")
                        };
                        History.Add(entry);
                        try { Save(); }
                        catch(Exception saveError)
                        {
                            History.Remove(entry);
                            throw new IOException(AppString.W("JournalSaveFailed"), saveError);
                        }
                    }
                    changed = true;
                    try { actual = ReadVisibility(item); }
                    catch(Exception readError)
                    {
                        error = (error == null ? "" : error + "\r\n") + AppString.W("RereadFailed", readError.Message);
                        changed = false;
                    }
                }
                catch(Exception ex)
                {
                    error = AppString.W("VisibilityIncomplete") + DescribeFailure(ex);
                    try { actual = ReadVisibility(item); }
                    catch(Exception readError) { error += "\r\n" + AppString.W("RereadFailed", readError.Message); }
                }
                LastError = error;
            }
            if(changed) Changed?.Invoke(null, EventArgs.Empty);
            return changed;
        }

        public static bool TrySetRegistryValue(string description, string path, string valueName,
            object value, RegistryValueKind kind, out string error)
        {
            bool success;
            LastFailureNeedsAdmin = false;
            lock(Gate)
            {
                try
                {
                    using var lease = new JournalLease();
                    EnsureAvailable();
                    ValidatePath(path);
                    valueName ??= "";
                    RegistryHistoryNode original = Capture(path, CurrentView, true);
                    RegistryHistoryNode desired = CloneNode(original) ?? new RegistryHistoryNode { Shallow = true };
                    desired.Values.RemoveAll(candidate => candidate.Name.Equals(valueName, StringComparison.OrdinalIgnoreCase));
                    if(value != null) desired.Values.Add(EncodeValue(valueName, kind, value));
                    desired.Values.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
                    success = ExecuteRegistryChange(description, path, new[]
                    {
                        PlanChange(path, original, original == null && value == null ? null : desired)
                    }, out error);
                }
                catch(Exception ex) { success = false; error = AppString.W("ValueChangeFailed") + DescribeFailure(ex); }
                LastError = error;
            }
            if(success) Changed?.Invoke(null, EventArgs.Empty);
            return success;
        }

        internal static bool TryMoveRegistration(string source, string destination, bool allowEmptyDestination, out string error)
        {
            bool success;
            LastFailureNeedsAdmin = false;
            lock(Gate)
            {
                try
                {
                    using var lease = new JournalLease();
                    EnsureAvailable();
                    //每用户项的改名/移动目标必须写回 HKCU，否则标准用户会被 HKLM 拒绝。
                    destination = RegistryScope.SiblingTarget(source, destination);
                    source = RegistryScope.ResolveStoragePath(source);
                    RegistryHistoryNode original = Capture(source, CurrentView);
                    if(original == null) throw new IOException(AppString.W("SourceKeyDeletedAt", source));
                    RegistryHistoryNode existing = Capture(destination, CurrentView);
                    if(existing != null && (!allowEmptyDestination || existing.Values.Count != 0 || existing.Children.Count != 0))
                        throw new IOException(AppString.W("TargetExists", destination));
                    success = ExecuteRegistryChange(AppString.W("HistoryMove", source), source, new[]
                    {
                        new RegistryHistoryChange { Path = source, Before = original, After = null },
                        PlanChange(destination, existing, CloneNode(original))
                    }, out error);
                }
                catch(Exception ex) { success = false; error = AppString.W("MoveFailed") + DescribeFailure(ex); }
                LastError = error;
            }
            if(success) Changed?.Invoke(null, EventArgs.Empty);
            return success;
        }

        internal static bool TrySwapRegistrations(string first, string second, out string error)
        {
            bool success;
            LastFailureNeedsAdmin = false;
            lock(Gate)
            {
                try
                {
                    using var lease = new JournalLease();
                    EnsureAvailable();
                    RegistryHistoryNode firstNode = Capture(first, CurrentView);
                    RegistryHistoryNode secondNode = Capture(second, CurrentView);
                    if(firstNode == null || secondNode == null) throw new IOException(AppString.W("SwapKeyDeleted"));
                    success = ExecuteRegistryChange(AppString.W("HistorySwap", first, second), first, new[]
                    {
                        new RegistryHistoryChange { Path = first, Before = firstNode, After = CloneNode(secondNode) },
                        new RegistryHistoryChange { Path = second, Before = secondNode, After = CloneNode(firstNode) },
                    }, out error);
                }
                catch(Exception ex) { success = false; error = AppString.W("SwapFailed") + DescribeFailure(ex); }
                LastError = error;
            }
            if(success) Changed?.Invoke(null, EventArgs.Empty);
            return success;
        }

        /// <summary>只读快照（全树），供「守护」基线使用。</summary>
        internal static RegistryHistoryNode CaptureSnapshot(string path) => Capture(path, CurrentView, false);

        /// <summary>删除整个注册表键（可撤销：撤销时整树恢复）。键已不存在时视为成功。</summary>
        internal static bool TryDeleteRegistration(string description, string path, out string error)
        {
            bool success = true;
            error = null;
            LastFailureNeedsAdmin = false;
            lock(Gate)
            {
                try
                {
                    using var lease = new JournalLease();
                    EnsureAvailable();
                    ValidatePath(path);
                    RegistryHistoryNode original = Capture(path, CurrentView);
                    if(original == null) { LastError = null; return true; }
                    success = ExecuteRegistryChange(description, path, new[]
                    {
                        new RegistryHistoryChange { Path = path, Before = original, After = null }
                    }, out error);
                }
                catch(Exception ex) { success = false; error = AppString.W("ValueChangeFailed") + DescribeFailure(ex); }
                LastError = error;
            }
            if(success) Changed?.Invoke(null, EventArgs.Empty);
            return success;
        }

        /// <summary>把指定键恢复成给定快照（可撤销：撤销回到恢复前的实际状态）。</summary>
        internal static bool TryRestoreSnapshot(string description, string path, RegistryHistoryNode desired, out string error)
        {
            bool success;
            error = null;
            LastFailureNeedsAdmin = false;
            if(desired == null) { error = AppString.W("ChangeRecordIncomplete"); return false; }
            lock(Gate)
            {
                try
                {
                    using var lease = new JournalLease();
                    EnsureAvailable();
                    ValidatePath(path);
                    RegistryHistoryNode original = Capture(path, CurrentView);
                    RegistryHistoryNode target = CloneNode(desired);
                    target.Shallow = false;
                    success = ExecuteRegistryChange(description, path, new[]
                    {
                        new RegistryHistoryChange { Path = path, Before = original, After = target }
                    }, out error);
                }
                catch(Exception ex) { success = false; error = AppString.W("ValueChangeFailed") + DescribeFailure(ex); }
                LastError = error;
            }
            if(success) Changed?.Invoke(null, EventArgs.Empty);
            return success;
        }

        internal static bool ExecuteRegistryChange(string description, string target, RegistryHistoryChange[] changes, out string error)
            => ExecuteRegistryChange(description, target, changes, out error, null);

        private static bool ExecuteRegistryChange(string description, string target, RegistryHistoryChange[] changes, out string error, Action verify)
        {
            var entry = new ChangeHistoryEntry
            {
                Description = description, Timestamp = DateTimeOffset.Now, Target = target,
                IsUndoable = true, View = CurrentView, RegistryChanges = changes.ToList()
            };
            error = null;
            LastFailureNeedsAdmin = false;
            var rollback = new Stack<Action>();
            try
            {
                using var lease = new JournalLease();
                EnsureAvailable();
                ValidateChanges(entry.RegistryChanges);
                if(entry.RegistryChanges.All(change => Equal(change.Before, change.After))) return true;
                // 改写期间临时放行被防劫持锁锁住的菜单根，事务结束后立即重新上锁。
                using(GuardLocks.WriteScope(WritePaths(entry)))
                {
                    Apply(entry, false, rollback);
                    // 日志只接受刚刚比较通过的快照，避免另一次读取把外部变化当成本次写入。
                    foreach(RegistryHistoryChange change in entry.RegistryChanges)
                    {
                        RegistryHistoryNode actual = Capture(change.Path, entry.View, IsShallow(change));
                        if(!Equal(actual, change.After)) throw new IOException(AppString.W("VerifyFailed"));
                        change.After = actual;
                    }
                    verify?.Invoke();
                }
                History.Add(entry);
                try { Save(); }
                catch { History.Remove(entry); throw; }
                // 这是用户在 Rmemu 里亲手做的改动：把它同步进守护基线，守护不能把自己的改动当成劫持。
                ContextGuard.NoteOwnChanges(ChangedPaths(entry));
                return true;
            }
            catch(Exception ex)
            {
                string rollbackError = Rollback(entry, rollback);
                error = AppString.W("ChangeIncomplete") + DescribeFailure(ex) + rollbackError;
                return false;
            }
        }

        /// <summary>最近一次失败是否因为缺少管理员权限（系统级 HKLM/HKCR 位置被拒绝访问）。</summary>
        internal static bool LastFailureNeedsAdmin { get; private set; }

        private static bool IsAccessDenied(Exception ex)
        {
            for(Exception current = ex; current != null; current = current.InnerException)
                if(current is UnauthorizedAccessException || current is System.Security.SecurityException) return true;
            return false;
        }

        /// <summary>把异常转成给用户看的说明：拒绝访问时换成“需要管理员权限”的指引（保留技术原文）。</summary>
        private static string DescribeFailure(Exception ex)
        {
            LastFailureNeedsAdmin = IsAccessDenied(ex);
            return LastFailureNeedsAdmin ? AppString.W("NeedAdminDetail", ex.Message) : ex.Message;
        }

        public static bool UndoLast()
        {
            bool success = TryUndoLast(out string error);
            if(!success && error != null) AppMessageBox.Show(error);
            return success;
        }

        public static bool TryUndoLast(out string error)
        {
            error = null;
            bool success = false;
            LastFailureNeedsAdmin = false;
            lock(Gate)
            {
                try
                {
                    using var lease = new JournalLease();
                    EnsureAvailable();
                    ChangeHistoryEntry entry = History.LastOrDefault(candidate => candidate.CanUndo);
                    if(entry == null) return false;
                    if(!Matches(entry, false))
                        throw new InvalidOperationException(AppString.W("UndoConflict") + entry.Target);
                    var rollback = new Stack<Action>();
                    try
                    {
                        using(entry.FileChange == null ? GuardLocks.WriteScope(WritePaths(entry)) : null)
                        {
                            Apply(entry, true, rollback);
                            if(!Matches(entry, true)) throw new IOException(AppString.W("UndoVerifyFailed"));
                        }
                        entry.IsUndone = true;
                        Save();
                        if(entry.FileChange == null) ContextGuard.NoteOwnChanges(ChangedPaths(entry));
                    }
                    catch(Exception ex)
                    {
                        entry.IsUndone = false;
                        throw new IOException(ex.Message + Rollback(entry, rollback), ex);
                    }
                    LastError = null;
                    success = true;
                }
                catch(Exception ex) { LastError = AppString.W("UndoFailed") + DescribeFailure(ex); }
            }
            if(success) Changed?.Invoke(null, EventArgs.Empty);
            error = LastError;
            return success;
        }

        // Other registry layers and association keys can be preconditions. Never lift locks for them or
        // teach the guard that a third-party edit of a read-only precondition was one of our own changes.
        private static IEnumerable<string> ChangedPaths(ChangeHistoryEntry entry)
            => entry.RegistryChanges.Where(change => !Equal(change.Before, change.After)).Select(change => change.Path);

        private static IEnumerable<string> WritePaths(ChangeHistoryEntry entry)
        {
            bool createsAncestor = false;
            foreach(string path in ChangedPaths(entry))
            {
                yield return path;
                if(entry.Target?.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase) == true) createsAncestor = true;
            }
            if(createsAncestor) yield return entry.Target;
        }

        private static bool IsShallow(RegistryHistoryChange change)
            => change.Before == null && change.After == null || change.Before?.Shallow == true || change.After?.Shallow == true;

        /// <summary>
        /// 守护用：某个菜单项（guardPath，HKCR 视图写法）的<b>当前实际状态</b>是否正是 Rmemu 自己最近一次操作
        /// 的结果（存在操作记录里那条 After 快照里）。是 → 守护把基线接管过去，不报成“被其他程序改了”。
        /// 用于自愈旧基线（本机制上线前留下的基线）与写入时同步失败后的补救；只认完整的（非浅）快照。
        /// </summary>
        internal static bool IsOwnResult(string guardPath)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(guardPath)) return false;
                lock(Gate)
                {
                    Load();
                    if(loadError != null) return false;
                    RegistryHistoryNode current = Capture(guardPath, CurrentView, false);
                    for(int i = History.Count - 1; i >= 0; i--)
                    {
                        ChangeHistoryEntry entry = History[i];
                        if(entry.IsUndone || entry.RegistryChanges == null) continue;
                        foreach(RegistryHistoryChange change in entry.RegistryChanges)
                        {
                            if(change == null || !SameGuardPath(change.Path, guardPath) || Equal(change.Before, change.After)) continue;
                            // 最近一次命中该路径的操作就是它：当前状态等于那次操作的 After 才算“自己改的”。
                            if(change.After == null) return current == null;
                            if(change.After.Shallow) return false;
                            return Equal(current, change.After);
                        }
                    }
                    return false;
                }
            }
            catch(Exception) { return false; }
        }

        private static bool SameGuardPath(string left, string right)
            => string.Equals(ClassesViewPath(left), ClassesViewPath(right), StringComparison.OrdinalIgnoreCase);

        /// <summary>HKCU/HKLM\Software\Classes\X 与 HKEY_CLASSES_ROOT\X 视为同一路径。</summary>
        private static string ClassesViewPath(string path)
        {
            if(string.IsNullOrEmpty(path)) return path;
            string trimmed = path.TrimEnd('\\');
            const string userClasses = @"HKEY_CURRENT_USER\Software\Classes\";
            const string machineClasses = @"HKEY_LOCAL_MACHINE\Software\Classes\";
            if(trimmed.StartsWith(userClasses, StringComparison.OrdinalIgnoreCase)) return @"HKEY_CLASSES_ROOT\" + trimmed.Substring(userClasses.Length);
            if(trimmed.StartsWith(machineClasses, StringComparison.OrdinalIgnoreCase)) return @"HKEY_CLASSES_ROOT\" + trimmed.Substring(machineClasses.Length);
            return trimmed;
        }

        private static bool Matches(ChangeHistoryEntry entry, bool before)
            => entry.FileChange != null ? entry.FileChange.Matches(before)
                : entry.RegistryChanges.All(change => MatchesSnapshot(change, entry.View, before));

        private static bool MatchesSnapshot(RegistryHistoryChange change, RegistryView view, bool before)
        {
            var expected = before ? change.Before : change.After;
            return expected == null ? !KeyExists(change.Path, view) : Equal(Capture(change.Path, view, IsShallow(change)), expected);
        }

        private static void Apply(ChangeHistoryEntry entry, bool before, Stack<Action> rollback)
        {
            if(entry.FileChange != null)
            {
                ValidateFileChange(entry);
                entry.FileChange.Apply(before, rollback);
                return;
            }
            if(!Matches(entry, !before)) throw new IOException(AppString.W("KeyChangedElsewhere"));
            foreach(RegistryHistoryChange change in entry.RegistryChanges)
                PreflightRemoval(change.Path, before ? change.After : change.Before, before ? change.Before : change.After, entry.View);
            // Build the destination before removing a moved source. Every native mutation has
            // a checked inverse, so a failure cannot silently leave an unjournalled partial edit.
            foreach(RegistryHistoryChange change in entry.RegistryChanges.OrderBy(change => (before ? change.Before : change.After) == null))
                ApplyNode(change.Path, before ? change.After : change.Before, before ? change.Before : change.After, entry.View, rollback);
        }

        private static string Rollback(ChangeHistoryEntry entry, Stack<Action> rollback)
        {
            var errors = new List<string>();
            // 写入结束后已重新上锁。日志落盘失败时，逆操作也需要临时放行。
            IDisposable scope = null;
            if(rollback.Count > 0 && entry.FileChange == null)
            {
                try { scope = GuardLocks.WriteScope(WritePaths(entry)); }
                catch(Exception ex) { errors.Add(ex.Message); }
            }
            using(scope)
            {
                while(rollback.Count != 0)
                {
                    try { rollback.Pop()(); }
                    catch(Exception ex) { errors.Add(ex.Message); }
                }
            }
            return errors.Count == 0 ? AppString.W("RolledBack") : AppString.W("PartialRollback") + string.Join("\r\n", errors);
        }

        private static void ApplyNode(string path, RegistryHistoryNode expected, RegistryHistoryNode desired,
            RegistryView view, Stack<Action> rollback)
        {
            if(Equal(expected, desired)) return;
            if(expected == null)
            {
                EnsureKey(path, view, rollback);
                expected = new RegistryHistoryNode { SecurityDescriptor = ReadSecurity(path, view) };
            }
            // Restore security before creating children so descendants inherit the desired DACL.
            if(desired != null && desired.SecurityDescriptor != null && !EqualSecurity(expected.SecurityDescriptor, desired.SecurityDescriptor))
            {
                string originalSecurity = expected.SecurityDescriptor;
                SetCheckedSecurity(path, originalSecurity, desired.SecurityDescriptor, view);
                string appliedSecurity = ReadSecurity(path, view);
                rollback.Push(() =>
                {
                    if(!EqualSecurity(ReadSecurity(path, view), originalSecurity)) SetCheckedSecurity(path, appliedSecurity, originalSecurity, view);
                });
            }
            foreach(RegistryHistoryValue value in expected.Values)
            {
                RegistryHistoryValue replacement = desired?.Values.FirstOrDefault(candidate => candidate.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase));
                ChangeValue(path, value.Name, value, replacement, view, rollback);
            }
            if(desired != null)
                foreach(RegistryHistoryValue value in desired.Values)
                    if(!expected.Values.Any(candidate => candidate.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase)))
                        ChangeValue(path, value.Name, null, value, view, rollback);
            foreach(var child in expected.Children)
            {
                RegistryHistoryNode replacement = null;
                desired?.Children.TryGetValue(child.Key, out replacement);
                ApplyNode(path + "\\" + child.Key, child.Value, replacement, view, rollback);
            }
            if(desired != null)
                foreach(var child in desired.Children)
                    if(!expected.Children.ContainsKey(child.Key)) ApplyNode(path + "\\" + child.Key, null, child.Value, view, rollback);
            if(desired == null)
            {
                QueueRestore(path, expected, view, rollback);
                RemoveEmptyKey(path, view);
            }
        }

        // A deletion pushes one restoration unit; if a later parent deletion also queues,
        // LIFO still restores the parent first and the child sees its inherited ACL.
        private static void QueueRestore(string path, RegistryHistoryNode expected, RegistryView view, Stack<Action> rollback)
        {
            rollback.Push(() =>
            {
                if(KeyExists(path, view))
                {
                    // A parent deletion may already have restored this subtree.
                    if(Equal(Capture(path, view), expected)) return;
                    throw new IOException(AppString.W("KeyRecreated", path));
                }
                using(RegistryKey restored = OpenKey(path, true, true, view)) { }
                if(expected.SecurityDescriptor != null) SetCheckedSecurity(path, ReadSecurity(path, view), expected.SecurityDescriptor, view);
                foreach(RegistryHistoryValue value in expected.Values)
                    SetCheckedValue(path, value.Name, null, value, view);
                foreach(var child in expected.Children)
                    RestoreDeletedNode(path + "\\" + child.Key, child.Value, view);
            });
        }

        private static void RestoreDeletedNode(string path, RegistryHistoryNode node, RegistryView view)
        {
            if(KeyExists(path, view)) throw new IOException(AppString.W("KeyRecreated", path));
            using(RegistryKey created = OpenKey(path, true, true, view)) { }
            if(node.SecurityDescriptor != null) SetCheckedSecurity(path, ReadSecurity(path, view), node.SecurityDescriptor, view);
            foreach(RegistryHistoryValue value in node.Values)
                SetCheckedValue(path, value.Name, null, value, view);
            foreach(var child in node.Children)
                RestoreDeletedNode(path + "\\" + child.Key, child.Value, view);
        }


        private static void EnsureKey(string path, RegistryView view, Stack<Action> rollback)
        {
            if(KeyExists(path, view)) throw new IOException(AppString.W("TargetExists", path));
            string parent = RegistryEx.GetParentPath(path);
            if(parent.Contains('\\') && !KeyExists(parent, view)) EnsureKey(parent, view, rollback);
            using(RegistryKey created = OpenKey(path, true, true, view)) { }
            rollback.Push(() => RemoveEmptyKey(path, view));
        }

        private static void RemoveEmptyKey(string path, RegistryView view)
        {
            using(RegistryKey key = OpenKey(path, false, false, view))
            {
                if(key == null) return;
                if(key.ValueCount != 0 || key.SubKeyCount != 0) throw new IOException(AppString.W("KeyHasExternalData", path));
            }
            using(RegistryKey parent = OpenKey(RegistryEx.GetParentPath(path), true, false, view))
                parent?.DeleteSubKey(RegistryEx.GetKeyName(path), false);
        }

        private static void ChangeValue(string path, string name, RegistryHistoryValue expected,
            RegistryHistoryValue desired, RegistryView view, Stack<Action> rollback)
        {
            if(EqualValue(expected, desired)) return;
            SetCheckedValue(path, name, expected, desired, view);
            rollback.Push(() => SetCheckedValue(path, name, desired, expected, view, restoring: true));
        }

        private static void SetCheckedValue(string path, string name, RegistryHistoryValue expected,
            RegistryHistoryValue desired, RegistryView view, bool restoring = false)
        {
            using(RegistryKey key = OpenKey(path, true, false, view))
            {
                if(key == null) throw new IOException(AppString.W("KeyDeleted", path));
                RegistryHistoryValue actual = key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)
                    ? EncodeValue(name, key.GetValueKind(name), key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)) : null;
                // 移动失败后，QueueRestore 可能已将整个源键连同此值恢复。
                if(restoring && EqualValue(actual, desired)) return;
                if(!EqualValue(actual, expected)) throw new IOException(AppString.W("ValueChangedElsewhere", path) + "\\" + name);
                if(desired == null) key.DeleteValue(name, false);
                else key.SetValue(name, desired.GetData(), desired.Kind);
            }
        }

        private static bool EqualValue(RegistryHistoryValue first, RegistryHistoryValue second)
            => ReferenceEquals(first, second) || first != null && second != null && first.Kind == second.Kind
                && first.Name.Equals(second.Name, StringComparison.OrdinalIgnoreCase) && first.Data.SequenceEqual(second.Data);

        private const AccessControlSections SecuritySections = AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access;

        private static string ReadSecurity(string path, RegistryView view)
        {
            using(RegistryKey key = OpenKey(path, false, false, view))
                return StripGuardAce(key?.GetAccessControl(SecuritySections).GetSecurityDescriptorSddlForm(SecuritySections));
        }

        /// <summary>
        /// 去掉 Rmemu 防劫持锁（GuardLocks）加的那条 Everyone 拒绝 ACE 后再参与快照与比较：
        /// 临时放行（ACE 被移走）与上锁期间读到的安全描述符必须视为相同，否则事务校验/撤销会误报“被其他操作修改”。
        /// 我们的 ACE 只控制写入拒绝，不是用户的安全配置；其余 ACE 仍逐条比较。
        /// </summary>
        private static string StripGuardAce(string sddl)
        {
            if(string.IsNullOrEmpty(sddl) || sddl.IndexOf("WD)", StringComparison.Ordinal) < 0) return sddl;
            try
            {
                var security = new RegistrySecurity();
                security.SetSecurityDescriptorSddlForm(sddl, SecuritySections);
                var own = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
                    .Where(GuardLocks.IsOwnDenyRule).ToList();
                if(own.Count == 0) return sddl;
                foreach(RegistryAccessRule rule in own) security.RemoveAccessRule(rule);
                return security.GetSecurityDescriptorSddlForm(SecuritySections);
            }
            catch(Exception) { return sddl; }
        }

        private static bool EqualSecurity(string first, string second)
        {
            if(first == second) return true;
            if(first == null || second == null) return false;
            var one = new RegistrySecurity();
            var two = new RegistrySecurity();
            one.SetSecurityDescriptorSddlForm(first, SecuritySections);
            two.SetSecurityDescriptorSddlForm(second, SecuritySections);
            if(!Equals(one.GetOwner(typeof(SecurityIdentifier)), two.GetOwner(typeof(SecurityIdentifier)))
                || !Equals(one.GetGroup(typeof(SecurityIdentifier)), two.GetGroup(typeof(SecurityIdentifier)))) return false;
            var oneRules = one.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>().Select(NormalizeRule).ToArray();
            var twoRules = two.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>().Select(NormalizeRule).ToArray();
            return oneRules.OrderBy(rule => rule, StringComparer.Ordinal).SequenceEqual(twoRules.OrderBy(rule => rule, StringComparer.Ordinal));
        }

        private static string NormalizeRule(RegistryAccessRule rule)
            => rule.IdentityReference.Value + "|" + rule.RegistryRights + "|" + rule.AccessControlType
                + "|" + rule.InheritanceFlags + "|" + rule.PropagationFlags + "|" + rule.IsInherited;

        private static void SetCheckedSecurity(string path, string expected, string desired, RegistryView view)
        {
            if(!EqualSecurity(ReadSecurity(path, view), expected)) throw new IOException(AppString.W("PermissionsChanged", path));
            RegistryEx.GetRootAndSubRegPath(path, out RegistryKey systemRoot, out string relative);
            using(systemRoot)
            using(RegistryKey root = RegistryKey.OpenBaseKey(GetHive(systemRoot.Name), view))
            using(RegistryKey key = OpenFullControl(path, root, relative, view))
            {
                if(key == null) throw new IOException(AppString.W("KeyDeleted", path));
                var original = key.GetAccessControl(SecuritySections);
                var replacement = new RegistrySecurity();
                replacement.SetSecurityDescriptorSddlForm(desired, SecuritySections);
                AccessControlSections changed = AccessControlSections.Access;
                if(!Equals(original.GetOwner(typeof(SecurityIdentifier)), replacement.GetOwner(typeof(SecurityIdentifier)))) changed |= AccessControlSections.Owner;
                if(!Equals(original.GetGroup(typeof(SecurityIdentifier)), replacement.GetGroup(typeof(SecurityIdentifier)))) changed |= AccessControlSections.Group;
                var update = new RegistrySecurity();
                update.SetSecurityDescriptorSddlForm(desired, changed);
                key.SetAccessControl(update);
            }
            if(!EqualSecurity(ReadSecurity(path, view), desired)) throw new IOException(AppString.W("PermissionsVerifyFailed", path));
        }

        /// <summary>以完全控制权限打开键（读/改 DACL 用）。被拒绝访问时如实抛“无权写入”：
        /// .NET 的 OpenSubKey(..., FullControl) 对 HKCR 路径会静默返回 null（看起来像键不存在），对 HKCU 路径抛 SecurityException。</summary>
        private static RegistryKey OpenFullControl(string path, RegistryKey root, string relative, RegistryView view)
        {
            RegistryKey key;
            try { key = root.OpenSubKey(relative, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl); }
            catch(Exception ex) when(IsAccessDenied(ex))
            {
                throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path), ex);
            }
            if(key == null && KeyExists(path, view)) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path));
            return key;
        }

        private static RegistryHive GetHive(string root) => root switch
        {
            "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot, "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine, "HKEY_USERS" => RegistryHive.Users,
            "HKEY_CURRENT_CONFIG" => RegistryHive.CurrentConfig, _ => throw new InvalidDataException(AppString.W("UnknownHive"))
        };

        private static void PreflightRemoval(string path, RegistryHistoryNode expected, RegistryHistoryNode desired, RegistryView view)
        {
            if(expected == null) return;
            if(desired == null)
            {
                if(expected.SecurityDescriptor == null) throw new IOException(AppString.W("NoSecurityCannotRecreate", path));
                RegistryEx.GetRootAndSubRegPath(path, out RegistryKey systemRoot, out string relative);
                using(systemRoot)
                using(RegistryKey root = RegistryKey.OpenBaseKey(GetHive(systemRoot.Name), view))
                using(RegistryKey key = OpenFullControl(path, root, relative, view))
                    if(key == null) throw new IOException(AppString.W("KeyDeleted", path));
            }
            foreach(var child in expected.Children)
            {
                RegistryHistoryNode replacement = null;
                desired?.Children.TryGetValue(child.Key, out replacement);
                PreflightRemoval(path + "\\" + child.Key, child.Value, replacement, view);
            }
        }

        internal static RegistryHistoryNode CloneNode(RegistryHistoryNode node)
        {
            if(node == null) return null;
            var copy = new RegistryHistoryNode { SecurityDescriptor = node.SecurityDescriptor, Shallow = node.Shallow };
            foreach(RegistryHistoryValue value in node.Values)
                copy.Values.Add(new RegistryHistoryValue { Name = value.Name, Kind = value.Kind, Data = (string[])value.Data.Clone() });
            foreach(var child in node.Children) copy.Children.Add(child.Key, CloneNode(child.Value));
            return copy;
        }

        internal static RegistryHistoryChange PlanChange(string path, RegistryHistoryNode before, RegistryHistoryNode after)
        {
            // Include only ancestors this operation creates. Undo must not leave empty keys,
            // and must refuse if another application has since added data beneath them.
            if(before == null && after != null)
            {
                string parent = RegistryEx.GetParentPath(path);
                while(parent.Contains('\\') && !KeyExists(parent, CurrentView))
                {
                    var container = new RegistryHistoryNode();
                    container.Children.Add(RegistryEx.GetKeyName(path), after);
                    after = container;
                    path = parent;
                    parent = RegistryEx.GetParentPath(path);
                }
            }
            return new RegistryHistoryChange { Path = path, Before = before, After = after };
        }

        internal static RegistryHistoryValue EncodeValue(string name, RegistryValueKind kind, object data)
        {
            string[] encoded;
            switch(kind)
            {
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString: encoded = new[] { (string)data }; break;
                case RegistryValueKind.MultiString: encoded = (string[])((string[])data).Clone(); break;
                case RegistryValueKind.DWord: encoded = new[] { Convert.ToInt32(data, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) }; break;
                case RegistryValueKind.QWord: encoded = new[] { Convert.ToInt64(data, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) }; break;
                case RegistryValueKind.Binary:
                case RegistryValueKind.None: encoded = new[] { Convert.ToBase64String((byte[])data) }; break;
                default: throw new InvalidDataException(AppString.W("UnsupportedValueKind", kind));
            }
            return new RegistryHistoryValue { Name = name, Kind = kind, Data = encoded };
        }

        private static bool Equal(RegistryHistoryNode first, RegistryHistoryNode second)
        {
            if(ReferenceEquals(first, second)) return true;
            if(first == null || second == null || first.Values.Count != second.Values.Count) return false;
            if(first.SecurityDescriptor != null && second.SecurityDescriptor != null && !EqualSecurity(first.SecurityDescriptor, second.SecurityDescriptor)) return false;
            foreach(RegistryHistoryValue value in first.Values)
                if(!EqualValue(value, second.Values.FirstOrDefault(candidate => candidate.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase)))) return false;
            //任一侧是浅快照：只约定该键自身的值与权限，子键不在比较范围内。
            if(first.Shallow || second.Shallow) return true;
            if(first.Children.Count != second.Children.Count) return false;
            foreach(var child in first.Children)
            {
                var matching = second.Children.FirstOrDefault(candidate => candidate.Key.Equals(child.Key, StringComparison.OrdinalIgnoreCase));
                if(matching.Value == null || !Equal(child.Value, matching.Value)) return false;
            }
            return true;
        }


        private static bool KeyExists(string path, RegistryView view)
        {
            using(RegistryKey key = OpenKey(path, false, false, view)) return key != null;
        }

        private static RegistryHistoryNode Capture(string path, RegistryView view, bool shallow = false)
        {
            using(RegistryKey key = OpenKey(path, false, false, view))
                return key == null ? null : Capture(key, new SnapshotBudget(), 0, shallow);
        }

        private static RegistryHistoryNode Capture(RegistryKey key, SnapshotBudget budget, int depth, bool shallow)
        {
            budget.AddKey(depth);
            var node = new RegistryHistoryNode { SecurityDescriptor = StripGuardAce(key.GetAccessControl(SecuritySections).GetSecurityDescriptorSddlForm(SecuritySections)), Shallow = shallow };
            budget.AddSecurity(node.SecurityDescriptor);
            foreach(string name in key.GetValueNames().OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                RegistryValueKind kind = key.GetValueKind(name);
                object data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                string[] encoded;
                switch(kind)
                {
                    case RegistryValueKind.String:
                    case RegistryValueKind.ExpandString: encoded = new[] { (string)data }; break;
                    case RegistryValueKind.MultiString: encoded = (string[])data; break;
                    case RegistryValueKind.DWord: encoded = new[] { ((int)data).ToString(CultureInfo.InvariantCulture) }; break;
                    case RegistryValueKind.QWord: encoded = new[] { ((long)data).ToString(CultureInfo.InvariantCulture) }; break;
                    case RegistryValueKind.Binary:
                    case RegistryValueKind.None: encoded = new[] { Convert.ToBase64String((byte[])data) }; break;
                    default: throw new InvalidDataException(AppString.W("UnsupportedValueKind", kind));
                }
                budget.AddValue(name, encoded);
                node.Values.Add(new RegistryHistoryValue { Name = name, Kind = kind, Data = encoded });
            }
            if(shallow) return node;
            foreach(string name in key.GetSubKeyNames().OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                using(RegistryKey child = key.OpenSubKey(name))
                {
                    if(child == null) throw new IOException(AppString.W("KeyDeletedWhileReading", name));
                    node.Children.Add(name, Capture(child, budget, depth + 1, false));
                }
            }
            return node;
        }


        private static void ValidateChanges(IEnumerable<RegistryHistoryChange> changes)
        {
            var paths = new List<string>();
            foreach(RegistryHistoryChange change in changes)
            {
                if(change == null) throw new InvalidDataException(AppString.W("ChangeRecordIncomplete"));
                ValidatePath(change.Path);
                RegistryEx.GetRootAndSubRegPath(change.Path, out RegistryKey root, out string relative);
                string path;
                using(root) { path = root.Name + "\\" + relative; }
                if(paths.Any(existing => existing.Equals(path, StringComparison.OrdinalIgnoreCase)
                    || existing.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(existing + "\\", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException(AppString.W("ChangePathsOverlap"));
                paths.Add(path);
                ValidateNode(change.Before);
                ValidateNode(change.After);
            }
        }

        private static void ValidatePath(string path)
        {
            if(string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0 || path.Split('\\').Any(string.IsNullOrWhiteSpace) || path.IndexOf('\\') <= 0)
                throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        }

        private static RegistryKey OpenKey(string path, bool writable, bool create, RegistryView view)
        {
            bool rootOnly = path != null && !path.Contains('\\');
            if(!rootOnly) ValidatePath(path);
            int separator = path.IndexOf('\\');
            string rootName = (rootOnly ? path : path.Substring(0, separator)).ToUpperInvariant();
            RegistryHive hive;
            switch(rootName)
            {
                case "HKEY_CLASSES_ROOT": case "HKCR": hive = RegistryHive.ClassesRoot; break;
                case "HKEY_CURRENT_USER": case "HKCU": hive = RegistryHive.CurrentUser; break;
                case "HKEY_LOCAL_MACHINE": case "HKLM": hive = RegistryHive.LocalMachine; break;
                case "HKEY_USERS": case "HKU": hive = RegistryHive.Users; break;
                case "HKEY_CURRENT_CONFIG": case "HKCC": hive = RegistryHive.CurrentConfig; break;
                default: throw new InvalidDataException(AppString.W("UnknownHive"));
            }
            using(RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
            {
                string subkey = rootOnly ? "" : path.Substring(separator + 1);
                if(create) return root.CreateSubKey(subkey, writable);
                RegistryKey key;
                try { key = root.OpenSubKey(subkey, writable); }
                catch(Exception ex) when(writable && IsAccessDenied(ex))
                {
                    throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path), ex);
                }
                if(key == null && writable && !rootOnly)
                {
                    // .NET 在访问被拒时把 OpenSubKey(writable:true) 报成 null（看起来像键不存在）：
                    // 只读能打开说明键还在，真正的问题是没权限写 → 如实报“无权写入”，不谎称“已被删除”。
                    using RegistryKey existing = root.OpenSubKey(subkey, false);
                    if(existing != null) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path));
                }
                return key;
            }
        }
    }
}
