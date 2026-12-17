using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Controls.Interfaces
{
    interface ITsiShortcutCommandItem
    {
        ShellLink ShellLink { get; }
        ShortcutCommandMenuItem TsiChangeCommand { get; set; }
        ContextMenuStrip ContextMenuStrip { get; set; }
    }

    sealed class ShortcutCommandMenuItem : ToolStripMenuItem
    {
        public ShortcutCommandMenuItem(ITsiShortcutCommandItem item) : base(AppString.Menu.ChangeCommand)
        {
            item.ContextMenuStrip.Opening += (sender, e) =>
            {
                this.Visible = !string.IsNullOrEmpty(item.ShellLink?.TargetPath);
            };
        }

        public bool ChangeCommand(ShellLink shellLink)
        {
            using(CommandDialog dlg = new CommandDialog())
            {
                dlg.Command = shellLink.TargetPath;
                dlg.Arguments = shellLink.Arguments;
                if(dlg.ShowDialog() != DialogResult.OK) return false;
                shellLink.TargetPath = dlg.Command;
                shellLink.Arguments = dlg.Arguments;
                shellLink.Save();
                return true;
            }
        }

        sealed class CommandDialog : CommonDialog
        {
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public string Command { get; set; }
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public string Arguments { get; set; }

            public override void Reset() { }

            protected override bool RunDialog(IntPtr hwndOwner)
            {
                using(CommandForm frm = new CommandForm())
                {
                    frm.Command = this.Command;
                    frm.Arguments = this.Arguments;
                    frm.TopMost = AppConfig.TopMost;
                    bool flag = frm.ShowDialog() == DialogResult.OK;
                    if(flag)
                    {
                        this.Command = frm.Command;
                        this.Arguments = frm.Arguments;
                    }
                    return flag;
                }
            }

            sealed class CommandForm : ResizeLimitedForm
            {
                public CommandForm()
                {
                    this.AcceptButton = btnOK;
                    this.CancelButton = btnCancel;
                    this.VerticalResizable = false;
                    this.Text = AppString.Menu.ChangeCommand;
                    InitializeComponents();
                }

                [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
                public string Command
                {
                    get => txtCommand.Text;
                    set => txtCommand.Text = value;
                }

                [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
                public string Arguments
                {
                    get => txtArguments.Text;
                    set => txtArguments.Text = value;
                }

                readonly Label lblCommand = new Label
                {
                    Text = AppString.Dialog.ItemCommand,
                    AutoSize = true
                };
                readonly Label lblArguments = new Label
                {
                    Text = AppString.Dialog.CommandArguments,
                    AutoSize = true
                };
                readonly TextBox txtCommand = new FluentTextBox();
                readonly TextBox txtArguments = new FluentTextBox();
                readonly FluentButton btnOK = new FluentButton
                {
                    DialogResult = DialogResult.OK,
                    Text = ResourceString.OK,
                    Primary = true,
                    AutoFit = false,
                    Width = 88.DpiZoom(),
                    Height = 32.DpiZoom()
                };
                readonly FluentButton btnCancel = new FluentButton
                {
                    DialogResult = DialogResult.Cancel,
                    Text = ResourceString.Cancel,
                    AutoFit = false,
                    Width = 88.DpiZoom(),
                    Height = 32.DpiZoom()
                };

                private void InitializeComponents()
                {
                    this.Controls.AddRange(new Control[] { lblCommand, lblArguments, txtCommand, txtArguments, btnOK, btnCancel });
                    int a = 20.DpiZoom();
                    lblCommand.Left = lblArguments.Left = a;
                    lblCommand.Top = txtCommand.Top = a + CaptionHeight;//正文从标题条下方开始
                    lblArguments.Top = txtArguments.Top = txtCommand.Bottom + a;
                    btnOK.Top = btnCancel.Top = txtArguments.Bottom + a;
                    int b = Math.Max(lblCommand.Width, lblArguments.Width) + 3 * a;
                    this.ClientSize = new Size(250.DpiZoom() + b, btnOK.Bottom + a);
                    btnOK.Anchor = btnCancel.Anchor = AnchorStyles.Right | AnchorStyles.Top;
                    btnCancel.Left = this.ClientSize.Width - btnCancel.Width - a;
                    btnOK.Left = btnCancel.Left - btnOK.Width - a;
                    this.Resize += (sender, e) =>
                    {
                        txtArguments.Width = txtCommand.Width = this.ClientSize.Width - b;
                        txtArguments.Left = txtCommand.Left = btnCancel.Right - txtCommand.Width;
                    };
                    this.OnResize(null);
                    this.MinimumSize = this.Size;
                }
            }
        }
    }
}