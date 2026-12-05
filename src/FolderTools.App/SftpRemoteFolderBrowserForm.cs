using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    internal sealed class SftpRemoteFolderBrowserForm : Form
    {
        private readonly SftpDirectoryBrowserSession _session;
        private readonly TextBox _path = new TextBox();
        private readonly ListBox _entries = new ListBox();
        private readonly ComboBox _bookmarks = new ComboBox();
        private readonly Label _permissions = new Label();
        private readonly Button _up = new Button();
        private readonly Button _refresh = new Button();
        private readonly Button _select = new Button();
        private readonly CheckBox _applyMode = new CheckBox { Text = "Задать chmod для файлов и папок", AutoSize = true };
        private readonly TextBox _mode = new TextBox { Text = "0755", Width = 60 };
        private readonly CheckBox[] _bits = new CheckBox[9];
        private readonly ComboBox _uid = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        private readonly ComboBox _gid = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        private readonly List<SftpBookmark> _bookmarkList;
        private bool _syncingMode;
        private readonly HashSet<int> _knownUids = new HashSet<int>();
        private readonly HashSet<int> _knownGids = new HashSet<int>();

        public SftpRemoteFolderBrowserForm(SftpDirectoryBrowserSession session, string initialPath, IEnumerable<SftpBookmark>? bookmarks = null)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _bookmarkList = (bookmarks ?? Enumerable.Empty<SftpBookmark>()).Select(b => b.Clone()).ToList();
            SelectedPath = _session.HomeDirectory;
            Text = "Выбор удалённой папки SFTP";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = true;
            ShowInTaskbar = false;
            ClientSize = new Size(760, 680);
            MinimumSize = new Size(650, 580);
            Font = new Font("Segoe UI", 9F);
            BuildLayout();
            RefreshBookmarks();
            _path.Text = string.IsNullOrWhiteSpace(initialPath) ? _session.BaseRemotePath : initialPath;
            SyncBitsFromMode();
            LoadPath(_path.Text);
        }

        public string SelectedPath { get; private set; }
        public IReadOnlyList<SftpBookmark> Bookmarks => _bookmarkList;
        public SftpTransferOptions SelectedOptions { get; private set; } = new SftpTransferOptions();

        private void BuildLayout()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 6 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 142));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            var pathRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1 };
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            _path.Dock = DockStyle.Fill;
            _path.TextChanged += (s, e) => UpdateButtons();
            _path.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; LoadPath(_path.Text); } };
            _up.Text = "Вверх"; _up.Dock = DockStyle.Fill; _up.Click += (s, e) => GoUp();
            _refresh.Text = "Обновить"; _refresh.Dock = DockStyle.Fill; _refresh.Click += (s, e) => LoadPath(_path.Text);
            var create = new Button { Text = "Создать папку…", Dock = DockStyle.Fill };
            create.Click += (s, e) => CreateFolder();
            var delete = new Button { Text = "Удалить элемент…", Dock = DockStyle.Fill };
            delete.Click += (s, e) => DeleteEntry();
            pathRow.Controls.Add(_path, 0, 0); pathRow.Controls.Add(_up, 1, 0); pathRow.Controls.Add(_refresh, 2, 0);
            pathRow.Controls.Add(create, 3, 0); pathRow.Controls.Add(delete, 4, 0);
            layout.Controls.Add(pathRow, 0, 0);

            var bookmarkRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
            bookmarkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bookmarkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            bookmarkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            _bookmarks.Dock = DockStyle.Fill; _bookmarks.DropDownStyle = ComboBoxStyle.DropDownList;
            _bookmarks.SelectedIndexChanged += (s, e) => { var b = _bookmarks.SelectedItem as BookmarkItem; if (b != null) LoadPath(b.Bookmark.Path); };
            var addBookmark = new Button { Text = "Добавить…", Dock = DockStyle.Fill }; addBookmark.Click += (s, e) => AddBookmark();
            var removeBookmark = new Button { Text = "Удалить", Dock = DockStyle.Fill }; removeBookmark.Click += (s, e) => RemoveBookmark();
            bookmarkRow.Controls.Add(_bookmarks, 0, 0); bookmarkRow.Controls.Add(addBookmark, 1, 0); bookmarkRow.Controls.Add(removeBookmark, 2, 0);
            layout.Controls.Add(bookmarkRow, 0, 1);

            _permissions.Dock = DockStyle.Fill; _permissions.TextAlign = ContentAlignment.MiddleLeft;
            _permissions.ForeColor = Color.FromArgb(70, 70, 70); layout.Controls.Add(_permissions, 0, 2);
            _entries.Dock = DockStyle.Fill; _entries.IntegralHeight = false;
            _entries.DoubleClick += (s, e) => EnterSelectedEntry(); layout.Controls.Add(_entries, 0, 3);

            var options = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(4) };
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150)); options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            options.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); options.RowStyles.Add(new RowStyle(SizeType.Absolute, 55)); options.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            options.Controls.Add(_applyMode, 0, 0); options.SetColumnSpan(_applyMode, 2);
            var modeRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
            _mode.TextChanged += (s, e) => SyncBitsFromMode();
            modeRow.Controls.Add(new Label { Text = "chmod:", AutoSize = true, Padding = new Padding(0, 5, 0, 0) }); modeRow.Controls.Add(_mode);
            string[] labels = { "Владелец", "Группа", "Остальные" };
            string[] rwx = { "R", "W", "X" };
            for (int group = 0; group < 3; group++)
            {
                modeRow.Controls.Add(new Label { Text = labels[group], AutoSize = true, Padding = new Padding(8, 5, 0, 0) });
                for (int bit = 0; bit < 3; bit++)
                {
                    int index = group * 3 + bit;
                    var box = new CheckBox { Text = rwx[bit], AutoSize = true, Tag = index };
                    box.CheckedChanged += (s, e) => SyncModeFromBits(); _bits[index] = box; modeRow.Controls.Add(box);
                }
            }
            options.Controls.Add(modeRow, 0, 1); options.SetColumnSpan(modeRow, 2);
            var ownerRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
            ownerRow.Controls.Add(new Label { Text = "UID:", AutoSize = true, Padding = new Padding(0, 5, 0, 0) }); _uid.Width = 100; ownerRow.Controls.Add(_uid);
            ownerRow.Controls.Add(new Label { Text = "GID:", AutoSize = true, Padding = new Padding(8, 5, 0, 0) }); _gid.Width = 100; ownerRow.Controls.Add(_gid);
            ownerRow.Controls.Add(new Label { Text = "Список ограничен UID/GID, увиденными в текущем каталоге; можно ввести вручную.", AutoSize = true, Padding = new Padding(8, 5, 0, 0), ForeColor = Color.DimGray });
            options.Controls.Add(ownerRow, 0, 2); options.SetColumnSpan(ownerRow, 2); layout.Controls.Add(options, 0, 4);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            _select.Text = "Выбрать эту папку"; _select.Width = 150; _select.Height = 29; _select.Click += (s, e) => SelectCurrentPath();
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 29, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(_select); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 5);
            Controls.Add(layout); AcceptButton = _select; CancelButton = cancel;
        }

        private void RefreshBookmarks()
        {
            string? selected = (_bookmarks.SelectedItem as BookmarkItem)?.Bookmark.Id;
            _bookmarks.Items.Clear();
            foreach (IGrouping<string, SftpBookmark> group in _bookmarkList.OrderBy(b => b.Category).ThenBy(b => b.Name).GroupBy(b => b.Category ?? string.Empty))
                foreach (SftpBookmark bookmark in group) _bookmarks.Items.Add(new BookmarkItem(bookmark, string.IsNullOrWhiteSpace(group.Key) ? bookmark.Name : group.Key + " / " + bookmark.Name));
            if (selected != null) for (int i = 0; i < _bookmarks.Items.Count; i++) if (((BookmarkItem)_bookmarks.Items[i]).Bookmark.Id == selected) _bookmarks.SelectedIndex = i;
        }

        private void AddBookmark()
        {
            using (var form = new SftpBookmarkEditorForm(Normalize(_path.Text)))
            { if (form.ShowDialog(this) != DialogResult.OK) return; _bookmarkList.Add(form.Bookmark); RefreshBookmarks(); _bookmarks.SelectedIndex = _bookmarks.Items.Count - 1; }
        }
        private void RemoveBookmark()
        {
            BookmarkItem? item = _bookmarks.SelectedItem as BookmarkItem; if (item == null) return;
            _bookmarkList.RemoveAll(b => b.Id == item.Bookmark.Id); RefreshBookmarks();
        }

        private void LoadPath(string path)
        {
            path = Normalize(path); if (path.Length == 0) path = Normalize(_session.HomeDirectory);
            try
            {
                Cursor = Cursors.WaitCursor; _entries.Items.Clear();
                _knownUids.Clear(); _knownGids.Clear();
                IReadOnlyList<SftpRemoteEntry> entries = _session.ListEntries(path);
                foreach (SftpRemoteEntry entry in entries)
                {
                    _entries.Items.Add(entry); _knownUids.Add(entry.UserId); _knownGids.Add(entry.GroupId);
                }
                SftpParentMetadata metadata = _session.GetDirectoryMetadata(path);
                _knownUids.Add(metadata.UserId); _knownGids.Add(metadata.GroupId);
                RefreshOwnerChoices();
                SelectedPath = path; _path.Text = path;
                _permissions.Text = entries.Count == 0 ? metadata.Summary + " Папка пуста." : metadata.Summary;
                UpdateButtons();
            }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось открыть удалённую папку:\n" + ex.Message, "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Warning); _path.Text = SelectedPath; }
            finally { Cursor = Cursors.Default; }
        }

        private void RefreshOwnerChoices()
        {
            string uid = _uid.Text, gid = _gid.Text; _uid.Items.Clear(); _gid.Items.Clear();
            foreach (int id in _knownUids.OrderBy(x => x)) _uid.Items.Add(id.ToString(CultureInfo.InvariantCulture));
            foreach (int id in _knownGids.OrderBy(x => x)) _gid.Items.Add(id.ToString(CultureInfo.InvariantCulture));
            _uid.Text = uid; _gid.Text = gid;
        }
        private void EnterSelectedEntry()
        {
            SftpRemoteEntry? selected = _entries.SelectedItem as SftpRemoteEntry;
            if (selected != null && selected.IsDirectory) LoadPath(selected.FullName);
        }
        private void GoUp()
        {
            string current = Normalize(_path.Text); if (current.Length == 0) return;
            string trimmed = current.TrimEnd('/'); int separator = trimmed.LastIndexOf('/');
            LoadPath(separator < 0 ? string.Empty : (separator == 0 ? "/" : trimmed.Substring(0, separator)));
        }
        private void CreateFolder()
        {
            if (!RemoteEntryNamePrompt.TryPrompt(this, "Создать папку", "Введите имя новой папки (без пути):", out string name)) return;
            try { _session.CreateDirectory(_path.Text, name); LoadPath(_path.Text); }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось создать папку:\n" + ex.Message, "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        private void DeleteEntry()
        {
            SftpRemoteEntry? entry = _entries.SelectedItem as SftpRemoteEntry; if (entry == null) return;
            string type = entry.IsDirectory ? "папку (только если она пуста)" : "файл";
            if (MessageBox.Show(this, "Удалить " + type + "?\n\n" + entry.FullName + "\n\nУдаление папки не рекурсивное.", "Подтвердите удаление", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { _session.DeleteEntry(entry); LoadPath(_path.Text); }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось удалить элемент. Непустая папка не удаляется.\n\n" + ex.Message, "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        private void SelectCurrentPath()
        {
            string path = Normalize(_path.Text); if (path.Length == 0) { MessageBox.Show(this, "Укажите удалённый путь.", "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            try
            {
                _session.ListDirectories(path);
                if (_applyMode.Checked && !SftpPermissionRules.TryParseMode(_mode.Text, out _)) { MessageBox.Show(this, "chmod задаётся восьмеричными цифрами 000–777, например 0755.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                int? uid = ParseId(_uid.Text), gid = ParseId(_gid.Text);
                if (_uid.Text.Trim().Length > 0 && !uid.HasValue || _gid.Text.Trim().Length > 0 && !gid.HasValue) { MessageBox.Show(this, "UID/GID должны быть неотрицательными целыми числами.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                string mode = _mode.Text.Trim();
                SelectedOptions = new SftpTransferOptions { ApplyExplicitPermissions = _applyMode.Checked, FileMode = mode, DirectoryMode = mode, UserId = uid, GroupId = gid };
                SelectedPath = path; DialogResult = DialogResult.OK; Close();
            }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось выбрать удалённую папку:\n" + ex.Message, "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        private void SyncBitsFromMode()
        {
            if (_syncingMode || !SftpPermissionRules.TryParseMode(_mode.Text, out short mode)) return;
            _syncingMode = true;
            string digits = _mode.Text.Trim(); if (digits.Length == 4) digits = digits.Substring(1);
            for (int g = 0; g < 3; g++) { int value = digits[g] - '0'; for (int b = 0; b < 3; b++) _bits[g * 3 + b].Checked = (value & (4 >> b)) != 0; }
            _syncingMode = false;
        }
        private void SyncModeFromBits()
        {
            if (_syncingMode) return;
            _syncingMode = true; var digits = new char[3];
            for (int g = 0; g < 3; g++) { int value = 0; for (int b = 0; b < 3; b++) if (_bits[g * 3 + b].Checked) value |= 4 >> b; digits[g] = (char)('0' + value); }
            _mode.Text = "0" + new string(digits); _syncingMode = false;
        }
        private static int? ParseId(string value) => int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id >= 0 ? (int?)id : null;
        private void UpdateButtons() { _up.Enabled = Normalize(_path.Text).Length > 0 && Normalize(_path.Text) != "/"; _select.Enabled = !string.IsNullOrWhiteSpace(_path.Text); }
        private static string Normalize(string path)
        { string normalized = (path ?? string.Empty).Trim().Replace('\\', '/'); while (normalized.Length > 1 && normalized.EndsWith("/", StringComparison.Ordinal)) normalized = normalized.Substring(0, normalized.Length - 1); return normalized; }
        private sealed class BookmarkItem
        { public BookmarkItem(SftpBookmark bookmark, string label) { Bookmark = bookmark; Label = label; } public SftpBookmark Bookmark { get; } private string Label { get; } public override string ToString() => Label; }
    }
}
