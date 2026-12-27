using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Regression;

internal static class RuleChecks
{
    internal static void Run()
    {
        // Only temporary XML/INI fixtures are created. All registry targets are unique, absent and read-only.
        string nonce = Guid.NewGuid().ToString("N");
        string detailRoot = @"HKEY_CURRENT_USER\Software\Rmemu.Regression\" + nonce;
        string scene = @"HKEY_CLASSES_ROOT\SystemFileAssociations\.Rmemu.Regression." + nonce;
        string folder = Directory.CreateTempSubdirectory("Rmemu.RuleChecks-").FullName;
        var saved = (AppConfig.WebEnhanceMenusDic, AppConfig.UserEnhanceMenusDic,
            AppConfig.WebDetailedEditDic, AppConfig.UserDetailedEditDic, AppConfig.ProgramsDir,
            AppConfig.WebGuidInfosDic, AppConfig.UserGuidInfosDic);
        int events = 0;
        void Changed(object sender, EventArgs args) => events++;
        try
        {
            AppConfig.WebEnhanceMenusDic = Path.Combine(folder, "web-enhance.xml");
            AppConfig.UserEnhanceMenusDic = Path.Combine(folder, "user-enhance.xml");
            AppConfig.WebDetailedEditDic = Path.Combine(folder, "web-detail.xml");
            AppConfig.UserDetailedEditDic = Path.Combine(folder, "user-detail.xml");
            AppConfig.ProgramsDir = Path.Combine(folder, "Programs");
            AppConfig.WebGuidInfosDic = Path.Combine(folder, "web-guid.ini");
            AppConfig.UserGuidInfosDic = Path.Combine(folder, "user-guid.ini");
            string ini = Path.Combine(folder, "settings.ini");
            File.WriteAllText(ini, "[Options]\r\nShow=1\r\n");
            File.WriteAllText(AppConfig.WebEnhanceMenusDic, $"""
                <Data><Group><Text Value="Web tools"/><RegPath>{scene}</RegPath><Shell>
                  <Item KeyName="Example"><Value><REG_SZ MUIVerb="Example"/></Value><SubKey><Command Default="fixture.exe %1"/></SubKey></Item>
                  <Item KeyName="Conflict"><SubKey><Command Default="web.exe"/></SubKey></Item>
                  <Item KeyName="..\Invalid"><Value><REG_SZ MUIVerb="Invalid key"/></Value></Item>
                  <Item KeyName="Script"><SubKey><Command><FileName><CreateFile FileName="never.cmd" Content="fixture"/></FileName></Command></SubKey></Item>
                  <Item KeyName="Hidden"><OSVersion Compare="&gt;">999.0</OSVersion></Item>
                </Shell></Group>
                <Group><RegPath>HKEY_CLASSES_ROOT\CLSID\{Guid.NewGuid():B}</RegPath><Shell>
                  <Item KeyName="ComOverride"><SubKey><Command Default="fixture.exe"/></SubKey></Item>
                </Shell></Group></Data>
                """);
            File.WriteAllText(AppConfig.UserEnhanceMenusDic, $"""
                <Data><Group><Text Value="User tools"/><RegPath>{scene}</RegPath><Shell>
                  <Item KeyName="Example"><Value><REG_SZ MUIVerb="Example"/></Value><SubKey><Command Default="fixture.exe %1"/></SubKey></Item>
                  <Item KeyName="Conflict"><SubKey><Command Default="user.exe"/></SubKey></Item>
                  <Item KeyName="Another"><Value><REG_SZ MUIVerb="Example"/></Value><SubKey><Command Default="other.exe"/></SubKey></Item>
                </Shell><ShellEx><Item><KeyName>Handler</KeyName><Text>Handler</Text><Guid>{Guid.NewGuid():D}</Guid></Item></ShellEx></Group></Data>
                """);
            File.WriteAllText(AppConfig.WebDetailedEditDic, $"""
                <Data><Group><Text Value="Web options"/><RegPath>{detailRoot}</RegPath>
                  <Item><Text Value="Web count"/><IsNumberItem/><Rule ValueName="Count" Min="-2" Max="8" Default="3"/></Item>
                  <Item><Text Value="Composite"/><Rule RegPath="\One" ValueName="First" On="1"/>
                    <Rule RegPath="\One" ValueName="Second" On="0x2"/><Rule RegPath="\Two" ValueName="Other" On="FF 00" ValueKind="REG_BINARY"/></Item>
                  <Item><Text Value="Repeated value"/><Rule ValueName="Same" On="1"/><Rule ValueName="same" On="2"/></Item>
                  <Item><Text Value="Traversal"/><Rule RegPath="\..\escape" ValueName="Key" On="1"/></Item>
                  <Item><Text Value="Invalid bounds"/><IsNumberItem/><Rule ValueName="Bad" Min="10" Max="1"/></Item>
                </Group></Data>
                """);
            File.WriteAllText(AppConfig.UserDetailedEditDic, $"""
                <Data><Group><Text Value="User options"/><RegPath>{detailRoot}</RegPath>
                  <Item><Text Value="User count"/><IsNumberItem/><Rule ValueName="Count" Min="-2" Max="8" Default="3"/></Item>
                  <Item><Text Value="Label"/><IsStringItem/><Rule ValueName="Title"/></Item>
                </Group><Group><IsIniGroup/><FilePath>{System.Security.SecurityElement.Escape(ini)}</FilePath>
                  <Item><Text Value="INI"/><Rule Section="Options" KeyName="Show" On="1" Off="0"/></Item>
                </Group></Data>
                """);

            var files = Directory.GetFiles(folder).ToDictionary(path => path, File.ReadAllBytes);
            int history = ChangeHistory.Entries.Count;
            ChangeHistory.Changed += Changed;
            Check(Absent(), "fixture was already registered");
            Refuses<OperationCanceledException>(() => RuleCatalog.Load("EnhanceMenu", new CancellationToken(true)));
            var enhancements = RuleCatalog.Load("EnhanceMenu", default);
            var example = enhancements.Single(row => row.Source.EndsWith(@"\shell\Example", StringComparison.OrdinalIgnoreCase));
            Check(example is { Action: "rule", CanToggle: true, Enabled: false, Payload: not null }
                && example.Subtitle.Contains("User tools") && example.Subtitle.Contains("fixture.exe %1"), "enhancement preview or user layer");
            Check(enhancements.Count(row => row.Title == "Example") == 2 && enhancements.All(row => row.Title != "Hidden"),
                "deduplication must preserve different targets with the same title and skip inapplicable rules");
            Check(enhancements.Single(row => row.Title == "Handler") is { CanToggle: true, Enabled: false, Action: "rule" }, "ShellEx state");
            foreach(string title in new[] { "Conflict", "Invalid key", "Script", "ComOverride" })
                Check(Limited(enhancements.Single(row => row.Title == title)), "unsafe or ambiguous enhancement " + title);

            var details = RuleCatalog.Load("DetailedEdit", default);
            var count = details.Single(row => row.Source.EndsWith("Count", StringComparison.Ordinal));
            Check(count is { Title: "User count", Action: "rule-edit", Enabled: null, CanToggle: false, Payload: not null }
                && count.SearchText.Contains("Web count"), "duplicate setting must keep the user definition and both search names");
            var info = RuleCatalog.GetEditor(count);
            Check(info is { Value: "3", Minimum: -2, Maximum: 8, DefaultValue: 3 } && info.Accepts("-2") && info.Accepts("8"), "numeric metadata");
            foreach(string input in new[] { "-3", "9", "2147483648", "1.5", "", "invalid" })
            {
                Check(!info.Accepts(input), "editor allowed invalid input " + input);
                Refuses<ArgumentOutOfRangeException>(() => RuleCatalog.Save(count, input));
            }
            var label = details.Single(row => row.Title == "Label");
            Check(label.Action == "rule-edit" && RuleCatalog.GetEditor(label).Value == "" && !RuleCatalog.Save(label, "")
                && !RuleCatalog.Save(count, "03"), "binding or unchanged edits must not create values");
            Refuses<ArgumentOutOfRangeException>(() => RuleCatalog.Save(label, "a\0b"));
            Refuses<InvalidOperationException>(() => RuleCatalog.GetEditor(count with { ReadOnlyReason = "conflict" }));
            foreach(string title in new[] { "Repeated value", "Traversal", "Invalid bounds", "INI" })
                Check(Limited(details.Single(row => row.Title == title)), "invalid or file-backed rule " + title);
            Check(details.Single(row => row.Title == "INI").Enabled == true, "read-only INI state");
            var composite = details.Single(row => row.Title == "Composite");
            Check(composite is { CanToggle: true, Enabled: false, Action: "rule" } && composite.Source.Contains("Second")
                && composite.Source.Contains("Other"), "multi-value rule must retain every target");
            var creation = RuleCatalog.PlanSettings(composite, true).Single();
            Check(creation.Before == null && detailRoot.StartsWith(creation.Path, StringComparison.OrdinalIgnoreCase),
                "sibling writes must share a single creation plan");
            var root = creation.After;
            foreach(string part in detailRoot[creation.Path.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries)) root = root.Children[part];
            Check(root.Children["One"].Values.Count == 2 && root.Children["One"].Values.Any(value => value.Name == "Second" && value.GetData() is 2)
                && root.Children["Two"].Values.Single().GetData() is byte[] bytes && bytes.SequenceEqual(new byte[] { 255, 0 }),
                "the single undo unit must retain both same-key and sibling values, including binary data");
            var ids = details.Select(row => row.Id).ToArray();
            Check(ids.SequenceEqual(RuleCatalog.Load("DetailedEdit", default).Select(row => row.Id)), "reloading renamed rows");
            Check(ids.Distinct().Count() == ids.Length, "duplicate row IDs in " + string.Join(", ", ids));
            Check(files.Count == Directory.GetFiles(folder).Length && files.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value))
                && !Directory.Exists(AppConfig.ProgramsDir), "loading created a script or changed a dictionary or INI");
            Check(Absent() && events == 0 && history == ChangeHistory.Entries.Count, "browsing or rejected edits changed registry or journal");
        }
        finally
        {
            ChangeHistory.Changed -= Changed;
            (AppConfig.WebEnhanceMenusDic, AppConfig.UserEnhanceMenusDic, AppConfig.WebDetailedEditDic,
                AppConfig.UserDetailedEditDic, AppConfig.ProgramsDir, AppConfig.WebGuidInfosDic, AppConfig.UserGuidInfosDic) = saved;
            Directory.Delete(folder, true);
        }

        bool Absent() => ChangeHistory.CaptureSnapshot(detailRoot) == null && ChangeHistory.CaptureSnapshot(scene) == null;
    }

    private static bool Limited(MenuEntry row) => !row.CanToggle && row.Action == null && row.Payload == null
        && !string.IsNullOrWhiteSpace(row.ReadOnlyReason);

    private static void Refuses<T>(Action action) where T : Exception
    {
        try { action(); }
        catch(T) { return; }
        throw new InvalidOperationException("Rule catalog expected " + typeof(T).Name);
    }

    private static void Check(bool success, string message)
    {
        if(!success) throw new InvalidOperationException("Rule catalog: " + message);
    }
}
