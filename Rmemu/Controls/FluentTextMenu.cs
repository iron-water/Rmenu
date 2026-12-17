using Rmemu.Methods;
using System;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    /// <summary>
    /// 文本框的 Fluent 右键编辑菜单：取代系统默认的 Win32 编辑菜单（浅色方框 + 系统字体，和深色界面不搭）。
    /// 由 <see cref="Rmemu.Ui.FluentTheme"/> 套主题时挂到所有还没有自定义菜单的文本框上。
    /// </summary>
    internal static class FluentTextMenu
    {
        internal static FluentMenu Create(TextBoxBase box)
        {
            var menu = new FluentMenu();
            var undo = new ToolStripMenuItem(AppString.W("Undo"));
            var cut = new ToolStripMenuItem(AppString.W("EditCut"));
            var copy = new ToolStripMenuItem(AppString.W("EditCopy"));
            var paste = new ToolStripMenuItem(AppString.W("EditPaste"));
            var delete = new ToolStripMenuItem(AppString.W("EditDelete"));
            var selectAll = new ToolStripMenuItem(AppString.W("SelectAll"));
            undo.Click += (s, e) => { if(box.CanUndo) box.Undo(); };
            cut.Click += (s, e) => box.Cut();
            copy.Click += (s, e) => box.Copy();
            paste.Click += (s, e) => box.Paste();
            delete.Click += (s, e) => { if(!box.ReadOnly) box.SelectedText = string.Empty; };
            selectAll.Click += (s, e) => box.SelectAll();
            menu.Items.AddRange(new ToolStripItem[]
            {
                undo, new ToolStripSeparator(), cut, copy, paste, delete, new ToolStripSeparator(), selectAll
            });
            menu.Opening += (s, e) =>
            {
                bool editable = !box.ReadOnly;
                bool hasSelection = box.SelectionLength > 0;
                bool hasClipboardText = false;
                try { hasClipboardText = Clipboard.ContainsText(); }
                catch(Exception ex) when(ex is System.Runtime.InteropServices.ExternalException || ex is System.Threading.ThreadStateException) { }
                undo.Enabled = box.CanUndo;
                cut.Enabled = editable && hasSelection;
                copy.Enabled = hasSelection;
                paste.Enabled = editable && hasClipboardText;
                delete.Enabled = editable && hasSelection;
                selectAll.Enabled = box.TextLength > 0;
            };
            return menu;
        }
    }
}
