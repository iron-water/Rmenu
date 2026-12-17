using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    sealed class ShellExecuteDialog : CommonDialog
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Verb { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int WindowStyle { get; set; }
        public override void Reset() { }

        protected override bool RunDialog(IntPtr hwndOwner)
        {
            using(ShellExecuteForm frm = new ShellExecuteForm())
            {
                frm.TopMost = AppConfig.TopMost;
                bool flag = frm.ShowDialog() == DialogResult.OK;
                if(flag)
                {
                    this.Verb = frm.Verb;
                    this.WindowStyle = frm.WindowStyle;
                }
                return flag;
            }
        }

        private static string QuoteVB(string value) => (value ?? "").Replace("\"", "\"\"");

        public static string GetCommand(string fileName, string arguments, string verb, int windowStyle, string directory = null)
        {
            arguments = arguments ?? "";
            if(directory == null)
            {
                ObjectPath.GetFullFilePath(fileName, out string filePath);
                directory = Path.GetDirectoryName(filePath);
            }
            return "mshta vbscript:createobject(\"shell.application\").shellexecute" +
                $"(\"{QuoteVB(fileName)}\",\"{QuoteVB(arguments)}\",\"{QuoteVB(directory)}\",\"{QuoteVB(verb)}\",{windowStyle})(close)";
        }

        sealed class ShellExecuteForm : FluentDialog
        {
            private const string ApiInfoUrl = "https://docs.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shellexecutea";
            private static readonly string[] Verbs = new[] { "open", "runas", "edit", "print", "find", "explore" };
            public ShellExecuteForm()
            {
                this.SuspendLayout();
                this.Text = "ShellExecute";
                this.AcceptButton = btnOK;
                this.CancelButton = btnCancel;
                this.InitializeComponents();
                this.ResumeLayout();
            }

            /// <summary>无边框窗框没有系统帮助按钮，把文档入口放到自绘标题条上。</summary>
            private void AddCaptionHelpButton()
            {
                var help = new FluentButton
                {
                    Dock = DockStyle.Right, Width = 40.DpiZoom(), Height = CaptionHeight, Text = "",
                    Glyph = "\uE897", Quiet = true, GlyphFont = FluentIcons.SmallFont, AutoFit = false,
                    TabStop = false, AccessibleName = "ShellExecute API"
                };
                help.Click += (sender, e) => ExternalProgram.OpenWebUrl(ApiInfoUrl);
                CaptionPanel.Controls.Add(help);
                CaptionPanel.Controls.SetChildIndex(help, 1);//排在关闭按钮左侧
            }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public string Verb { get; set; }
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public int WindowStyle { get; set; }

            readonly FluentRadioButton[] rdoVerbs = new FluentRadioButton[6];
            readonly Panel grpVerb = new Panel();
            readonly Label lblVerb = new Label
            {
                Text = "Verb",
                AutoSize = true,
                Location = new Point(0, 0)
            };
            readonly Label lblStyle = new Label
            {
                Text = "WindowStyle",
                AutoSize = true
            };
            readonly FluentNumberBox nudStyle = new FluentNumberBox
            {
                TextAlign = HorizontalAlignment.Center,
                Width = 80.DpiZoom(),
                Maximum = 10,
                Minimum = 0,
                Value = 1
            };
            readonly FluentButton btnOK = new FluentButton
            {
                Text = ResourceString.OK,
                DialogResult = DialogResult.OK,
                Primary = true,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };
            readonly FluentButton btnCancel = new FluentButton
            {
                Text = ResourceString.Cancel,
                DialogResult = DialogResult.Cancel,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };

            private void InitializeComponents()
            {
                this.Controls.AddRange(new Control[] { grpVerb, lblStyle, nudStyle, btnOK, btnCancel });
                AddCaptionHelpButton();
                int a = 10.DpiZoom();
                int b = 2 * a;
                var captionFont = new Font(FluentTheme.BodyFont.FontFamily, FluentTheme.BodyFont.Size, FontStyle.Bold);
                lblVerb.Font = captionFont;
                lblVerb.Location = new Point(a, a);
                lblVerb.BackColor = FluentTheme.Background;
                grpVerb.Controls.Add(lblVerb);
                int radioLeft = a;
                int radioTop = lblVerb.Bottom + a;
                for(int i = 0; i < 6; i++)
                {
                    rdoVerbs[i] = new FluentRadioButton
                    {
                        Text = Verbs[i],
                        Parent = grpVerb,
                        Location = new Point(radioLeft, radioTop),
                        AutoSize = true
                    };
                    radioLeft = rdoVerbs[i].Right + 2 * a;
                }
                rdoVerbs[0].Checked = true;
                grpVerb.Width = radioLeft + a;
                grpVerb.Height = rdoVerbs[5].Bottom + a;
                lblStyle.Left = grpVerb.Left = b;
                grpVerb.Top = b + CaptionHeight;//正文从标题条下方开始
                btnOK.Top = btnCancel.Top = lblStyle.Top = nudStyle.Top = grpVerb.Bottom + b;
                nudStyle.Left = lblStyle.Right + b;
                nudStyle.Height = Math.Max(nudStyle.Height, nudStyle.PreferredSize.Height);
                btnCancel.Left = grpVerb.Right - btnCancel.Width;
                btnOK.Left = btnCancel.Left - btnOK.Width - b;
                this.ClientSize = new Size(Math.Max(btnCancel.Right, grpVerb.Right) + b, btnCancel.Bottom + b);
                btnOK.Click += (sender, e) =>
                {
                    for(int i = 0; i < 6; i++)
                    {
                        if(rdoVerbs[i].Checked)
                        {
                            this.Verb = rdoVerbs[i].Text;
                            break;
                        }
                    }
                    this.WindowStyle = (int)nudStyle.Value;
                };
            }
        }
    }

    sealed class ShellExecuteCheckBox : FluentCheckBox
    {
        public ShellExecuteCheckBox()
        {
            this.Text = "ShellExecute";
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Verb { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int WindowStyle { get; set; }

        readonly ToolTip ttpInfo = new ToolTip { InitialDelay = 1 };

        protected override void OnClick(EventArgs e)
        {
            if(this.Checked)
            {
                this.Checked = false;
                ttpInfo.RemoveAll();
            }
            else
            {
                using(ShellExecuteDialog dlg = new ShellExecuteDialog())
                {
                    if(dlg.ShowDialog() != DialogResult.OK) return;
                    this.Verb = dlg.Verb;
                    this.WindowStyle = dlg.WindowStyle;
                    this.Checked = true;
                    ttpInfo.SetToolTip(this, $"Verb: \"{Verb}\"\nWindowStyle: {WindowStyle}");
                }
            }
        }
    }
}