using System.Drawing;
using System.Windows.Forms;

namespace FolderTools.App
{
    internal static class RemoteEntryNamePrompt
    {
        public static bool TryPrompt(IWin32Window owner, string title, string prompt, out string value)
        {
            using (var form = new Form())
            using (var layout = new TableLayoutPanel())
            using (var label = new Label())
            using (var input = new TextBox())
            using (var buttons = new FlowLayoutPanel())
            using (var ok = new Button())
            using (var cancel = new Button())
            {
                form.Text = title; form.StartPosition = FormStartPosition.CenterParent; form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MinimizeBox = false; form.MaximizeBox = false; form.ShowInTaskbar = false; form.ClientSize = new Size(420, 120);
                form.Font = new Font("Segoe UI", 9F);
                layout.Dock = DockStyle.Fill; layout.Padding = new Padding(10); layout.RowCount = 2; layout.ColumnCount = 1;
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                label.Text = prompt; label.Dock = DockStyle.Fill; label.TextAlign = ContentAlignment.MiddleLeft;
                input.Dock = DockStyle.Fill;
                buttons.Dock = DockStyle.Fill; buttons.FlowDirection = FlowDirection.RightToLeft;
                ok.Text = "Создать"; ok.Width = 90; ok.DialogResult = DialogResult.OK;
                cancel.Text = "Отмена"; cancel.Width = 90; cancel.DialogResult = DialogResult.Cancel;
                buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
                layout.Controls.Add(label, 0, 0); layout.Controls.Add(input, 0, 1);
                form.Controls.Add(layout); form.Controls.Add(buttons); buttons.Dock = DockStyle.Bottom; buttons.Height = 36;
                form.AcceptButton = ok; form.CancelButton = cancel;
                bool accepted = form.ShowDialog(owner) == DialogResult.OK;
                value = accepted ? input.Text.Trim() : string.Empty;
                return accepted && value.Length > 0;
            }
        }
    }
}
