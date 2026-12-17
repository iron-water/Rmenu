using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    /// <summary>字典查看页：自绘 Fluent 标签条替代 Win32 TabControl。</summary>
    sealed class DictionariesBox : Panel
    {
        private readonly FluentButton[] tabs = new FluentButton[6];
        private readonly Panel[] pages = new Panel[6];
        private int selectedIndex = -1;

        public DictionariesBox()
        {
            this.SuspendLayout();
            this.Dock = DockStyle.Fill;
            this.Font = FluentTheme.BodyFont;
            this.BackColor = FluentTheme.Background;
            cms.Items.AddRange(items);
            var tabStrip = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, Height = 44.DpiZoom(), WrapContents = false,
                Padding = new Padding(0, 4, 0, 0).DpiZoom(), Margin = Padding.Empty,
                BackColor = FluentTheme.Background, Name = "DictionaryTabs"
            };
            string[] titles =
            {
                AppString.Other.DictionaryDescription,
                AppString.SideBar.AppLanguage,
                AppString.Other.GuidInfosDictionary,
                AppString.SideBar.DetailedEdit,
                AppString.SideBar.EnhanceMenu,
                AppString.Other.UwpMode
            };
            for(int i = 0; i < 6; i++)
            {
                int index = i;
                var tab = new FluentButton
                {
                    Text = titles[i], Quiet = true, Height = 32.DpiZoom(), Width = 0,
                    Font = FluentTheme.BodyFont, Margin = new Padding(0, 0, 6.DpiZoom(), 0).DpiZoom(), TabStop = true
                };
                tab.Width = tab.FitWidth(88.DpiZoom());
                tab.Click += (sender, e) => SelectedIndex = index;
                tabs[i] = tab;
                tabStrip.Controls.Add(tab);
                pages[i] = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = FluentTheme.Surface };
                boxs[i] = new ReadOnlyRichTextBox { Parent = pages[i] };
                if(i > 0) boxs[i].ContextMenuStrip = cms;
            }
            items[0].Click += (sender, e) => ExternalProgram.OpenNotepadWithText(GetInitialText());
            items[2].Click += (sender, e) => SaveFile();
            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                WrapContents = false,
                Padding = new Padding(6.DpiZoom()),
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = FluentTheme.Surface
            };
            actions.Controls.Add(btnOpenDir);
            pages[0].Controls.Add(actions);
            ToolTipBox.SetToolTip(btnOpenDir, AppString.Menu.FileLocation);
            btnOpenDir.MouseDown += (sender, e) => ExternalProgram.OpenDirectory(AppConfig.DicsDir);
            var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0).DpiZoom(), BackColor = FluentTheme.Background };
            for(int i = pages.Length - 1; i >= 0; i--) host.Controls.Add(pages[i]);
            this.Controls.Add(host);
            this.Controls.Add(tabStrip);
            this.VisibleChanged += (sender, e) => this.SetEnabled(this.Visible);
            this.SelectedIndex = 0;
            this.ResumeLayout();
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int SelectedIndex
        {
            get => selectedIndex;
            set
            {
                if(value < -6 || value >= 6) throw new ArgumentOutOfRangeException(nameof(value));
                if(selectedIndex == value) return;
                selectedIndex = value;
                for(int i = 0; i < tabs.Length; i++)
                {
                    tabs[i].Selected = i == value;
                    tabs[i].Invalidate();
                    pages[i].Visible = i == value;
                }
                if(value >= 0) LoadText();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public event EventHandler SelectedIndexChanged;

        readonly ReadOnlyRichTextBox[] boxs = new ReadOnlyRichTextBox[6];
        readonly PictureButton btnOpenDir = new PictureButton(AppImage.Open)
        {
            Margin = System.Windows.Forms.Padding.Empty
        };
        readonly ContextMenuStrip cms = new FluentMenu();
        readonly ToolStripItem[] items =
        {
            new ToolStripMenuItem(AppString.Menu.Edit),
            new ToolStripSeparator(),
            new ToolStripMenuItem(AppString.Menu.Save)
        };

        private void SaveFile()
        {
            using(SaveFileDialog dlg = new SaveFileDialog())
            {
                string dirPath = AppConfig.UserDicsDir;
                switch(SelectedIndex)
                {
                    case 1:
                        dirPath = AppConfig.LangsDir;
                        dlg.FileName = AppConfig.ZH_CNINI;
                        break;
                    case 2:
                        dlg.FileName = AppConfig.GUIDINFOSDICINI;
                        break;
                    case 3:
                        dlg.FileName = AppConfig.DETAILEDEDITDICXML;
                        break;
                    case 4:
                        dlg.FileName = AppConfig.ENHANCEMENUSICXML;
                        break;
                    case 5:
                        dlg.FileName = AppConfig.UWPMODEITEMSDICXML;
                        break;
                }
                dlg.Filter = $"{dlg.FileName}|*{Path.GetExtension(dlg.FileName)}";
                Directory.CreateDirectory(dirPath);
                dlg.InitialDirectory = dirPath;
                if(dlg.ShowDialog() == DialogResult.OK)
                {
                    File.WriteAllText(dlg.FileName, GetInitialText(), Encoding.Unicode);
                }
            }
        }

        private string GetInitialText()
        {
            switch(this.SelectedIndex)
            {
                case 0:
                    return AppString.Other.Dictionaries;
                case 1:
                    return Properties.Resources.AppLanguageDic;
                case 2:
                    return Properties.Resources.GuidInfosDic;
                case 3:
                    return Properties.Resources.DetailedEditDic;
                case 4:
                    return Properties.Resources.EnhanceMenusDic;
                case 5:
                    return Properties.Resources.UwpModeItemsDic;
                default:
                    return string.Empty;
            }
        }

        public void LoadText()
        {
            //句柄未创建时 SelectedIndex 为 -1 且 BeginInvoke 会抛，必须先判范。
            int index = this.SelectedIndex;
            if(index < 0 || index >= boxs.Length || boxs[index] == null) return;
            if(!IsHandleCreated) return;
            if(boxs[index].Text.Length > 0) return;
            Action<string> action = null;
            switch(index)
            {
                case 0:
                case 1:
                case 2:
                    action = boxs[index].LoadIni; break;
                case 3:
                case 4:
                case 5:
                    action = boxs[index].LoadXml; break;
            }
            if(action == null) return;
            this.BeginInvoke(action, new object[] { GetInitialText() });
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing) cms.Dispose();
            base.Dispose(disposing);
        }
    }
}
