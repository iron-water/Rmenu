using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Rmemu.Methods;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

public sealed partial class PreferencesView
{
    private async Task ChangeDirectoryAsync(int index)
    {
        string source = AppConfig.ConfigDir;
        string target = index == 0 ? AppConfig.AppDataConfigDir : AppConfig.AppConfigDir;
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
        string warning = Pick("将配置、备份和字典移至以下目录并重启 Rmemu。已有的目标目录将改名保留。部分增强菜单可能需要重新启用。",
            "Move settings, backups and dictionaries here and restart Rmemu. Any existing destination will be renamed and kept. Some enhanced menus may need to be enabled again.");
        if (!await ConfirmAsync(Pick("迁移配置？", "Move configuration?"), warning + "\n\n" + target,
            Pick("迁移并重启", "Move and restart"))) return;
        if (RestartRequested == null) throw new InvalidOperationException(Pick("无法重启 Rmemu。", "Rmemu cannot restart."));
        EnsureUpdatesIdle();
        if (Directory.GetParent(target) is not { } parent) throw new IOException(target);
        Directory.CreateDirectory(parent.FullName);
        RejectLink(source);
        RejectLink(parent.FullName);
        if (Directory.Exists(target)) RejectLink(target);

        // On one volume a directory rename moves every item together. Across volumes, publish only
        // after verifying the copy. AppConfig chooses a writable portable Config at the next launch.
        bool acrossVolumes = !string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);
        string suffix = ".backup-" + Guid.NewGuid().ToString("N");
        string staged = acrossVolumes ? target + ".pending-" + Guid.NewGuid().ToString("N") : source;
        bool preserved = false, published = false, archived = false;
        try
        {
            if (acrossVolumes) await Task.Run(() => CopyVerified(source, staged));
            if (!IsLoaded || currentSection != "Settings") return;
            EnsureUpdatesIdle();
            if (Directory.Exists(target))
            {
                Directory.Move(target, target + suffix);
                preserved = true;
            }
            Directory.Move(staged, target);
            published = true;
            if (acrossVolumes)
            {
                Directory.Move(source, source + suffix);
                archived = true;
            }
            if (!AppConfig.SelectConfigDirectory(AppConfig.AppConfigDir, AppConfig.AppDataConfigDir).Equals(target, StringComparison.OrdinalIgnoreCase))
                throw ReadbackError();
            RequestRestart();
        }
        catch (Exception error)
        {
            try
            {
                if (archived) Directory.Move(source + suffix, source);
                if (published) Directory.Move(target, staged);
                if (preserved) Directory.Move(target + suffix, target);
            }
            catch (Exception rollback)
            {
                throw new IOException(Pick("回滚未完成，请检查配置目录。", "Rollback is incomplete. Check the configuration folders.")
                    + $"\n{source}\n{target}\n{suffix}\n{error.Message}\n{rollback.Message}", error);
            }
            throw;
        }
        finally
        {
            if (acrossVolumes && Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(Pick("无法使用链接或重解析点。", "Cannot use a link or reparse point.") + "\n" + path);
    }

    private static void CopyVerified(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string entry in Directory.EnumerateFileSystemEntries(source))
        {
            RejectLink(entry);
            string output = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                CopyVerified(entry, output);
                continue;
            }
            using var input = File.OpenRead(entry);
            using var copy = new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            input.CopyTo(copy);
            copy.Flush(true);
            input.Position = copy.Position = 0;
            if (!SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(copy))) throw ReadbackError();
        }
    }
}
