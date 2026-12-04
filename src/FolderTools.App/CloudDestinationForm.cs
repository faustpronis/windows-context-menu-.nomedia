using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    internal sealed class CloudDestinationForm : Form
    {
        private readonly RemoteEngine _engine;
        private readonly string? _configPassword;
        private readonly Destination _destination;
        private readonly bool _selectionOnly;
        private readonly ComboBox _remotes = new ComboBox();
        private readonly Label _nameLabel = new Label { Text = "Название:", AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly TextBox _name = new TextBox();
        private readonly TextBox _path = new TextBox();
        private readonly ListBox _folders = new ListBox();
        private readonly Label _status = new Label();
        private bool _loading;
        private string? _remoteName;
        private string _currentPath = string.Empty;

        public Destination Result => _destination;

        public CloudDestinationForm(RemoteEngine engine, string? configPassword, Destination? existing, bool selectionOnly = false)
        {
            _engine = engine;
            _configPassword = configPassword;
            _selectionOnly = selectionOnly;
            _destination = existing?.Clone() ?? new Destination
            {
                Name = "Новая облачная папка",
                Path = string.Empty,
                Patterns = new System.Collections.Generic.List<string>()
            };
            Text = selectionOnly ? "Выбрать папку облачного remote" : existing == null ? "Добавить папку облачного remote" : "Изменить облачную папку назначения";
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(640, 500);
            MinimumSize = new Size(540, 420);
            Font = new Font("Segoe UI", 9F);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(10),
                ColumnCount = 2,
                RowCount = 7
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            if (selectionOnly) layout.RowStyles[0].Height = 0;
            _nameLabel.Visible = !selectionOnly;
            layout.Controls.Add(_nameLabel, 0, 0);
            _name.Dock = DockStyle.Fill;
            _name.Visible = !selectionOnly;
            _name.Text = _destination.Name;
            layout.Controls.Add(_name, 1, 0);

            layout.Controls.Add(new Label { Text = "Движок:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            var engineLabel = new Label
            {
                Text = engine == RemoteEngine.Rclone ? "rclone" : "bclone",
                AutoSize = true,
                Anchor = AnchorStyles.Left
            };
            layout.Controls.Add(engineLabel, 1, 1);

            layout.Controls.Add(new Label { Text = "Подключение:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
            _remotes.Dock = DockStyle.Fill;
            _remotes.DropDownStyle = ComboBoxStyle.DropDownList;
            _remotes.SelectedIndexChanged += (sender, args) => SelectRemote();
            layout.Controls.Add(_remotes, 1, 2);

            _folders.Dock = DockStyle.Fill;
            _folders.IntegralHeight = false;
            _folders.DoubleClick += (sender, args) => EnterSelectedFolder();
            layout.Controls.Add(_folders, 0, 3);
            layout.SetColumnSpan(_folders, 2);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            var create = new Button { Text = "Создать папку…", Width = 130, Height = 27 };
            create.Click += (sender, args) => CreateFolder();
            var delete = new Button { Text = "Удалить элемент…", Width = 140, Height = 27 };
            delete.Click += (sender, args) => DeleteEntry();
            var up = new Button { Text = "Вверх", Width = 80, Height = 27 };
            up.Click += (sender, args) => GoUp();
            actions.Controls.Add(up); actions.Controls.Add(create); actions.Controls.Add(delete);
            layout.Controls.Add(actions, 0, 4); layout.SetColumnSpan(actions, 2);

            layout.Controls.Add(new Label { Text = "Путь:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 5);
            _path.Dock = DockStyle.Fill;
            _path.ReadOnly = true;
            _path.BackColor = SystemColors.Window;
            layout.Controls.Add(_path, 1, 5);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.ForeColor = Color.FromArgb(80, 80, 80);
            footer.Controls.Add(_status, 0, 0);
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false
            };
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            var save = new Button { Text = selectionOnly ? "Выбрать" : "Сохранить", Width = 100, Height = 28 };
            save.Click += (sender, args) => SaveDestination();
            var refresh = new Button { Text = "Обновить", Width = 90, Height = 28 };
            refresh.Click += (sender, args) => LoadFolders();
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            buttons.Controls.Add(refresh);
            footer.Controls.Add(buttons, 1, 0);
            layout.Controls.Add(footer, 0, 6);
            layout.SetColumnSpan(footer, 2);

            Controls.Add(layout);
            AcceptButton = save;
            CancelButton = cancel;
            LoadRemotes();
        }

        private void LoadRemotes()
        {
            try
            {
                _loading = true;
                _remotes.Items.Clear();
                foreach (string remote in RcloneBackendManager.GetConfiguredRemoteNames(_engine, _configPassword))
                    _remotes.Items.Add(remote);
                string wanted = _destination.Type == DestinationType.Cloud &&
                                string.Equals(_destination.CloudEngine, _engine == RemoteEngine.Rclone ? "rclone" : "bclone", StringComparison.OrdinalIgnoreCase)
                    ? _destination.CloudRemoteName ?? string.Empty
                    : string.Empty;
                int index = _remotes.Items.IndexOf(wanted);
                if (_remotes.Items.Count > 0) _remotes.SelectedIndex = index >= 0 ? index : 0;
                _loading = false;
                if (_remotes.Items.Count == 0)
                {
                    _status.Text = "Нет сохранённых cloud remote-ов. Создайте подключение через «Облачные remote-ы…».";
                    _folders.Items.Clear();
                }
                else
                {
                    SelectRemote();
                }
            }
            catch (Exception ex)
            {
                _loading = false;
                _status.Text = "Не удалось загрузить подключения: " + ex.Message;
                ErrorDialog.Show(this, ex.Message, "Ошибка списка облачных подключений");
            }
        }

        private void SelectRemote()
        {
            if (_loading) return;
            _remoteName = _remotes.SelectedItem as string;
            if (_remoteName == null) return;
            _currentPath = _destination.Type == DestinationType.Cloud &&
                           string.Equals(_destination.CloudRemoteName, _remoteName, StringComparison.OrdinalIgnoreCase)
                ? _destination.CloudPath ?? string.Empty
                : string.Empty;
            LoadFolders();
        }

        private void LoadFolders()
        {
            if (string.IsNullOrWhiteSpace(_remoteName)) return;
            try
            {
                UseWaitCursor = true;
                _folders.Items.Clear();
                foreach (RcloneBackendManager.RemoteEntry entry in RcloneBackendManager.ListEntries(_engine, _remoteName!, _currentPath, _configPassword))
                    _folders.Items.Add(entry);
                _path.Text = _currentPath;
                _status.Text = _folders.Items.Count == 0
                    ? "В этой папке нет элементов."
                    : _selectionOnly
                        ? "Дважды щёлкните каталог для перехода; выберите текущий путь кнопкой внизу."
                        : "Дважды щёлкните каталог для перехода; текущую папку можно сохранить как назначение.";
            }
            catch (Exception ex)
            {
                _status.Text = "Не удалось прочитать папки remote: " + ex.Message;
                ErrorDialog.Show(this, ex.Message, "Ошибка просмотра облачных папок");
            }
            finally { UseWaitCursor = false; }
        }

        private void EnterSelectedFolder()
        {
            RcloneBackendManager.RemoteEntry? selected = _folders.SelectedItem as RcloneBackendManager.RemoteEntry;
            if (selected == null || !selected.IsDirectory) return;
            _currentPath = string.IsNullOrEmpty(_currentPath) ? selected.Name : _currentPath.TrimEnd('/') + "/" + selected.Name;
            LoadFolders();
        }

        private void GoUp()
        {
            if (string.IsNullOrEmpty(_currentPath)) return;
            int slash = _currentPath.TrimEnd('/').LastIndexOf('/');
            _currentPath = slash < 0 ? string.Empty : (_currentPath.Substring(0, slash) ?? string.Empty);
            LoadFolders();
        }


        private void CreateFolder()
        {
            if (string.IsNullOrWhiteSpace(_remoteName)) return;
            if (!RemoteEntryNamePrompt.TryPrompt(this, "Создать папку", "Введите имя новой папки (без пути):", out string name)) return;
            try
            {
                RcloneBackendManager.CreateRemoteDirectory(_engine, _remoteName!, _currentPath, name, _configPassword);
                LoadFolders();
            }
            catch (Exception ex) { ErrorDialog.Show(this, ex.Message, "Не удалось создать cloud-папку"); }
        }

        private void DeleteEntry()
        {
            RcloneBackendManager.RemoteEntry? entry = _folders.SelectedItem as RcloneBackendManager.RemoteEntry;
            if (_remoteName == null || entry == null) return;
            string fullPath = _remoteName + ":" + (string.IsNullOrEmpty(_currentPath) ? string.Empty : "/" + _currentPath) + "/" + entry.Name;
            string type = entry.IsDirectory ? "папку (только если она пуста)" : "файл";
            if (MessageBox.Show(this, "Удалить " + type + "?\n\n" + fullPath + "\n\nСодержимое папки не будет удалено.",
                "Подтвердите удаление", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { RcloneBackendManager.DeleteRemoteEntry(_engine, _remoteName!, _currentPath, entry, _configPassword); LoadFolders(); }
            catch (Exception ex) { ErrorDialog.Show(this, "Удаление не выполнено. Непустая папка не удаляется.\n\n" + ex.Message, "Ошибка cloud-удаления"); }
        }

        private void SaveDestination()
        {
            string name = _name.Text.Trim();
            if (!_selectionOnly && name.Length == 0)
            {
                MessageBox.Show(this, "Укажите название папки назначения.", "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _name.Focus();
                return;
            }
            if (_remoteName == null)
            {
                MessageBox.Show(this, "Сначала создайте или выберите подключение на вкладке Remote.", "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!_selectionOnly) _destination.Name = name;
            _destination.Type = DestinationType.Cloud;
            _destination.Path = string.Empty;
            _destination.CloudEngine = _engine == RemoteEngine.Rclone ? "rclone" : "bclone";
            _destination.CloudRemoteName = _remoteName;
            _destination.CloudPath = _currentPath;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
