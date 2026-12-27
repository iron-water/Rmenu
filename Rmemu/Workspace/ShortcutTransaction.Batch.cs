using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kind = Rmemu.Workspace.FileVisibility.Kind;

namespace Rmemu.Workspace;

internal sealed partial class ShortcutTransaction
{
    internal sealed record Image(FileVisibility Info, byte[] Bytes)
    {
        internal string Name => Info.Path;
        internal Image At(string path)
        {
            var copy = Info.Copy();
            copy.Path = path;
            return new Image(copy, Bytes);
        }
    }

    internal sealed record Change(Image Before, Image After)
    {
        internal Image Side(bool before) => before ? Before : After;
        internal bool Moving => Before != null && After != null && Before.Name != After.Name;
    }

    private static bool Same(Image x, Image y)
    {
        if(x == null || y == null) return x == y;
        var a = x.Info;
        var b = y.Info;
        return a.VolumeSerialNumber == b.VolumeSerialNumber && a.FileId == b.FileId && a.CreationTime == b.CreationTime
            && a.Attributes == b.Attributes && a.Length == b.Length && (x.Bytes == null || a.LastWriteTime == b.LastWriteTime)
            && x.Bytes.AsSpan().SequenceEqual(y.Bytes);
    }

    // v3 contains data only. Staging paths, verification callbacks and open handles never enter the journal.
    internal sealed record Batch(Change Group, Change[] Files)
    {
        internal string Target => ((Group ?? Files[0]).Before ?? (Group ?? Files[0]).After).Name;
        internal IEnumerable<Change> All => Group == null ? Files : Files.Prepend(Group);

        internal void Validate(bool planning)
        {
            RequireUser();
            if(Files == null || Files.Length > MaxFiles || Files.Length == 0 && Group == null)
                throw new InvalidDataException(Invalid);
            long total = 0;
            var sources = new HashSet<string>(Names);
            var targets = new HashSet<string>(Names);
            void ValidateImage(Image item, bool before, bool directory, bool creating)
            {
                if(item?.Info == null) throw new InvalidDataException(Invalid);
                var kind = Check(item.Name);
                item.Info.ValidateMetadata(kind, creating);
                if(directory != (kind == Kind.Group) || directory != (item.Bytes == null)
                    || item.Info.Length != (item.Bytes?.Length ?? 0)
                    || !(before ? sources : targets).Add(item.Name)) throw new InvalidDataException(Invalid);
                total += item.Info.Length;
                if(item.Info.Length > MaxBytes || total > MaxTotal) throw new InvalidDataException(Limit);
                if(!directory && Group != null && Path.GetDirectoryName(item.Name) != Group.Side(before)?.Name)
                    throw new InvalidDataException(Invalid);
            }
            foreach(var change in All)
            {
                if(change == null || change.Before == null && change.After == null) throw new InvalidDataException(Invalid);
                bool directory = ReferenceEquals(change, Group);
                var a = change.Before;
                var b = change.After;
                if(a != null) ValidateImage(a, true, directory, false);
                if(b != null) ValidateImage(b, false, directory, planning && a == null);
                if(!directory && Group != null && ((a == null) != (Group.Before == null) || (b == null) != (Group.After == null)))
                    throw new InvalidDataException(Invalid);
                if(a == null || b == null) continue;
                if(a.Info.FileId != b.Info.FileId || a.Info.VolumeSerialNumber != b.Info.VolumeSerialNumber
                    || a.Info.CreationTime != b.Info.CreationTime || Check(a.Name) == Kind.Recipient)
                    throw new InvalidDataException(Invalid);
                if(change.Moving)
                {
                    if(!Same(a, b) || Names.Equals(a.Name, b.Name)) throw new InvalidDataException(Invalid);
                    if(Group == null && (Check(a.Name) != Kind.Link || Check(b.Name) != Kind.Link
                        || (Path.GetDirectoryName(a.Name) == MenuFolder("SendTo")) != (Path.GetDirectoryName(b.Name) == MenuFolder("SendTo"))))
                        throw new InvalidDataException(Invalid);
                    if(Group != null && !directory && Path.GetFileName(a.Name) != Path.GetFileName(b.Name))
                        throw new InvalidDataException(Invalid);
                }
                else if(Group != null) throw new InvalidDataException(Invalid);
            }
            // A create must never act as replacement, even if preceded by a delete of the same path.
            foreach(var change in Files)
                if(change.Before == null && sources.Contains(change.After.Name) || change.After == null && targets.Contains(change.Before.Name))
                    throw new InvalidDataException(Invalid);
        }

        internal void Verify(bool before)
        {
            if(Group != null)
            {
                var active = Group.Side(before);
                var other = Group.Side(!before);
                if(other != null && Snapshot(other.Name) != null) throw new IOException(Exists);
                if(active == null) return;
                if(!Same(active, Snapshot(active.Name)) || !Enumerate(active.Name, true)
                    .SequenceEqual(Files.Select(file => file.Side(before).Name).Order(Names))) throw new IOException(Conflict);
            }
            var expected = Files.Select(file => file.Side(before)).Where(item => item != null).ToDictionary(item => item.Name, Names);
            foreach(var item in expected.Values)
                if(!Same(item, Snapshot(item.Name))) throw new IOException(Conflict);
            if(Group != null) return;
            foreach(var item in Files.Select(file => file.Side(!before)))
                if(item != null && !expected.ContainsKey(item.Name) && Snapshot(item.Name) != null) throw new IOException(Exists);
        }

        internal void Apply(bool before, Stack<Action> rollback, List<Action> cleanup, Action<FileVisibility, FileVisibility> rebound)
        {
            Validate(!before);
            Verify(!before);
            if(Group != null)
            {
                var source = Group.Side(!before);
                var target = Group.Side(before);
                if(source == null)
                {
                    Create(target, rollback, rebound);
                    foreach(var file in Files) Create(file.Side(before), rollback, rebound);
                }
                else if(target == null) StageRemoval(source, Files.Select(file => file.Side(!before)), rollback, cleanup);
                else Rename(source, target.Name, rollback);
            }
            else
            {
                var staged = new List<(Image Temp, string Destination)>();
                foreach(var change in Files)
                {
                    var source = change.Side(!before);
                    var target = change.Side(before);
                    if(source == null) Create(target, rollback, rebound);
                    else if(target == null) StageRemoval(source, Array.Empty<Image>(), rollback, cleanup);
                    else if(change.Moving)
                    {
                        var temp = source.At(TemporaryName(source.Name));
                        Rename(source, temp.Name, rollback);
                        staged.Add((temp, target.Name));
                    }
                    else Replace(source, target, rollback);
                }
                foreach(var move in staged) Rename(move.Temp, move.Destination, rollback);
            }
            Validate(false);
            Verify(before);
        }

        internal IEnumerable<(string Path, byte[] Content)> GuardChanges(bool before)
        {
            // Remove old names before adding the new ones, including for a swap or a renamed whole group.
            foreach(var file in Files)
                if(file.Side(!before) is Image old && (file.Moving || file.Side(before) == null)) yield return (old.Name, null);
            foreach(var file in Files)
                if(file.Side(before) is Image current) yield return (current.Name, current.Bytes);
        }
    }
}
