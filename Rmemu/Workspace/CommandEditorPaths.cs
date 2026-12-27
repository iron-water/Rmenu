using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Rmemu.Workspace;

internal sealed partial class CommandEditorSession
{
    // Keep creation limited to unambiguous static menu roots. In particular, never accept an arbitrary registry path,
    // a shared CommandStore entry or a CLSID override supplied through a custom scene.
    private const string Associations = @"SystemFileAssociations\";
    private static readonly Dictionary<string, string> Scenes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["File"] = "*", ["Folder"] = "Folder", ["Directory"] = "Directory", ["Background"] = @"Directory\Background",
        ["Desktop"] = "DesktopBackground", ["Drive"] = "Drive", ["AllObjects"] = "AllFilesystemObjects",
        ["Computer"] = @"CLSID\{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
        ["RecycleBin"] = @"CLSID\{645FF040-5081-101B-9F08-00AA002F954E}",
        ["Library"] = "LibraryFolder", ["UwpLnk"] = "Launcher.ImmersiveApplication", ["UnknownType"] = "Unknown",
        ["ExeFile"] = Associations + ".exe"
    };
    private static readonly string[] Perceived = { "Text", "Document", "Image", "Video", "Audio", "Compressed", "System", "Application" };
    private static readonly string[] Directories = { "Directory.Document", "Directory.Image", "Directory.Video", "Directory.Audio" };

    internal static bool CanCreate(string scene, string argument)
    {
        string root = SceneRoot(scene, argument);
        if(root == null) return false;
        if(!IsNamespaceRoot(root)) return true;
        try { CheckNamespaceParent(root); return true; }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return false; }
    }

    private static bool IsNamespaceRoot(string root) => Names.Equals(root, Scenes["Computer"]) || Names.Equals(root, Scenes["RecycleBin"]);

    private static bool IsNamespaceVerb(string relative) => IsNamespaceRoot(RegistryEx.GetParentPath(RegistryEx.GetParentPath(relative)));

    // Never create a per-user CLSID override for a system namespace object. Only append to an existing user shell.
    private static void CheckNamespaceParent(string root)
    {
        if(IsNamespaceRoot(root)) CheckAccess(CurrentUser + root + @"\shell");
    }

    private static string KnownCustomRoot(string arg)
    {
        if(string.IsNullOrWhiteSpace(arg)) return null;
        string path = arg.Trim().TrimEnd('\\');
        foreach(string prefix in new[] { @"HKCR\", @"HKEY_CLASSES_ROOT\", @"HKCU\Software\Classes\", CurrentUser })
        {
            if(!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string root = path[prefix.Length..];
            // Map the input back to a fixed scene constant. Arbitrary paths and all machine paths are read-only.
            return Scenes.Values.FirstOrDefault(known => !IsNamespaceRoot(known) && Names.Equals(root, known));
        }
        return null;
    }

    private static string SceneRoot(string scene, string argument)
    {
        if(string.IsNullOrEmpty(scene)) return null;
        if(Scenes.TryGetValue(scene, out string root)) return root;
        if(Names.Equals(scene, "CustomRegPath")) return KnownCustomRoot(argument);
        if(Names.Equals(scene, "LnkFile")) return LinkRoot();
        string type = argument?.Trim();
        if(!DictionarySafety.IsSafeKeyName(type) || type.Length > 255) return null;
        if(Names.Equals(scene, "CustomExtension"))
        {
            if(!type.StartsWith('.')) type = "." + type;
            if(Names.Equals(type, ".lnk")) return LinkRoot();
            return IsExtension(type) ? Associations + type : null;
        }
        if(Names.Equals(scene, "PerceivedType") && Perceived.Contains(type, Names)) return Associations + type;
        if(Names.Equals(scene, "DirectoryType"))
        {
            if(!type.StartsWith("Directory.", StringComparison.OrdinalIgnoreCase)) type = "Directory." + type;
            if(Directories.Contains(type, Names)) return Associations + type;
        }
        return null;
    }

    // The catalog follows the active .lnk association. Never write through an unknown or redirected ProgID.
    private static string LinkRoot()
    {
        try { return Names.Equals(FileExtension.GetOpenMode(".lnk"), "lnkfile") ? "lnkfile" : null; }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return null; }
    }

    private static bool IsExtension(string type) => type.Length is > 1 and <= 255 && type.StartsWith('.') && !type.EndsWith('.')
        && !type.Contains("..") && type.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

    internal static bool IsSupportedVerb(string relative)
    {
        string verb = RegistryEx.GetKeyName(relative);
        if(!DictionarySafety.IsSafeKeyName(verb) || verb.Trim() != verb || verb.Any(char.IsControl) || Reserved.Contains(verb)
            || verb.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase) || verb.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
            || Guid.TryParse(verb, out _) || !relative.Contains('\\')) return false;
        string parent = RegistryEx.GetParentPath(relative);
        if(!parent.EndsWith(@"\shell", StringComparison.OrdinalIgnoreCase)) return false;
        string root = RegistryEx.GetParentPath(parent);
        if(IsNamespaceRoot(root)) return verb.StartsWith("Rmemu.", StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(verb[6..], "N", out _);
        if(Scenes.Values.Contains(root, Names) || Names.Equals(root, "lnkfile") || Names.Equals(root, "UserLibraryFolder")
            || Names.Equals(root, @"LibraryFolder\Background")) return true;
        if(!root.StartsWith(Associations, StringComparison.OrdinalIgnoreCase)) return false;
        string type = root[Associations.Length..];
        return IsExtension(type) || Perceived.Contains(type, Names) || Directories.Contains(type, Names);
    }
}
