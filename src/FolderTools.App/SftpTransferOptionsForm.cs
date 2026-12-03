using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    internal sealed class SftpTransferOptionsForm : Form
    {
        private readonly ComboBox _conflict = new ComboBox();
        private readonly ComboBox _preset = new ComboBox();
        private readonly CheckBox _inheritPermissions = new CheckBox();
        private readonly CheckBox _manualPermissions = new CheckBox();
        private readonly CheckBox _preserveFileExecute = new CheckBox();
        private readonly CheckBox _inheritOwner = new CheckBox();
        private readonly TextBox _fileMode = new TextBox { Text = "0644" };
        private readonly TextBox _directoryMode = new TextBox { Text = "0755" };
        private readonly TextBox _uid = new TextBox();
        private readonly TextBox _gid = new TextBox();
        private readonly Label _parentInfo = new Label();
        private readonly SftpParentMetadata? _parent;
        public SftpTransferOptions Options { get; private set; } = new SftpTransferOptions();

        private SftpTransferOptionsForm(SftpTransferOptions initial, System.Collections.Generic.IEnumerable<SftpBookmark>? bookmarks,
            SftpParentMetadata? parent, string? metadataError)
        {
            _parent = parent;
            Text = "Параметры SFTP-передачи"; StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog; MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(580, 510); Font = new Font("Segoe UI", 9F);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 12 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Add(layout, 0, "При конфликте:", _conflict);
            _conflict.DropDownStyle = ComboBoxStyle.DropDownList;
            _conflict.Items.Add("Заменить все"); _conflict.Items.Add("Пропустить имеющиеся"); _conflict.Items.Add("Заменить, сохранив прежнее");
            _conflict.SelectedIndex = (int)initial.ConflictPolicy;
            _preset.DropDownStyle = ComboBoxStyle.DropDownList; _preset.Items.Add("Без закладки");
            foreach (SftpBookmark b in bookmarks ?? Array.Empty<SftpBookmark>()) _preset.Items.Add(new PresetItem(b));
            _preset.SelectedIndex = 0;
            _preset.SelectedIndexChanged += (s, e) => ApplyPreset();
            Add(layout, 1, "Закладка-пресет:", _preset);

            _inheritPermissions.Text = "Следовать разрешениям папки назначения";
            _inheritPermissions.AutoSize = true;
            _inheritPermissions.Enabled = parent != null && parent.HasPermissionBits;
            _inheritPermissions.Checked = parent != null && parent.HasPermissionBits;
            _inheritPermissions.CheckedChanged += (s, e) => UpdateControls();
            layout.Controls.Add(_inheritPermissions, 0, 2); layout.SetColumnSpan(_inheritPermissions, 2);
            _manualPermissions.Text = "Задать chmod вручную"; _manualPermissions.AutoSize = true;
            _manualPermissions.CheckedChanged += (s, e) => { if (_manualPermissions.Checked) _inheritPermissions.Checked = false; UpdateControls(); };
            layout.Controls.Add(_manualPermissions, 0, 3); layout.SetColumnSpan(_manualPermissions, 2);
            _preserveFileExecute.Text = "Сохранять исполняемые биты файлов"; _preserveFileExecute.AutoSize = true;
            layout.Controls.Add(_preserveFileExecute, 1, 4);
            _parentInfo.Text = parent != null
                ? parent.Summary + (parent.HasPermissionBits
                    ? " (Специальные setuid/sticky-биты не наследуются.)"
                    : " Сервер вернул chmod 0000; автоматическое наследование отключено, задайте режим вручную.")
                : "Атрибуты папки недоступны: " + (string.IsNullOrWhiteSpace(metadataError) ? "сервер не сообщил данные." : metadataError);
            _parentInfo.ForeColor = parent != null ? Color.DimGray : Color.DarkGoldenrod;
            _parentInfo.Dock = DockStyle.Fill; layout.Controls.Add(_parentInfo, 0, 5); layout.SetColumnSpan(_parentInfo, 2);
            Add(layout, 6, "chmod для файлов:", _fileMode); Add(layout, 7, "chmod для папок:", _directoryMode);

            _inheritOwner.Text = "Владелец и группа как у принимающей папки (UID/GID)"; _inheritOwner.AutoSize = true;
            _inheritOwner.Enabled = parent != null && parent.HasOwnershipValues; _inheritOwner.Checked = false;
            _inheritOwner.CheckedChanged += (s, e) => UpdateControls();
            layout.Controls.Add(_inheritOwner, 0, 8); layout.SetColumnSpan(_inheritOwner, 2);
            Add(layout, 9, "UID (вручную):", _uid); Add(layout, 10, "GID (вручную):", _gid);
            var note = new Label
            {
                Text = "UID/GID — числовые значения, сообщённые SFTP-сервером; текущая версия SSH.NET не сообщает, были ли они реально переданы или заменены значениями по умолчанию. Поэтому автоматическое применение выключено: включайте только если значения в строке выше подтверждены; если сервер вернул 0/0, задайте нужные числа вручную. SFTP не даёт универсального списка имён. При Move источник удаляется только после успешного применения метаданных.",
                Dock = DockStyle.Fill, ForeColor = Color.DimGray
            };
            layout.Controls.Add(note, 0, 11); layout.SetColumnSpan(note, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var ok = new Button { Text = "Продолжить", Width = 110 }; ok.Click += (s, e) => Save();
            var cancel = new Button { Text = "Отмена", Width = 90, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 12); layout.SetColumnSpan(buttons, 2);
            layout.RowCount = 13;
            for (int i = 0; i < 12; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 5 ? 50 : i == 11 ? 75 : 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(layout); AcceptButton = ok; CancelButton = cancel;
            _fileMode.Text = initial.FileMode; _directoryMode.Text = initial.DirectoryMode;
            _uid.Text = initial.UserId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _gid.Text = initial.GroupId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            UpdateControls();
        }

        public static bool TryShow(IWin32Window? owner, SftpTransferOptions initial,
            System.Collections.Generic.IEnumerable<SftpBookmark>? bookmarks, SftpParentMetadata? parent,
            string? metadataError, out SftpTransferOptions options)
        {
            using (var form = new SftpTransferOptionsForm(initial, bookmarks, parent, metadataError))
            {
                bool accepted = (owner == null ? form.ShowDialog() : form.ShowDialog(owner)) == DialogResult.OK;
                options = form.Options; return accepted;
            }
        }

        private static void Add(TableLayoutPanel panel, int row, string label, Control control)
        { control.Dock = DockStyle.Fill; panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row); panel.Controls.Add(control, 1, row); }

        private void UpdateControls()
        {
            bool manual = _manualPermissions.Checked && !_inheritPermissions.Checked;
            _fileMode.Enabled = manual; _directoryMode.Enabled = manual; _preserveFileExecute.Enabled = _inheritPermissions.Checked;
            bool manualOwner = !_inheritOwner.Checked;
            _uid.Enabled = manualOwner; _gid.Enabled = manualOwner;
        }

        private void Save()
        {
            bool manual = _manualPermissions.Checked && !_inheritPermissions.Checked;
            if (manual && (!SftpPermissionRules.TryParseMode(_fileMode.Text, out _) || !SftpPermissionRules.TryParseMode(_directoryMode.Text, out _)))
            { MessageBox.Show(this, "chmod должен быть восьмеричным числом 000–777 (например 0644/0755).", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            int? uid = null; int? gid = null;
            if (!_inheritOwner.Checked)
            {
                uid = ParseId(_uid.Text); gid = ParseId(_gid.Text);
                if (_uid.Text.Trim().Length > 0 && !uid.HasValue || _gid.Text.Trim().Length > 0 && !gid.HasValue)
                { MessageBox.Show(this, "UID и GID должны быть неотрицательными целыми числами.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            }
            string fileMode = manual ? _fileMode.Text.Trim() : _parent != null && _inheritPermissions.Checked
                ? SftpPermissionRules.InheritMode(_parent.Permissions, true, _preserveFileExecute.Checked) : "0644";
            string directoryMode = manual ? _directoryMode.Text.Trim() : _parent != null && _inheritPermissions.Checked
                ? SftpPermissionRules.InheritMode(_parent.Permissions, false, true) : "0755";
            if (_parent != null && _inheritOwner.Checked) { uid = _parent.UserId; gid = _parent.GroupId; }
            Options = new SftpTransferOptions
            {
                ConflictPolicy = (SftpConflictPolicy)_conflict.SelectedIndex,
                ApplyExplicitPermissions = manual || (_parent != null && _inheritPermissions.Checked),
                FileMode = fileMode, DirectoryMode = directoryMode, UserId = uid, GroupId = gid
            };
            DialogResult = DialogResult.OK; Close();
        }

        private void ApplyPreset()
        {
            PresetItem? item = _preset.SelectedItem as PresetItem;
            if (item == null) return;
            SftpBookmark b = item.Bookmark;
            if (!string.IsNullOrWhiteSpace(b.FileMode) || !string.IsNullOrWhiteSpace(b.DirectoryMode))
            {
                _manualPermissions.Checked = true; _inheritPermissions.Checked = false;
                if (!string.IsNullOrWhiteSpace(b.FileMode)) _fileMode.Text = b.FileMode;
                if (!string.IsNullOrWhiteSpace(b.DirectoryMode)) _directoryMode.Text = b.DirectoryMode;
            }
            if (b.UserId.HasValue || b.GroupId.HasValue)
            {
                _inheritOwner.Checked = false;
                _uid.Text = b.UserId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                _gid.Text = b.GroupId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            }
            UpdateControls();
        }

        private static int? ParseId(string value) => int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id >= 0 ? (int?)id : null;
        private sealed class PresetItem
        {
            public PresetItem(SftpBookmark bookmark) { Bookmark = bookmark; }
            public SftpBookmark Bookmark { get; }
            public override string ToString() => string.IsNullOrWhiteSpace(Bookmark.Category) ? Bookmark.Name : Bookmark.Category + " / " + Bookmark.Name;
        }
    }
}
