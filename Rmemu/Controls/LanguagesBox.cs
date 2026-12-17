using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml;

namespace Rmemu.Controls
{
    sealed class LanguagesBox : FlowLayoutPanel
    {
        public LanguagesBox()
        {
            this.SuspendLayout();
            this.Dock = DockStyle.Fill;
            this.Font = FluentTheme.BodyFont;
            this.Controls.AddRange(new Control[] { cmbLanguages, btnOpenDir, btnDownLoad, btnTranslate, lblThank, pnlTranslators });
            linkFont = new Font(this.Font, FontStyle.Underline);
            cmbLanguages.SelectedIndexChanged += (sender, e) => { if(!loadingLanguages) ChangeLanguage(); };
            btnOpenDir.MouseDown += (sender, e) => { if(e.Button == MouseButtons.Left) ExternalProgram.OpenDirectory(AppConfig.LangsDir); };
            lblThank.MouseEnter += (sender, e) => lblThank.ForeColor = FluentTheme.Accent;
            lblThank.MouseLeave += (sender, e) => lblThank.ForeColor = FluentTheme.Muted;
            btnDownLoad.MouseDown += (sender, e) =>
            {
                if(e.Button != MouseButtons.Left) return;
                this.Cursor = Cursors.WaitCursor;
                this.ShowLanguageDialog();
                this.Cursor = Cursors.Default;
            };
            btnTranslate.MouseDown += (sender, e) =>
            {
                if(e.Button != MouseButtons.Left) return;
                using(TranslateDialog dlg = new TranslateDialog())
                {
                    dlg.ShowDialog(this);
                }
            };
            ToolTipBox.SetToolTip(btnOpenDir, AppString.Menu.FileLocation);
            ToolTipBox.SetToolTip(btnDownLoad, AppString.Dialog.DownloadLanguages);
            ToolTipBox.SetToolTip(btnTranslate, AppString.Dialog.TranslateTool);
            lblHeader.Font = new Font(this.Font, FontStyle.Bold);
            this.OnResize(null);
            this.ResumeLayout();
        }

        private bool loadingLanguages;
        readonly Font linkFont;
        readonly FluentSelect cmbLanguages = new FluentSelect
        {
            Width = 170.DpiZoom(),
        };
        readonly PictureButton btnOpenDir = new PictureButton(AppImage.Open);
        readonly PictureButton btnDownLoad = new PictureButton(AppImage.DownLoad);
        readonly PictureButton btnTranslate = new PictureButton(AppImage.Translate);
        readonly ToolTip toolTip = new ToolTip { InitialDelay = 1 };
        readonly Panel pnlTranslators = new Panel
        {
            BorderStyle = BorderStyle.None,
            BackColor = FluentTheme.Surface,
            AutoScroll = true
        };
        readonly Label lblHeader = new Label
        {
            Text = AppString.Other.Translators + "\r\n" + new string('-', 96),
            ForeColor = FluentTheme.Muted,
            Dock = DockStyle.Top,
            AutoSize = true
        };
        readonly Label lblThank = new Label
        {
            Font = new Font(FluentTheme.BodyFont, FontStyle.Italic),
            Text = "Thank you for your translation!",
            ForeColor = FluentTheme.Muted,
            AutoSize = true,
        };
        readonly List<string> languages = new List<string>();

        protected override void Dispose(bool disposing)
        {
            if(disposing) linkFont?.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int a = 20.DpiZoom();
            pnlTranslators.Width = this.ClientSize.Width - 2 * a;
            pnlTranslators.Height = this.ClientSize.Height - pnlTranslators.Top - a;
            cmbLanguages.Margin = pnlTranslators.Margin = lblThank.Margin = btnOpenDir.Margin
                = btnDownLoad.Margin = btnTranslate.Margin = new Padding(a, a, 0, 0);
        }

        public void LoadLanguages()
        {
            cmbLanguages.Items.Clear();
            cmbLanguages.Items.Add("(default) 简体中文");
            languages.Clear();
            languages.Add("default");
            pnlTranslators.SuspendLayout();
            pnlTranslators.Controls.Remove(lblHeader);
            //Dispose 会把控件从父集合移除，边遍历边释放会抛“集合已修改”。
            foreach(Control ctr in pnlTranslators.Controls.Cast<Control>().ToArray()) ctr.Dispose();
            pnlTranslators.Controls.Clear();
            pnlTranslators.Controls.Add(lblHeader);
            if(Directory.Exists(AppConfig.LangsDir))
            {
                Dictionary<Label, Control[]> dic = new Dictionary<Label, Control[]>();
                foreach(string fileName in Directory.GetFiles(AppConfig.LangsDir, "*.ini"))
                {
                    IniWriter writer = new IniWriter(fileName);
                    string language = writer.GetValue("General", "Language");
                    string translator = writer.GetValue("General", "Translator");
                    string translatorUrl = writer.GetValue("General", "TranslatorUrl");

                    string langName = Path.GetFileNameWithoutExtension(fileName);
                    if(string.IsNullOrEmpty(language)) language = langName;
                    string[] translators = translator.Split(new[] { "\\r\\n", "\\n" }, StringSplitOptions.RemoveEmptyEntries);
                    string[] urls = translatorUrl.Split(new[] { "\\r\\n", "\\n" }, StringSplitOptions.RemoveEmptyEntries);

                    Label lblLanguage = new Label
                    {
                        ForeColor = FluentTheme.Accent,
                        Text = language,
                        AutoSize = true,
                        Font = this.Font
                    };
                    Label[] ctrTranslators = new Label[translators.Length];
                    for(int i = 0; i < translators.Length; i++)
                    {
                        ctrTranslators[i] = new Label
                        {
                            AutoSize = true,
                            Font = this.Font,
                            Text = translators[i],
                            ForeColor = FluentTheme.Muted,
                        };
                        if(urls.Length > i)
                        {
                            string url = urls[i].Trim();
                            if(url != "null")
                            {
                                toolTip.SetToolTip(ctrTranslators[i], url);
                                ctrTranslators[i].ForeColor = FluentTheme.Accent;
                                //共用一份下划线字体：不能每进一次页面就 new Font 一批。
                                ctrTranslators[i].Font = linkFont;
                                ctrTranslators[i].Click += (sender, e) => ExternalProgram.OpenWebUrl(url);
                            }
                        }
                    }
                    dic.Add(lblLanguage, ctrTranslators);
                    cmbLanguages.Items.Add(language);
                    languages.Add(langName);
                }
                int left = 0;
                dic.Keys.ToList().ForEach(lbl => left = Math.Max(left, lbl.Width));
                left += 250.DpiZoom();
                int top = lblHeader.Bottom + 10.DpiZoom();
                foreach(var item in dic)
                {
                    item.Key.Top = top;
                    pnlTranslators.Controls.Add(item.Key);
                    foreach(var ctr in item.Value)
                    {
                        ctr.Location = new Point(left, top);
                        pnlTranslators.Controls.Add(ctr);
                        top += ctr.Height + 10.DpiZoom();
                    }
                }
            }
            pnlTranslators.ResumeLayout();
            loadingLanguages = true;
            try { cmbLanguages.SelectedIndex = GetSelectIndex(); }
            finally { loadingLanguages = false; }
        }

        private void ChangeLanguage()
        {
            int index = GetSelectIndex();
            if(cmbLanguages.SelectedIndex == index) return;
            string language = languages[cmbLanguages.SelectedIndex];
            string msg = "";
            if(cmbLanguages.SelectedIndex != 0)
            {
                string langPath = $@"{AppConfig.LangsDir}\{language}.ini";
                msg = new IniWriter(langPath).GetValue("Message", "RestartApp");
            }
            if(msg == "") msg = AppString.Message.RestartApp;
            if(AppMessageBox.Show(msg, MessageBoxButtons.OKCancel) != DialogResult.OK)
            {
                loadingLanguages = true;
                try { cmbLanguages.SelectedIndex = index; }
                finally { loadingLanguages = false; }
            }
            else
            {
                if(language == CultureInfo.CurrentUICulture.Name) language = "";
                AppConfig.Language = language;
                SingleInstance.Restart();
            }
        }

        private int GetSelectIndex()
        {
            int index = languages.FindIndex(language => language.Equals(AppConfig.Language, StringComparison.OrdinalIgnoreCase));
            if(index == -1) index = 0;
            return index;
        }

        public void ShowLanguageDialog()
        {
            using(UAWebClient client = new UAWebClient())
            {
                string apiUrl = AppConfig.GithubLangsApi;
                XmlDocument doc = client.GetWebJsonToXml(apiUrl);
                if(doc == null)
                {
                    AppMessageBox.Show(AppString.Message.WebDataReadFailed);
                    return;
                }
                XmlNodeList list = doc.FirstChild.ChildNodes;
                string[] langs = new string[list.Count];
                for(int i = 0; i < list.Count; i++)
                {
                    XmlNode nameXN = list.Item(i).SelectSingleNode("name");
                    langs[i] = Path.GetFileNameWithoutExtension(nameXN.InnerText);
                }
                if(langs.Length == 0)
                {
                    AppMessageBox.Show(AppString.Message.WebDataReadFailed);
                    return;
                }
                using(SelectDialog dlg = new SelectDialog())
                {
                    dlg.Items = langs;
                    dlg.Title = AppString.Dialog.DownloadLanguages;
                    string lang = CultureInfo.CurrentUICulture.Name;
                    if(dlg.Items.Contains(lang)) dlg.Selected = lang;
                    else dlg.SelectedIndex = 0;
                    if(dlg.ShowDialog() == DialogResult.OK)
                    {
                        string fileName = $"{dlg.Selected}.ini";
                        string filePath = $@"{AppConfig.LangsDir}\{fileName}";
                        string dirUrl = AppConfig.GithubLangsRawDir;
                        string fileUrl = $"{dirUrl}/{fileName}";
                        bool flag = client.WebStringToFile(filePath, fileUrl);
                        if(!flag)
                        {
                            if(AppMessageBox.Show(AppString.Message.WebDataReadFailed + "\r\n ● " + fileName + "\r\n"
                                + AppString.Message.OpenWebUrl, MessageBoxButtons.YesNo) == DialogResult.Yes)
                            {
                                ExternalProgram.OpenWebUrl(fileUrl);
                            }
                        }
                        else
                        {
                            this.LoadLanguages();
                            string language = new IniWriter(filePath).GetValue("General", "Language");
                            if(language == "") language = dlg.Selected;
                            int index = -1;
                            for(int i = 0; i < cmbLanguages.Items.Count; i++)
                                if(string.Equals(cmbLanguages.Items[i].ToString(), language, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
                            if(index < 0) index = languages.FindIndex(l => l.Equals(dlg.Selected, StringComparison.OrdinalIgnoreCase));
                            if(index < 0) index = 0;
                            loadingLanguages = true;
                            try { cmbLanguages.SelectedIndex = index; }
                            finally { loadingLanguages = false; }
                            ChangeLanguage();
                        }
                    }
                }
            }
        }

        sealed class TranslateDialog : CommonDialog
        {
            public override void Reset() { }

            protected override bool RunDialog(IntPtr hwndOwner)
            {
                using(TranslateForm frm = new TranslateForm())
                {
                    frm.TopMost = AppConfig.TopMost;
                    return frm.ShowDialog() == DialogResult.OK;
                }
            }

            sealed class TranslateForm : FluentDialog
            {
                public TranslateForm()
                {
                    this.SuspendLayout();
                    this.CancelButton = btnCancel;
                    this.SizeGripStyle = SizeGripStyle.Hide;
                    this.Text = AppString.Dialog.TranslateTool;
                    this.StartPosition = FormStartPosition.CenterParent;
                    this.InitializeComponents();
                    this.ResumeLayout();
                }

                readonly Label lblSections = new Label
                {
                    AutoSize = true,
                    Text = "Section"
                };
                readonly Label lblKeys = new Label
                {
                    AutoSize = true,
                    Text = "Key"
                };
                readonly Label lblDefault = new Label
                {
                    Text = AppString.Dialog.DefaultText,
                    AutoSize = true
                };
                readonly Label lblOld = new Label
                {
                    Text = AppString.Dialog.OldTranslation,
                    AutoSize = true
                };
                readonly Label lblNew = new Label
                {
                    Text = AppString.Dialog.NewTranslation,
                    AutoSize = true
                };
                readonly TextBox txtDefault = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    BorderStyle = BorderStyle.None,
                    BackColor = FluentTheme.Surface
                };
                readonly TextBox txtOld = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    BorderStyle = BorderStyle.None,
                    BackColor = FluentTheme.Surface
                };
                readonly TextBox txtNew = new TextBox
                {
                    Multiline = true,
                    BorderStyle = BorderStyle.None,
                    BackColor = FluentTheme.Surface
                };
                readonly FluentSelect cmbSections = new FluentSelect();
                readonly FluentSelect cmbKeys = new FluentSelect();
                readonly FluentButton btnBrowse = new FluentButton
                {
                    Text = AppString.Dialog.Browse, AutoFit = false, Width = 88.DpiZoom(), Height = 32.DpiZoom()
                };
                readonly FluentButton btnSave = new FluentButton
                {
                    Text = AppString.Menu.Save, AutoFit = false, Width = 88.DpiZoom(), Height = 32.DpiZoom(), Primary = true
                };
                readonly FluentButton btnCancel = new FluentButton
                {
                    DialogResult = DialogResult.Cancel,
                    Text = ResourceString.Cancel, AutoFit = false, Width = 88.DpiZoom(), Height = 32.DpiZoom()
                };

                static TranslateForm()
                {
                    foreach(string section in AppString.DefLangReader.Sections)
                    {
                        var dic = new Dictionary<string, string>();
                        foreach(string key in AppString.DefLangReader.GetSectionKeys(section))
                        {
                            dic.Add(key, string.Empty);
                        }
                        EditingDic.Add(section, dic);
                    }
                }

                static readonly Dictionary<string, Dictionary<string, string>> EditingDic
                    = new Dictionary<string, Dictionary<string, string>>();

                static readonly IniWriter ReferentialWirter = new IniWriter();

                private string Section => cmbSections.SelectedIndex < 0 ? null : cmbSections.Items[cmbSections.SelectedIndex].ToString();
                private string Key => cmbKeys.SelectedIndex < 0 ? null : cmbKeys.Items[cmbKeys.SelectedIndex].ToString();

                private void InitializeComponents()
                {
                    this.Controls.AddRange(new Control[] { lblSections, cmbSections, lblKeys,
                    cmbKeys, lblDefault, txtDefault, lblOld, txtOld, lblNew,
                    txtNew, btnBrowse, btnSave, btnCancel });

                    txtDefault.SetAutoShowScroll(ScrollBars.Vertical);
                    txtOld.SetAutoShowScroll(ScrollBars.Vertical);
                    txtNew.SetAutoShowScroll(ScrollBars.Vertical);
                    txtDefault.CanSelectAllWhenReadOnly();
                    txtOld.CanSelectAllWhenReadOnly();

                    int a = 20.DpiZoom();
                    int top0 = this.CaptionHeight;

                    lblSections.Left = cmbSections.Left = lblKeys.Left
                        = lblDefault.Left = lblOld.Left = lblNew.Left = btnBrowse.Left = a;
                    lblSections.Top = cmbSections.Top = top0 + a;
                    lblKeys.Top = cmbKeys.Top = cmbSections.Bottom + a;
                    lblDefault.Top = txtDefault.Top = cmbKeys.Bottom + a;
                    txtDefault.Height = txtOld.Height = txtNew.Height = 4 * a;
                    cmbSections.Width = cmbKeys.Width = txtDefault.Width = txtOld.Width = txtNew.Width = 20 * a;

                    int h = cmbSections.Height + cmbKeys.Height + btnBrowse.Height;
                    int[] ws = { lblSections.Width, lblKeys.Width, lblDefault.Width, lblOld.Width, lblNew.Width };
                    int w = ws.Max();

                    cmbSections.Left = cmbKeys.Left = txtDefault.Left = txtOld.Left = txtNew.Left = w + 2 * a;
                    lblOld.Left = lblNew.Left = a;

                    this.Resize += (sender, e) =>
                    {
                        int contentHeight = Math.Max(1, this.ClientSize.Height - top0);
                        int textHeight = Math.Max(30, (contentHeight - h - 7 * a) / 3);
                        txtDefault.Height = txtOld.Height = txtNew.Height = textHeight;

                        lblOld.Top = txtOld.Top = txtDefault.Bottom + a;
                        lblNew.Top = txtNew.Top = txtOld.Bottom + a;
                        btnBrowse.Top = btnSave.Top = btnCancel.Top = txtNew.Bottom + a;

                        int width = Math.Max(60, this.ClientSize.Width - (w + 3 * a));
                        cmbSections.Width = cmbKeys.Width = txtDefault.Width = txtOld.Width = txtNew.Width = width;

                        btnCancel.Left = this.ClientSize.Width - btnCancel.Width - a;
                        btnSave.Left = btnCancel.Left - btnSave.Width - a;
                        btnBrowse.Left = btnSave.Left - btnBrowse.Width - a;
                    };
                    this.ClientSize = new Size(w + 23 * a, top0 + h + 3 * 4 * a + 7 * a);
                    this.MinimumSize = this.Size;

                    cmbSections.Items.AddRange(AppString.DefLangReader.Sections.Cast<object>().ToArray());
                    cmbSections.SelectedIndexChanged += (sender, e) =>
                    {
                        if(cmbSections.SelectedIndex < 0) return;
                        cmbKeys.Items.Clear();
                        cmbKeys.Items.AddRange(AppString.DefLangReader.GetSectionKeys(Section).Cast<object>().ToArray());
                        cmbKeys.SelectedIndex = 0;
                    };
                    cmbKeys.SelectedIndexChanged += (sender, e) =>
                    {
                        if(cmbKeys.SelectedIndex < 0) return;
                        txtDefault.Text = AppString.DefLangReader.GetValue(Section, Key).Replace("\\r", "\r").Replace("\\n", "\n");
                        txtOld.Text = ReferentialWirter.GetValue(Section, Key).Replace("\\r", "\r").Replace("\\n", "\n");
                        txtNew.Text = EditingDic[Section][Key].Replace("\\r", "\r").Replace("\\n", "\n");
                    };
                    cmbSections.SelectedIndex = 0;

                    txtOld.TextChanged += (sender, e) => { if(txtNew.Text == string.Empty) txtNew.Text = txtOld.Text; };
                    txtNew.TextChanged += (sender, e) => EditingDic[Section][Key] = txtNew.Text.Replace("\n", "\\n").Replace("\r", "\\r");
                    btnBrowse.Click += (sender, e) => SelectFile();
                    btnSave.Click += (sender, e) => Save();
                }

                private void SelectFile()
                {
                    using(OpenFileDialog dlg = new OpenFileDialog())
                    {
                        dlg.InitialDirectory = AppConfig.LangsDir;
                        dlg.Filter = $"{AppString.SideBar.AppLanguage}|*.ini";
                        if(dlg.ShowDialog() != DialogResult.OK) return;
                        ReferentialWirter.FilePath = dlg.FileName;
                        txtOld.Text = ReferentialWirter.GetValue(Section, Key).Replace("\\r", "\r").Replace("\\n", "\n");
                    }
                }

                private void Save()
                {
                    using(SaveFileDialog dlg = new SaveFileDialog())
                    {
                        string language = EditingDic["General"]["Language"];
                        int index = language.IndexOf(' ');
                        if(index > 0) language = language.Substring(0, index);
                        dlg.FileName = $"{language}.ini";
                        dlg.InitialDirectory = AppConfig.LangsDir;
                        dlg.Filter = $"{AppString.SideBar.AppLanguage}|*.ini";
                        if(dlg.ShowDialog() != DialogResult.OK) return;

                        string contents = string.Empty;
                        foreach(string section in EditingDic.Keys)
                        {
                            contents += $"[{section}]" + "\r\n";
                            foreach(string key in EditingDic[section].Keys)
                            {
                                string value = EditingDic[section][key];
                                contents += $"{key} = {value}" + "\r\n";
                            }
                            contents += "\r\n";
                        }
                        File.WriteAllText(dlg.FileName, contents, Encoding.Unicode);
                    }
                }
            }
        }
    }
}
