using System;
using System.Drawing;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    internal sealed class CloudTransferOptionsForm : Form
    {
        private readonly ComboBox _conflict = new ComboBox();
        public SftpConflictPolicy ConflictPolicy { get; private set; } = SftpConflictPolicy.SkipExisting;

        private CloudTransferOptionsForm(string conflictingObject)
        {
            Text = "Обнаружен конфликт";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(480, 180); Font = new Font("Segoe UI", 9F);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var target = new Label { Text = "Совпадающий объект: " + conflictingObject, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(target, 0, 0); layout.SetColumnSpan(target, 2);
            layout.Controls.Add(new Label { Text = "Действие:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            _conflict.DropDownStyle = ComboBoxStyle.DropDownList;
            _conflict.Items.Add("Заменить все"); _conflict.Items.Add("Пропустить имеющиеся"); _conflict.Items.Add("Сохранить прежнее с переименованием");
            _conflict.SelectedIndex = (int)SftpConflictPolicy.SkipExisting; _conflict.Dock = DockStyle.Fill; layout.Controls.Add(_conflict, 1, 1);
            var note = new Label { Text = "Выбранная политика будет применена к остальным конфликтам этой передачи. При перемещении локальный оригинал удаляется лишь после успешной передачи и проверки удалённой копии.", Dock = DockStyle.Fill, ForeColor = Color.DimGray };
            layout.Controls.Add(note, 0, 2); layout.SetColumnSpan(note, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var ok = new Button { Text = "Продолжить", Width = 105, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Отмена", Width = 90, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 3); layout.SetColumnSpan(buttons, 2);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(layout); AcceptButton = ok; CancelButton = cancel;
        }

        public static bool TryShow(IWin32Window? owner, string conflictingObject, out SftpConflictPolicy selected)
        {
            using (var form = new CloudTransferOptionsForm(conflictingObject))
            {
                bool accepted = (owner == null ? form.ShowDialog() : form.ShowDialog(owner)) == DialogResult.OK;
                selected = (SftpConflictPolicy)form._conflict.SelectedIndex;
                return accepted;
            }
        }
    }
}
