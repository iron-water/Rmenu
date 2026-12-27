using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static partial class ShortcutEditor
{
    private static ComboBox GroupChoice(string[] groups, string selected)
    {
        string caption = Pick("目标分组", "Destination group");
        int index = Array.FindIndex(groups, item => Names.Equals(item, selected));
        var combo = new ComboBox
        {
            Header = caption, ItemsSource = groups, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = index < 0 && groups.Length > 0 ? 0 : index
        };
        AutomationProperties.SetName(combo, caption);
        return combo;
    }

    private static Task<ShortcutMenuPlan> ChangeGroupAsync(XamlRoot root, Inventory source, MenuEntry row, ShortcutInfo info)
    {
        var groups = GroupChoice(source.Groups.Where(name => !Names.Equals(name, info.Group)).ToArray(), null);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Detail(row.Title + "\n" + row.Source));
        panel.Children.Add(groups);
        return ReviewAsync(root, Pick("移动到其他分组", "Move to another group"), Pick("移动", "Move"), panel, () =>
        {
            string group = groups.SelectedItem as string;
            if(group == null) throw new InvalidOperationException(Pick("请选择目标分组。", "Choose a destination group."));
            return () => ShortcutMenu.PreviewChangeGroup(row, group);
        });
    }

    private static Task<ShortcutMenuPlan> NameAsync(XamlRoot root, MenuEntry row, ShortcutInfo info)
    {
        bool create = row == null;
        string heading = create ? Pick("新建 Win + X 分组", "New Win + X group") : Pick("重命名", "Rename");
        var field = Field(create || info.IsGroup ? Pick("分组名称", "Group name") : Pick("显示名称", "Display name"), info?.Name);
        field.MaxLength = 255;
        var panel = new StackPanel { Spacing = 10 };
        if(create) field.PlaceholderText = "Group4";
        else panel.Children.Add(Detail(row.Source));
        panel.Children.Add(field);
        return ReviewAsync(root, heading, create ? Pick("新建", "Create") : Pick("重命名", "Rename"), panel, () =>
        {
            string name = field.Text;
            ValidateName(name);
            if(!create && name == info.Name) throw NoChange();
            return () => create ? ShortcutMenu.PreviewCreateGroup(name) : ShortcutMenu.PreviewRename(row, name);
        });
    }

    private static void ValidateName(string name)
    {
        if(string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Any(char.IsControl) || name.Length > 255)
            throw new ArgumentException(Pick("请输入名称，最多 255 个字符，首尾不能有空格。", "Enter a name of up to 255 characters with no leading or trailing spaces."));
    }

    private static InvalidOperationException NoChange() => new(Pick("没有需要保存的修改。", "There are no changes to save."));

    private static Task<ShortcutMenuPlan> LinkAsync(XamlRoot root, Inventory source, MenuEntry row, ShortcutFields fields, string group)
    {
        bool create = row == null;
        bool checking = WindowDialog.InspectAndDismiss != null;
        string title = create ? Pick("添加快捷方式", "Add shortcut") : Pick("编辑快捷方式", "Edit shortcut");
        var panel = new StackPanel { Spacing = 10 };
        ComboBox groups = null;
        if(create && source.WinX)
        {
            groups = GroupChoice(source.Groups, group);
            panel.Children.Add(groups);
        }
        if(!create) panel.Children.Add(Detail(row.Source));
        var name = Field(Pick("显示名称", "Display name"), fields?.Name);
        name.MaxLength = 255;
        var target = Field(Pick("目标路径", "Target path"), fields?.TargetPath);
        var arguments = Field(Pick("参数（可选）", "Arguments (optional)"), fields?.Arguments);
        var working = Field(Pick("起始目录", "Start in"), fields?.WorkingDirectory);
        var icon = Field(Pick("图标路径", "Icon path"), fields?.IconPath);
        var index = Field(Pick("图标索引", "Icon index"), (fields?.IconIndex ?? 0).ToString(CultureInfo.InvariantCulture));
        var admin = new CheckBox
        {
            Content = new TextBlock { Text = Pick("以管理员身份运行", "Run as administrator"), TextWrapping = TextWrapping.Wrap },
            IsChecked = fields?.RunAsAdministrator == true
        };
        panel.Children.Add(name);
        panel.Children.Add(target);
        var file = Command(Pick("选择文件…", "Choose file…"));
        var folder = Command(Pick("选择文件夹…", "Choose folder…"));
        var pickerError = Detail("");
        pickerError.Visibility = Visibility.Collapsed;
        var pickWorking = Command(Pick("选择起始目录…", "Choose start folder…"));
        var pickIcon = Command(Pick("选择图标文件…", "Choose icon file…"));
        file.IsEnabled = folder.IsEnabled = pickWorking.IsEnabled = pickIcon.IsEnabled = !checking;
        file.Click += async (_, _) => await BrowseAsync(target, false);
        folder.Click += async (_, _) => await BrowseAsync(target, true);
        pickWorking.Click += async (_, _) => await BrowseAsync(working, true);
        pickIcon.Click += async (_, _) => await BrowseAsync(icon, false);
        panel.Children.Add(Pair(file, folder));
        panel.Children.Add(arguments);
        panel.Children.Add(admin);
        var advanced = new StackPanel { Spacing = 8 };
        advanced.Children.Add(working);
        advanced.Children.Add(pickWorking);
        advanced.Children.Add(icon);
        advanced.Children.Add(pickIcon);
        advanced.Children.Add(index);
        panel.Children.Add(new Expander
        {
            Header = Pick("起始目录和图标", "Start in and icon"), Content = advanced,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        });
        panel.Children.Add(pickerError);
        var hint = Detail(Pick("只选择可信的本机目标。保存时不会启动它。", "Choose a trusted local target. Saving does not launch it."));
        panel.Children.Add(hint);
        if(create)
        {
            string normal = hint.Text;
            target.TextChanged += (_, _) => hint.Text = Names.Equals(Path.GetExtension(target.Text), ".lnk")
                ? Pick("将导入现有快捷方式。空白选项会沿用源设置，请在预览中核对参数和管理员权限。",
                    "Importing an existing shortcut keeps its settings for blank fields. Review arguments and administrator privileges before saving.")
                : normal;
        }
        return ReviewAsync(root, title, create ? Pick("添加", "Add") : Pick("保存", "Save"), panel, () =>
        {
            ValidateName(name.Text);
            string destination = groups?.SelectedItem as string;
            if(groups != null && destination == null) throw new InvalidOperationException(Pick("请选择分组。", "Choose a group."));
            if(string.IsNullOrWhiteSpace(target.Text)) throw new ArgumentException(Pick("请输入目标路径。", "Enter the target path."));
            if(!int.TryParse(index.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                throw new ArgumentException(Pick("图标索引必须是整数。", "The icon index must be an integer."));
            var input = new ShortcutFields(name.Text, target.Text, arguments.Text, working.Text, icon.Text, value, admin.IsChecked == true);
            if(!create && fields == input) throw NoChange();
            return () => create ? ShortcutMenu.PreviewCreate(source.Scene, destination, input) : ShortcutMenu.PreviewEdit(row, input);
        });

        async Task BrowseAsync(TextBox field, bool directory)
        {
            if(checking || !file.IsEnabled || !panel.IsLoaded) return;
            file.IsEnabled = folder.IsEnabled = pickWorking.IsEnabled = pickIcon.IsEnabled = false;
            pickerError.Visibility = Visibility.Collapsed;
            try
            {
                string path = await PickPathAsync(root, directory, field == icon);
                if(string.IsNullOrEmpty(path) || !panel.IsLoaded) return;
                if(field == target)
                {
                    if(string.IsNullOrWhiteSpace(name.Text)) name.Text = directory ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
                    if(create && (string.IsNullOrEmpty(working.Text) || Names.Equals(working.Text, Path.GetDirectoryName(target.Text))))
                        working.Text = Names.Equals(Path.GetExtension(path), ".lnk") ? "" : Path.GetDirectoryName(path) ?? "";
                }
                else if(field == icon && !Names.Equals(icon.Text, path)) index.Text = "0";
                field.Text = path;
            }
            catch(Exception ex)
            {
                pickerError.Text = ex.Message;
                pickerError.Visibility = Visibility.Visible;
                pickerError.StartBringIntoView();
            }
            finally { file.IsEnabled = folder.IsEnabled = pickWorking.IsEnabled = pickIcon.IsEnabled = true; }
        }
    }

    // Read controls only on the owning dispatcher. Retain the form and user input if preview fails or is declined.
    private static async Task<ShortcutMenuPlan> ReviewAsync(XamlRoot root, string title, string action,
        StackPanel form, Func<Func<ShortcutMenuPlan>> capture)
    {
        bool checking = WindowDialog.InspectAndDismiss != null;
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        form.Children.Add(error);
        var host = new ContentControl { Content = form, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsEnabled = !checking };
        var dialog = Dialog(root, title, host, Pick("预览更改", "Review changes"));
        dialog.DefaultButton = ContentDialogButton.Primary;
        ShortcutMenuPlan proposal = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if(checking || !host.IsEnabled) { args.Cancel = true; return; }
            var deferral = args.GetDeferral();
            try
            {
                error.IsOpen = false;
                host.IsEnabled = false;
                var prepare = capture();
                proposal = await Task.Run(prepare);
            }
            catch(Exception ex)
            {
                args.Cancel = true;
                error.Message = ex.Message;
                error.IsOpen = true;
                error.StartBringIntoView();
            }
            finally
            {
                host.IsEnabled = true;
                deferral.Complete();
            }
        };
        while(await dialog.ShowInWindowAsync() == ContentDialogResult.Primary && !checking && proposal != null)
        {
            if(await ConfirmAsync(root, action, proposal.Preview)) return proposal;
            proposal = null;
        }
        return null;
    }
}
