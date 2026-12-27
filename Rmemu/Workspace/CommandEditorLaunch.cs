using Rmemu.Methods;
using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Rmemu.Workspace;

internal sealed partial class CommandEditorSession
{
    internal static readonly string[] Verbs = ["open", "runas", "edit", "print", "find", "explore"];

    // Retain the legacy template understood by ObjectPath and the bundled XML rules. Never execute it here.
    internal static string ShellExecuteCommand(string file, string arguments, string verb, int style, string directory = null)
    {
        if(string.IsNullOrWhiteSpace(file) || !Verbs.Contains(verb, Names) || style is < 0 or > 10
            || file.Any(char.IsControl) || arguments?.Any(char.IsControl) == true || directory?.Any(char.IsControl) == true)
            throw new ArgumentException(AppString.W("SnapshotValuesBad"));
        directory ??= Path.GetDirectoryName(file);
        static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        return "mshta vbscript:createobject(\"shell.application\").shellexecute(" +
            string.Join(",", Quote(file), Quote(arguments), Quote(directory), Quote(verb), style.ToString(CultureInfo.InvariantCulture)) + ")(close)";
    }

    internal string SuggestedArguments
    {
        get
        {
            string root = StoragePath.StartsWith(CurrentUser, StringComparison.OrdinalIgnoreCase) ? StoragePath[CurrentUser.Length..]
                : StoragePath.StartsWith(Machine, StringComparison.OrdinalIgnoreCase) ? StoragePath[Machine.Length..] : "";
            if(root.StartsWith(@"Directory\shell\", StringComparison.OrdinalIgnoreCase)
                || root.StartsWith(Associations + "Directory.", StringComparison.OrdinalIgnoreCase)) return "\"%V\"";
            if(root.StartsWith(Associations, StringComparison.OrdinalIgnoreCase)
                || new[] { "*", "Folder", "AllFilesystemObjects", "Unknown", "Launcher.ImmersiveApplication", "lnkfile" }
                    .Any(name => root.StartsWith(name + @"\shell\", StringComparison.OrdinalIgnoreCase))) return "\"%1\"";
            return "";
        }
    }
}
