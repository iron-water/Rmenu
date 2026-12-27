using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace Rmemu.Regression;

internal static class ApplicationRegistrationChecks
{
    private const string App = @"Software\Classes\Applications\Test viewer.exe";
    private const string IE = @"Software\Microsoft\Internet Explorer\MenuExt\Test page";
    private const string DisabledIE = @"Software\Microsoft\Internet Explorer\-MenuExt\Test page";

    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException("Application registration: " + message);
    }

    private static void Refused(Action attempt)
    {
        int count = ChangeHistory.Entries.Count;
        try { attempt(); }
        catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException
            or Win32Exception or BadImageFormatException)
        {
            Check(ChangeHistory.Entries.Count == count, "refusal added a history entry");
            return;
        }
        throw new InvalidOperationException("Accepted an invalid or stale registration");
    }

    private static bool Missing(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        return key == null;
    }

    internal static void Run()
    {
        Guid fixture = Guid.NewGuid();
        string relative = $@"Software\Rmemu.Regression\{fixture:N}";
        string folder = Path.Combine(Path.GetTempPath(), $"Rmemu.ApplicationRegistration.{fixture:N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(relative);
            string exe = Path.Combine(folder, "Test viewer.exe");
            string html = Path.Combine(folder, "Local page.html");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Rmemu.Regression.exe"), exe);
            File.WriteAllText(html, "<p>Test</p>");
            ApplicationRegistration Prepare(string scene, string title, string file)
                => ApplicationRegistration.ForRegression(fixture, scene, title, file);
            ApplicationRegistration AppPlan() => Prepare("OpenWith", "Test viewer", exe);
            ApplicationRegistration IEPlan() => Prepare("IE", "Test page", html);

            int initial = ChangeHistory.Entries.Count;
            var cancelled = AppPlan();
            Check(!cancelled.Commit(false) && !IEPlan().Commit(false), "cancel reported a change");
            Refused(() => cancelled.Commit(true));
            Check(root.SubKeyCount == 0 && ChangeHistory.Entries.Count == initial, "preview or cancel wrote data");

            foreach(string title in new[] { "", " ", "..", "two\\keys", "two/keys", "name\0extra", "\r\nline", "wrong.",
                "@indirect", "x\u202ey", "%1", "\"quoted\"", new string('x', 81) })
                Refused(() => Prepare("IE", title, html));
            Refused(() => Prepare("Other", "Name", exe));
            Refused(() => Prepare("OpenWith", "Name", html));
            Refused(() => Prepare("IE", "Name", exe));
            foreach(string file in new[] { "viewer.exe", "\"" + exe + "\"", exe + "\" /argument \"other.exe", exe + ":stream.exe",
                @"\\invalid\share\viewer.exe", @"\\?\C:\viewer.exe", @"C:\folder\..\x.exe", @"C:\%1\x.exe", @"C:\A&B.exe", @"C:\a\NUL.exe" })
                Refused(() => Prepare("OpenWith", "Name", file));
            foreach(string file in new[] { "https://example.invalid/page.html", "javascript:void(0)", "file:///C:/page.html",
                html + "#fragment", html + " --extra", html + "\nother.html" }) Refused(() => Prepare("IE", "Name", file));
            string fake = Path.Combine(folder, "fake.exe");
            File.Copy(html, fake);
            Refused(() => Prepare("OpenWith", "Name", fake));
            string shell = Path.Combine(folder, "cmd.exe");
            File.Copy(exe, shell);
            Refused(() => Prepare("OpenWith", "Name", shell));
            Check(root.SubKeyCount == 0, "invalid input created keys");

            var app = AppPlan();
            Check(app.Value == $"\"{exe}\" \"%1\"" && app.StoragePath == root.Name + @"\User\" + App, "quoted open command");
            Check(app.Commit(true), "application registration failed");
            Refused(() => app.Commit(true));
            using(var application = root.OpenSubKey(@"User\" + App))
            using(var command = application?.OpenSubKey(@"shell\open\command"))
            {
                Check(application?.GetValue("FriendlyAppName") is "Test viewer" && application.ValueCount == 1,
                    "unexpected application values");
                Check(command?.GetValue("") as string == app.Value && command.GetValueKind("") == RegistryValueKind.String
                    && command.ValueCount == 1, "unexpected command or type");
            }
            Refused(() => AppPlan());
            CheckJournal(root, initial + 1, app.StoragePath);
            Check(ChangeHistory.TryUndoLast(out string undoError), undoError);
            Check(root.SubKeyCount == 0, "application undo left ancestors");

            var page = IEPlan();
            Check(page.Value == html && page.StoragePath == root.Name + @"\User\" + IE, "IE must use the literal local HTML path");
            Check(page.Commit(true), "IE registration failed");
            using(var registration = root.OpenSubKey(@"User\" + IE))
                Check(registration?.GetValue("") as string == html && registration.GetValueKind("") == RegistryValueKind.String
                    && registration.ValueCount == 1 && registration.SubKeyCount == 0, "unexpected IE registration");
            CheckJournal(root, initial + 2, page.StoragePath);
            Refused(() => IEPlan());
            Check(ChangeHistory.TryUndoLast(out undoError), undoError);
            Check(root.SubKeyCount == 0, "IE undo left ancestors");

            var staleFile = IEPlan();
            DateTime modified = File.GetLastWriteTimeUtc(html);
            File.WriteAllText(html, "<p>Edit</p>");
            File.SetLastWriteTimeUtc(html, modified);
            Refused(() => staleFile.Commit(true));
            var missingFile = AppPlan();
            File.Delete(exe);
            Refused(() => missingFile.Commit(true));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Rmemu.Regression.exe"), exe);
            Check(root.SubKeyCount == 0, "changed file created registry data");

            var staleParent = IEPlan();
            using(var parent = root.CreateSubKey(@"User\Software\Microsoft\Internet Explorer")) parent.SetValue("Existing", 7);
            Refused(() => staleParent.Commit(true));
            foreach(string conflict in new[] { @"Machine\" + App, @"User\" + App, @"Machine\" + IE,
                @"User\" + DisabledIE, @"Machine\" + DisabledIE, @"User\" + IE })
            {
                bool program = conflict.EndsWith(App, StringComparison.Ordinal);
                var plan = program ? AppPlan() : IEPlan();
                using(var other = root.CreateSubKey(conflict)) other.SetValue("External", 9);
                Refused(() => plan.Commit(true));
                Refused(() => { if(program) AppPlan(); else IEPlan(); });
                using(var other = root.OpenSubKey(conflict))
                    Check(other?.GetValue("External") is 9 && other.ValueCount == 1 && other.SubKeyCount == 0, "overwrote existing data");
                root.DeleteSubKeyTree(conflict);
            }
            Check(Missing(root, @"User\" + App) && Missing(root, @"User\" + IE), "a conflict left a user registration");
            Check(IEPlan().Commit(true), "IE creation with an existing parent");
            Check(ChangeHistory.TryUndoLast(out undoError), undoError);
            using var original = root.OpenSubKey(@"User\Software\Microsoft\Internet Explorer");
            Check(original?.GetValue("Existing") is 7 && Missing(root, @"User\" + IE), "undo removed an existing parent");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(relative, false); }
            finally { Directory.Delete(folder, true); }
        }
    }

    private static void CheckJournal(RegistryKey root, int expected, string path)
    {
        var entry = ChangeHistory.Entries.Last();
        Check(ChangeHistory.Entries.Count == expected && entry.CanUndo && entry.Target == path, "expected one undoable operation");
        Check(entry.RegistryChanges.Count(c => c.After != null) == 1
            && entry.RegistryChanges.All(c => c.Before == null && c.Path.StartsWith(root.Name + "\\", StringComparison.OrdinalIgnoreCase)),
            "unexpected journal scope");
    }
}
