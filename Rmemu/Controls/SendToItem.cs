using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Controls.Interfaces;
using Rmemu.Methods;
using System;
using Microsoft.Win32;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    sealed class SendToItem : MyListItem, IChkVisibleItem, IBtnShowMenuItem, ITsiTextItem, ITsiAdministratorItem,
        ITsiIconItem, ITsiWebSearchItem, ITsiFilePathItem, ITsiDeleteItem, ITsiShortcutCommandItem
    {
        public SendToItem(string filePath)
        {
            InitializeComponents();
            this.FilePath = filePath;
        }

        private string filePath;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string FilePath
        {
            get => filePath;
            set
            {
                ShellLink replacement = string.Equals(Path.GetExtension(value), ".lnk", StringComparison.OrdinalIgnoreCase) ? new ShellLink(value) : null;
                ShellLink previous = this.ShellLink;
                filePath = value;
                this.ShellLink = replacement;
                previous?.Dispose();
                this.Text = this.ItemText;
                this.Image = this.ItemImage;
            }
        }

        public ShellLink ShellLink { get; private set; }
        private string FileExtension => Path.GetExtension(FilePath);
        private bool IsShortcut => FileExtension.ToLowerInvariant() == ".lnk";
        public string SearchText => $"{AppString.SideBar.SendTo} {Text}";
        private Image ItemImage => ItemIcon?.ToBitmap() ?? AppImage.NotFound;

        public string ItemFilePath
        {
            get
            {
                string path = null;
                if(IsShortcut) path = ShellLink.TargetPath;
                else
                {
                    using(RegistryKey root = Registry.ClassesRoot)
                    using(RegistryKey extKey = root.OpenSubKey(FileExtension))
                    {
                        string guidPath = extKey?.GetValue("")?.ToString();
                        if(!string.IsNullOrEmpty(guidPath))
                        {
                            using(RegistryKey ipsKey = root.OpenSubKey($@"{guidPath}\InProcServer32"))
                            {
                                path = ipsKey?.GetValue("")?.ToString();
                            }
                        }
                    }
                }
                if(!File.Exists(path) && !Directory.Exists(path)) path = FilePath;
                return path;
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ItemVisible
        {
            get => (File.GetAttributes(FilePath) & FileAttributes.Hidden) != FileAttributes.Hidden;
            set
            {
                FileAttributes attributes = File.GetAttributes(FilePath);
                if(value) attributes &= ~FileAttributes.Hidden;
                else attributes |= FileAttributes.Hidden;
                File.SetAttributes(FilePath, attributes);
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string ItemText
        {
            get
            {
                string name = DesktopIni.GetLocalizedFileNames(FilePath, true);
                if(name == string.Empty) name = Path.GetFileNameWithoutExtension(FilePath);
                if(name == string.Empty) name = FileExtension;
                return name;
            }
            set
            {
                DesktopIni.SetLocalizedFileNames(FilePath, value);
                ContextGuard.NoteOwnFiles(Path.GetDirectoryName(FilePath)); // 自己在 Rmemu 里改文件名，同步进守护基线
                this.Text = ResourceString.GetDirectString(value);
                ExplorerRestarter.Show();
            }
        }

        public Icon ItemIcon
        {
            get
            {
                Icon icon = ResourceIcon.GetIcon(IconLocation, out string iconPath, out int iconIndex);
                IconPath = iconPath; IconIndex = iconIndex;
                if(icon != null) return icon;
                if(IsShortcut)
                {
                    string path = ItemFilePath;
                    if(File.Exists(path)) icon = ResourceIcon.GetExtensionIcon(path);
                    else if(Directory.Exists(path)) icon = ResourceIcon.GetFolderIcon(path);
                }
                if(icon == null) icon = ResourceIcon.GetExtensionIcon(FileExtension);
                return icon;
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string IconLocation
        {
            get
            {
                string location = null;
                if(IsShortcut)
                {
                    ShellLink.ICONLOCATION iconLocation = ShellLink.IconLocation;
                    string iconPath = iconLocation.IconPath;
                    int iconIndex = iconLocation.IconIndex;
                    if(string.IsNullOrEmpty(iconPath)) iconPath = ShellLink.TargetPath;
                    location = $@"{iconPath},{iconIndex}";
                }
                else
                {
                    using(RegistryKey root = Registry.ClassesRoot)
                    using(RegistryKey extensionKey = root.OpenSubKey(FileExtension))
                    {
                        string guidPath = extensionKey?.GetValue("")?.ToString();
                        if(!string.IsNullOrEmpty(guidPath))
                        {
                            using(RegistryKey guidKey = root.OpenSubKey($@"{guidPath}\DefaultIcon"))
                            {
                                location = guidKey?.GetValue("")?.ToString();
                            }
                        }
                    }
                }
                return location;
            }
            set
            {
                if(IsShortcut)
                {
                    ShellLink.IconLocation = new ShellLink.ICONLOCATION
                    {
                        IconPath = this.IconPath,
                        IconIndex = this.IconIndex
                    };
                    ShellLink.Save();
                    ContextGuard.NoteOwnFiles(Path.GetDirectoryName(FilePath));
                }
                else
                {
                    using(RegistryKey root = Registry.ClassesRoot)
                    using(RegistryKey extensionKey = root.OpenSubKey(FileExtension))
                    {
                        string guidPath = extensionKey?.GetValue("")?.ToString();
                        if(!string.IsNullOrEmpty(guidPath))
                        {
                            string regPath = $@"{root.Name}\{guidPath}\DefaultIcon";
                            RegTrustedInstaller.TakeRegTreeOwnerShip(regPath);
                            RegistryEx.SetValue(regPath, "", value);
                            ExplorerRestarter.Show();
                        }
                    }
                }
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string IconPath { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int IconIndex { get; set; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public VisibleCheckBox ChkVisible { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public MenuButton BtnShowMenu { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public ChangeTextMenuItem TsiChangeText { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public ChangeIconMenuItem TsiChangeIcon { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public WebSearchMenuItem TsiSearch { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public FilePropertiesMenuItem TsiFileProperties { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public FileLocationMenuItem TsiFileLocation { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public DeleteMeMenuItem TsiDeleteMe { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public ShortcutCommandMenuItem TsiChangeCommand { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public RunAsAdministratorItem TsiAdministrator { get; set; }

        readonly ToolStripMenuItem TsiDetails = new ToolStripMenuItem(AppString.Menu.Details);

        private void InitializeComponents()
        {
            BtnShowMenu = new MenuButton(this);
            ChkVisible = new VisibleCheckBox(this);
            TsiChangeText = new ChangeTextMenuItem(this);
            TsiChangeIcon = new ChangeIconMenuItem(this);
            TsiChangeCommand = new ShortcutCommandMenuItem(this);
            TsiAdministrator = new RunAsAdministratorItem(this);
            TsiSearch = new WebSearchMenuItem(this);
            TsiFileLocation = new FileLocationMenuItem(this);
            TsiFileProperties = new FilePropertiesMenuItem(this);
            TsiDeleteMe = new DeleteMeMenuItem(this);

            TsiChangeCommand.Click += (sender, e) =>
            {
                if(TsiChangeCommand.ChangeCommand(ShellLink))
                {
                    Image = this.ItemImage;
                    ContextGuard.NoteOwnFiles(Path.GetDirectoryName(FilePath));
                }
            };
        }

        protected override void BuildContextMenu()
        {
            ContextMenuStrip.Items.AddRange(new ToolStripItem[] { TsiChangeText, new ToolStripSeparator(),
                TsiChangeIcon, new ToolStripSeparator(), TsiAdministrator, new ToolStripSeparator(),
                TsiDetails, new ToolStripSeparator(), TsiDeleteMe });

            TsiDetails.DropDownItems.AddRange(new ToolStripItem[] { TsiSearch, new ToolStripSeparator(),
                TsiChangeCommand, TsiFileProperties, TsiFileLocation });

            ContextMenuStrip.Opening += (sender, e) => TsiChangeCommand.Visible = IsShortcut;
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing) { ShellLink?.Dispose(); ShellLink = null; }
            base.Dispose(disposing);
        }

        public void DeleteMe()
        {
            File.Delete(this.FilePath);
            DesktopIni.DeleteLocalizedFileNames(FilePath);
            ContextGuard.NoteOwnFiles(Path.GetDirectoryName(FilePath));
        }
    }
}