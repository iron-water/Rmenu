using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    sealed class ExplorerRestarter : MyListItem
    {
        public ExplorerRestarter()
        {
            this.Visible = false;
            this.DoubleBuffered = false;
            this.Dock = DockStyle.Bottom;
            this.Image = AppImage.Explorer;
            this.Text = AppString.W("ExplorerRestartNeeded");
            ToolTipBox.SetToolTip(BtnRestart, AppString.W("ExplorerRestartTip"));
            this.AddCtr(BtnRestart);
            this.CanMoveForm();
            showAction = () => { if(!IsDisposed) this.Visible = true; };
            hideAction = () => { if(!IsDisposed) this.Visible = false; };
            ShowHandler += showAction;
            HideHandler += hideAction;
            BtnRestart.MouseDown += (sender, e) =>
            {
                if(e.Button != MouseButtons.Left) return;
                if(MessageBox.Show(this, AppString.W("ExplorerRestartWarn"), AppString.W("ApplyMenuChanges"), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                ExternalProgram.RestartExplorer();
                this.Visible = false;
            };
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public new bool Visible
        {
            get => base.Visible;
            set
            {
                base.Visible = value;
            }
        }

        private readonly PictureButton BtnRestart = new PictureButton(AppImage.RestartExplorer);

        private static Action ShowHandler;
        private static Action HideHandler;
        private readonly Action showAction;
        private readonly Action hideAction;

        protected override void Dispose(bool disposing)
        {
            //静态委托累加会永远持有旧实例，也会把 Visible 写回已释放控件。
            if(disposing) { ShowHandler -= showAction; HideHandler -= hideAction; }
            base.Dispose(disposing);
        }

        public static new void Show() => ShowHandler?.Invoke();
        public static new void Hide() => HideHandler?.Invoke();
    }
}