using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

/// <summary>Combines registration snapshots. Explorer can still filter or generate commands at display time.</summary>
internal static partial class AnalysisCatalog
{
    internal delegate IReadOnlyList<MenuEntry> Loader(string scene, string argument, CancellationToken token);
    internal readonly record struct Association(string ProgId, string PerceivedType);

    internal static IReadOnlyList<MenuEntry> Analyze(IReadOnlyList<string> paths, CancellationToken token) =>
        Analyze(paths, token, path => File.GetAttributes(path).HasFlag(FileAttributes.Directory),
            ReadShortcut, ReadAssociation, ShellCatalog.Load);

    // Keep all I/O at the boundary. A selection can contain thousands of files of the same type.
    internal static IReadOnlyList<MenuEntry> Analyze(IReadOnlyList<string> paths, CancellationToken token,
        Func<string, bool> isDirectory, Func<string, string> readShortcut,
        Func<string, Association> readAssociation, Loader load)
    {
        token.ThrowIfCancellationRequested();
        if(paths == null || paths.Count == 0) return [];
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int invalid = 0;
        var groups = new Dictionary<(string Type, bool Indirect), int>();
        var rows = new Results(token);
        string Include(string path, bool indirect)
        {
            token.ThrowIfCancellationRequested();
            string type = isDirectory(path)
                ? Path.GetPathRoot(path) == path ? "Drive" : "Directory"
                : Path.GetExtension(path).ToLowerInvariant();
            var group = (type.Length == 0 ? "." : type, indirect);
            groups[group] = groups.GetValueOrDefault(group) + 1;
            return type;
        }

        foreach(string input in paths)
        {
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(input)) continue;
            string path = null;
            try
            {
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
                if(!selected.Add(path)) continue;
                if(Include(path, false) != ".lnk") continue;
                // Keep the link's own registrations even for a missing, broken or cyclic target.
                token.ThrowIfCancellationRequested();
                string target = readShortcut(path);
                if(!string.IsNullOrWhiteSpace(target) && Path.IsPathFullyQualified(target))
                    Include(Path.TrimEndingDirectorySeparator(target), true);
            }
            catch(Exception ex) when(IsReadError(ex))
            {
                if(path == null) invalid++;
                rows.Error(input, ex);
            }
        }

        var cache = new Dictionary<(string, string), IReadOnlyList<MenuEntry>>();
        IReadOnlyList<MenuEntry> Snapshot(string scene, string arg = null)
        {
            token.ThrowIfCancellationRequested();
            if(!cache.TryGetValue((scene, arg), out var items))
                cache[(scene, arg)] = items = rows.Read(load, scene, arg);
            return items;
        }

        foreach(var ((type, indirect), count) in groups)
        {
            token.ThrowIfCancellationRequested();
            string context = type switch { "Directory" => "目录", "Drive" => "驱动器", "." => "无后缀", _ => type };
            if(indirect) context = "快捷方式目标 " + context;
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(MenuEntry entry, string scene)
            {
                int hits = !indirect && matched.Add(entry.Id) ? count : 0;
                rows.Add(entry, context, scene, hits);
            }
            void Scene(string name, string argument = null)
            {
                foreach(var entry in Snapshot(name, argument)) Add(entry, name);
            }

            var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AllFilesystemObjects", type };
            Scene("AllObjects");
            if(type is "Directory" or "Drive")
            {
                types.Add("Folder");
                Scene("Folder");
                Scene(type);
            }
            else
            {
                types.Add("*");
                Scene("File");
                if(type == ".lnk") Scene("LnkFile");
                else if(type == ".exe") Scene("ExeFile");
                else if(type != ".") Scene("CustomExtension", type);
                token.ThrowIfCancellationRequested();
                try
                {
                    var association = readAssociation(type);
                    if(string.IsNullOrEmpty(association.ProgId))
                    {
                        types.Add("Unknown");
                        Scene("UnknownType");
                    }
                    else
                    {
                        types.Add(association.ProgId);
                        if(association.ProgId.StartsWith(@"Applications\", StringComparison.OrdinalIgnoreCase))
                            Scene("CustomRegPath", @"HKEY_CLASSES_ROOT\" + association.ProgId);
                    }
                    if(!string.IsNullOrEmpty(association.PerceivedType))
                    {
                        types.Add(association.PerceivedType);
                        Scene("PerceivedType", association.PerceivedType);
                    }
                }
                catch(Exception ex) when(IsReadError(ex)) { rows.Error(type, ex); }
            }

            foreach(var entry in Snapshot("Modern"))
            {
                token.ThrowIfCancellationRequested();
                if(entry.Payload is ModernExtensionEntry modern)
                {
                    if(modern.ItemTypes?.Split(',', StringSplitOptions.TrimEntries).Any(types.Contains) == true)
                        Add(entry, "Modern");
                }
                else if(!entry.Enabled.HasValue && !string.IsNullOrEmpty(entry.ReadOnlyReason))
                    rows.Add(entry, "现代扩展", "Modern", 0);
            }
        }
        return rows.Finish(selected.Count + invalid);
    }

    private sealed class Results(CancellationToken token)
    {
        private sealed class Match(MenuEntry entry)
        {
            internal MenuEntry Entry = entry;
            internal readonly HashSet<string> Contexts = new(StringComparer.OrdinalIgnoreCase);
            internal readonly HashSet<string> Terms = new(StringComparer.OrdinalIgnoreCase);
            internal int Hits;
            internal bool Modern;
        }

        private readonly Dictionary<string, Match> matches = new(StringComparer.OrdinalIgnoreCase);

        internal IReadOnlyList<MenuEntry> Read(Loader load, string scene, string argument)
        {
            token.ThrowIfCancellationRequested();
            try { return load(scene, argument, token); }
            catch(Exception ex) when(IsReadError(ex))
            {
                Error(argument == null ? scene : scene + " " + argument, ex);
                return [];
            }
        }

        internal void Error(string source, Exception ex) => Add(new MenuEntry("analysis:error:" + source,
            "无法读取项目", ex.Message, source, ReadOnlyReason: ex.Message), "读取失败", source, 0);

        // HKCR preserves caller casing. The shell and modern scans can open the same key with different casing.
        private static bool SameTarget(ShellTarget left, ShellTarget right) => ReferenceEquals(left, right)
            || left != null && right != null && left.HandlerId == right.HandlerId && left.IsSubItem == right.IsSubItem
            && left.ExpectedCommandHandler == right.ExpectedCommandHandler
            && StringComparer.OrdinalIgnoreCase.Equals(left.RegPath, right.RegPath);

        internal void Add(MenuEntry row, string context, string scene, int hits = 0)
        {
            token.ThrowIfCancellationRequested();
            if(!matches.TryGetValue(row.Id, out var match)) matches.Add(row.Id, match = new Match(row));
            else
            {
                var first = match.Entry;
                if(first.Enabled != row.Enabled || !SameTarget(first.Target, row.Target) || first.Action != row.Action
                    || first.Action != null && !Equals(first.Payload, row.Payload))
                    match.Entry = first with { ReadOnlyReason = "同一注册项的状态或操作目标不一致，请刷新后核对。" };
                else if(string.IsNullOrEmpty(first.ReadOnlyReason) && !string.IsNullOrEmpty(row.ReadOnlyReason))
                    match.Entry = first with { ReadOnlyReason = row.ReadOnlyReason };
                // An unpackaged ExplorerCommandHandler also appears in the classic shell snapshot.
                if(first.Action == null && first.Payload == null && row.Payload is ModernExtensionEntry)
                    match.Entry = match.Entry with { Payload = row.Payload };
            }
            match.Hits += hits;
            match.Modern |= scene == "Modern";
            match.Contexts.Add(context);
            match.Terms.Add(scene);
            match.Terms.Add(row.Title);
            match.Terms.Add(row.Subtitle);
            match.Terms.Add(row.SearchText);
            match.Terms.Add(row.Source);
        }

        internal IReadOnlyList<MenuEntry> Finish(int total = 0)
        {
            var result = new List<MenuEntry>(matches.Count);
            foreach(var match in matches.Values)
            {
                token.ThrowIfCancellationRequested();
                var row = match.Entry;
                string context = string.Join("、", match.Contexts.Take(4));
                if(match.Contexts.Count > 4) context += $" 等 {match.Contexts.Count} 类";
                if(total > 0 && match.Modern && !match.Contexts.Contains("现代扩展")) context += " · 现代扩展";
                string reason = row.ReadOnlyReason;
                if(total > 0 && match.Hits > 0)
                {
                    if(match.Hits < total && string.IsNullOrEmpty(reason))
                        reason = $"仅关联到 {match.Hits}/{total} 个所选对象，无法确认多选时的归属。";
                    context = $"注册候选 · {match.Hits}/{total} · {context}";
                }
                else if(total > 0 && string.IsNullOrEmpty(reason))
                    reason = "仅关联到快捷方式目标，无法确认属于所选对象。";
                result.Add(row with
                {
                    Subtitle = string.IsNullOrEmpty(row.Subtitle) ? context : context + " · " + row.Subtitle,
                    SearchText = string.Join(" ", match.Terms) + " " + string.Join(" ", match.Contexts),
                    ReadOnlyReason = reason
                });
            }
            token.ThrowIfCancellationRequested();
            return result;
        }
    }
}
