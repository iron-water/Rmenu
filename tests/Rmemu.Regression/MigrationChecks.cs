using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rmemu.Regression;

internal static class MigrationChecks
{
    private static void Check(bool condition, string name)
    {
        if(!condition) throw new InvalidOperationException("Migration check: " + name);
        Console.WriteLine("PASS " + name);
    }

    internal static void Run()
    {
        RecipientChanges();
        DictionaryUpdates();
    }

    private static void RecipientChanges()
    {
        Guid id = Guid.NewGuid();
        string root = $@"Software\Rmemu.Regression.Recipient.{id:N}";
        string type = $@"CLSID\{Guid.NewGuid():B}";
        string icon = Environment.ProcessPath + ",0";
        using(var existing = Registry.CurrentUser.OpenSubKey(root)) Check(existing == null, "recipient fixture is unique");
        try
        {
            using var fixture = Registry.CurrentUser.CreateSubKey(root);
            using var ext = fixture.CreateSubKey(@"User\.DeskLink");
            using var target = fixture.CreateSubKey($@"User\{type}\DefaultIcon");
            const string original = @"%SystemRoot%\System32\shell32.dll,-17";
            target.SetValue("", original, RegistryValueKind.ExpandString);
            target.SetValue("Keep", 27);
            ext.SetValue("", type);
            var preview = RecipientIcon.InspectFixture(".DeskLink", id);
            Check(preview.Storage == target.Name && preview.Location == original, "icon preview binds an exact existing recipient class");
            ext.SetValue("", @"Other\DefaultIcon");
            bool refused = false;
            try { preview.Apply(icon); } catch(IOException) { refused = true; }
            Check(refused && target.GetValue("Keep") is 27, "stale recipient class cannot redirect an edit");
            ext.SetValue("", type);
            Check(preview.Apply(icon) && target.GetValue("") as string == icon && target.GetValue("Keep") is 27, "recipient icon readback preserves unrelated values");
            Check(ChangeHistory.TryUndoLast(out _) && target.GetValueKind("") == RegistryValueKind.ExpandString
                && target.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string == original, "recipient undo restores unexpanded type and value");
            using var shadow = fixture.CreateSubKey($@"Machine\{type}\DefaultIcon");
            refused = false;
            try { RecipientIcon.InspectFixture(".DeskLink", id); } catch(IOException) { refused = true; }
            Check(refused, "conflicting icon stores are read-only");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
    }

    private static void DictionaryUpdates()
    {
        // Run last in the temporary profile. No remote request or production dictionary is involved.
        Guid id = Guid.NewGuid();
        string user = AppConfig.UserGuidInfosDic;
        string language = Path.Combine(AppConfig.LangsDir, "en-US.ini");
        string web = $"[{id:D}]\r\nResText=Stock resource\r\nText=Stock\r\n";
        string own = $"[{id:D}]\r\nText=My title\r\nIcon={Environment.ProcessPath},0\r\n";
        string goodLanguage = "[General]\r\nLanguage=English\r\n";
        File.WriteAllText(language, goodLanguage);
        File.WriteAllText(user, own);
        File.WriteAllText(AppConfig.WebGuidInfosDic, web);
        ShellLabels.Invalidate();
        var labels = new ShellLabels((_, exception) => throw exception);
        Check(labels.Handler(id, null) == "My title" && labels.HandlerIcon(id, "fallback") == Environment.ProcessPath + ",0",
            "user caption and icon override built-in resource labels");
        var previous = AppConfig.LastCheckUpdateTime;
        bool broken = true;
        Task<string> Download(string url) => Task.FromResult(Path.GetFileName(url) switch
        {
            AppConfig.GUIDINFOSDICINI => web,
            AppConfig.UWPMODEITEMSDICXML => "<Scene />",
            AppConfig.DETAILEDEDITDICXML when broken => "<Wrong />",
            "en-US.ini" when broken => "[General]\r\nOther=No language\r\n",
            var name when name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || Uri.UnescapeDataString(name) == "ar-DZ عربية" => goodLanguage,
            _ => "<Data />"
        });
        string error = Updater.UpdateFilesAsync(Download).GetAwaiter().GetResult();
        Check(error != null && error.Contains("en-US.ini") && error.Contains(AppConfig.DETAILEDEDITDICXML)
            && previous == AppConfig.LastCheckUpdateTime && File.ReadAllText(language) == goodLanguage && !Updater.IsUpdating,
            "partial update reports both failures without replacing a rejected language or postponing a retry");
        broken = false;
        Check(Updater.UpdateFilesAsync(Download).GetAwaiter().GetResult() == null && AppConfig.LastCheckUpdateTime.Date == DateTime.Today
            && File.ReadAllText(user) == own, "verified offline updates keep the separate personal dictionary");
    }
}
