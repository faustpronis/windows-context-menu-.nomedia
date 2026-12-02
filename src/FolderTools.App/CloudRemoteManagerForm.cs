using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace FolderTools.App
{
    internal sealed class CloudRemoteManagerForm : Form
    {
        private readonly RemoteEngine _engine;
        private readonly string? _configPassword;
        private string? _preferredRemoteName;
        private readonly ListBox _remotes = new ListBox();
        private readonly Button _edit = new Button();
        private readonly Button _remove = new Button();
        private readonly Button _test = new Button();
        private readonly Label _status = new Label();

        public CloudRemoteManagerForm(RemoteEngine engine, string? configPassword, string? preferredRemoteName = null)
        {
            _engine = engine;
            _configPassword = configPassword;
            _preferredRemoteName = preferredRemoteName;
            Text = (engine == RemoteEngine.Rclone ? "rclone" : "bclone") + " — облачные подключения";
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(680, 420);
            MinimumSize = new Size(560, 340);
            Font = new Font("Segoe UI", 9F);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(10)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            _remotes.Dock = DockStyle.Fill;
            _remotes.IntegralHeight = false;
            _remotes.SelectedIndexChanged += (s, e) => UpdateButtons();
            _remotes.DoubleClick += (s, e) => EditRemote();
            layout.Controls.Add(_remotes, 0, 0);

            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.ForeColor = Color.FromArgb(75, 75, 75);
            layout.Controls.Add(_status, 0, 1);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true
            };
            buttons.Controls.Add(MakeButton("Добавить…", AddRemote));
            _edit.Text = "Изменить…";
            _edit.Width = 100;
            _edit.Height = 28;
            _edit.Click += (s, e) => EditRemote();
            buttons.Controls.Add(_edit);
            _remove.Text = "Удалить";
            _remove.Width = 82;
            _remove.Height = 28;
            _remove.Click += (s, e) => RemoveRemote();
            buttons.Controls.Add(_remove);
            _test.Text = "Проверить";
            _test.Width = 90;
            _test.Height = 28;
            _test.Click += (s, e) => TestRemote();
            buttons.Controls.Add(_test);
            buttons.Controls.Add(MakeButton("Проверить все", TestAllRemotes));
            buttons.Controls.Add(MakeButton("Обновить список", LoadRemotes));
            buttons.Controls.Add(MakeButton("Закрыть", Close));
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            LoadRemotes();
        }

        private static Button MakeButton(string text, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, Height = 28, Margin = new Padding(3) };
            button.Click += (s, e) => action();
            return button;
        }

        private string EngineDisplayName => _engine == RemoteEngine.Rclone ? "rclone" : "bclone";
        private string? SelectedRemote => _remotes.SelectedItem as string;

        private void UpdateButtons()
        {
            bool selected = SelectedRemote != null;
            _edit.Enabled = selected;
            _remove.Enabled = selected;
            _test.Enabled = selected;
        }

        private void LoadRemotes()
        {
            try
            {
                string? selected = SelectedRemote ?? _preferredRemoteName;
                _remotes.BeginUpdate();
                _remotes.Items.Clear();
                foreach (string name in RcloneBackendManager.GetConfiguredRemoteNames(_engine, _configPassword))
                    _remotes.Items.Add(name);
                _remotes.EndUpdate();
                if (_remotes.Items.Count > 0)
                {
                    int index = selected == null ? -1 : _remotes.Items.IndexOf(selected);
                    _remotes.SelectedIndex = index >= 0 ? index : 0;
                }
                _preferredRemoteName = null;
                _status.Text = _remotes.Items.Count == 0
                    ? "В конфиге пока нет облачных remote-ов. Нажмите «Добавить…» и выберите backend."
                    : "Выберите подключение для изменения, удаления или проверки. Двойной щелчок открывает редактор.";
            }
            catch (Exception ex)
            {
                _status.Text = "Не удалось прочитать конфиг: " + ex.Message;
                AppLogger.Error("Чтение списка cloud remote-ов", ex);
                ErrorDialog.Show(this, ex.Message, "Ошибка чтения cloud-конфига");
            }
            UpdateButtons();
        }

        private void AddRemote()
        {
            try
            {
                IReadOnlyList<RemoteProviderInfo> providers = RcloneBackendManager.GetProviders(_engine, _configPassword);
                using (var catalog = new RemoteProviderCatalogForm(EngineDisplayName, providers))
                {
                    if (catalog.ShowDialog(this) != DialogResult.OK || catalog.SelectedProvider == null) return;
                    RemoteProviderInfo provider = catalog.SelectedProvider;
                    IReadOnlyList<string> names = RcloneBackendManager.GetConfiguredRemoteNames(_engine, _configPassword);
                    using (var editor = new RemoteConfigEditorForm(EngineDisplayName, provider, provider.Name,
                               null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), names,
                               TestEditorValues, SaveEditorValues))
                    {
                        editor.ShowDialog(this);
                        if (editor.WasSaved) LoadRemotesAndSelect(editor.RemoteName);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Добавление cloud remote", ex);
                ErrorDialog.Show(this, "Не удалось добавить remote:\r\n" + ex.Message, "FolderTools — " + EngineDisplayName);
            }
        }

        private void EditRemote()
        {
            string? name = SelectedRemote;
            if (name == null) return;
            try
            {
                string providerName = RcloneBackendManager.ReadRemoteProviderType(_engine, name, _configPassword);
                IReadOnlyList<RemoteProviderInfo> providers = RcloneBackendManager.GetProviders(_engine, _configPassword);
                RemoteProviderInfo provider = providers.FirstOrDefault(item =>
                    string.Equals(item.Name, providerName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Backend «" + providerName + "» больше не найден в каталоге движка.");
                IReadOnlyDictionary<string, string> currentValues = RcloneBackendManager.ReadRemoteConfigValues(_engine, name, _configPassword);
                IReadOnlyList<string> names = RcloneBackendManager.GetConfiguredRemoteNames(_engine, _configPassword);
                using (var editor = new RemoteConfigEditorForm(EngineDisplayName, provider, name,
                           name, currentValues, names, TestEditorValues, SaveEditorValues))
                {
                    editor.ShowDialog(this);
                    if (editor.WasSaved) LoadRemotesAndSelect(editor.RemoteName);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Открытие cloud remote", ex);
                ErrorDialog.Show(this, "Не удалось открыть подключение для изменения:\r\n" + ex.Message, "FolderTools — " + EngineDisplayName);
            }
        }

        private RemoteTestResult TestEditorValues(string name, string? originalName, string provider,
            IReadOnlyDictionary<string, string> values)
        {
            string temporaryConfig = RcloneBackendManager.CreateTemporaryConfig(_engine);
            try
            {
                bool update = originalName != null && string.Equals(name, originalName, StringComparison.OrdinalIgnoreCase);
                RcloneBackendManager.ApplyRemoteConfigValues(_engine, name, provider, !update, values,
                    _configPassword, temporaryConfig);
                return RcloneBackendManager.TestRemoteOnConfig(_engine, name, _configPassword, temporaryConfig);
            }
            finally { RcloneBackendManager.CleanupTemporaryConfig(temporaryConfig); }
        }

        private RemoteTestResult SaveEditorValues(string name, string? originalName, string provider,
            IReadOnlyDictionary<string, string> values)
        {
            byte[]? previousConfig = RcloneBackendManager.CaptureConfig(_engine);
            try
            {
                bool update = originalName != null && string.Equals(name, originalName, StringComparison.OrdinalIgnoreCase);
                RcloneBackendManager.ApplyRemoteConfigValues(_engine, name, provider, !update, values, _configPassword);
                if (originalName != null && !update)
                    RcloneBackendManager.DeleteRemote(_engine, originalName, _configPassword);
                return RcloneBackendManager.TestRemote(_engine, name, _configPassword);
            }
            catch
            {
                RcloneBackendManager.RestoreConfig(_engine, previousConfig);
                throw;
            }
            finally
            {
                if (previousConfig != null) Array.Clear(previousConfig, 0, previousConfig.Length);
            }
        }

        private void LoadRemotesAndSelect(string name)
        {
            LoadRemotes();
            int index = _remotes.Items.IndexOf(name);
            if (index >= 0) _remotes.SelectedIndex = index;
        }

        private void RemoveRemote()
        {
            string? name = SelectedRemote;
            if (name == null) return;
            if (MessageBox.Show(this,
                    "Удалить облачное подключение «" + name + "» из конфига " + EngineDisplayName + "? Это не удалит файлы в облаке.",
                    "Удалить remote", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            try
            {
                RcloneBackendManager.DeleteRemote(_engine, name, _configPassword);
                LoadRemotes();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Удаление cloud remote", ex);
                ErrorDialog.Show(this, "Не удалось удалить remote:\r\n" + ex.Message, "FolderTools — " + EngineDisplayName);
            }
        }

        private void TestRemote()
        {
            string? name = SelectedRemote;
            if (name == null) return;
            UseWaitCursor = true;
            try
            {
                RemoteTestResult result = RcloneBackendManager.TestRemote(_engine, name, _configPassword);
                if (!result.Success) AppLogger.Error("Проверка cloud remote " + name, new InvalidOperationException(result.Message));
                ErrorDialog.Show(this, result.Message, "Проверка " + name);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Проверка cloud remote", ex);
                ErrorDialog.Show(this, "Не удалось проверить remote:\r\n" + ex.Message, "FolderTools — " + EngineDisplayName);
            }
            finally { UseWaitCursor = false; }
        }

        private void TestAllRemotes()
        {
            UseWaitCursor = true;
            try
            {
                IReadOnlyList<RemoteTestResult> results = RcloneBackendManager.TestConfiguredRemotes(_engine, _configPassword);
                if (results.Count == 0)
                {
                    MessageBox.Show(this, "В конфигурации пока нет облачных подключений для проверки.",
                        "Проверка всех remote-ов — " + EngineDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                int succeeded = results.Count(result => result.Success);
                string report = "Проверка всех подключений завершена: " + succeeded + " из " + results.Count + " доступны.\r\n\r\n" +
                                string.Join("\r\n\r\n", results.Select(result =>
                                    (result.Success ? "✓ " : "✗ ") + result.Remote + ":\r\n" + result.Message));
                if (succeeded != results.Count) AppLogger.Error("Проверка всех cloud remote-ов", new InvalidOperationException(report));
                ErrorDialog.Show(this, report, "Проверка всех remote-ов — " + EngineDisplayName);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Проверка списка cloud remote-ов", ex);
                ErrorDialog.Show(this, "Не удалось проверить список подключений:\r\n" + ex.Message, "FolderTools — " + EngineDisplayName);
            }
            finally { UseWaitCursor = false; }
        }
    }

    internal sealed class RemoteConfigEditorForm : Form
    {
        private readonly RemoteProviderInfo _provider;
        private readonly HashSet<string> _existingNames;
        private readonly TextBox _name = new TextBox();
        private readonly Label _validation = new Label();
        private readonly Label _status = new Label();
        private readonly CheckBox _showAdvanced = new CheckBox();
        private readonly TableLayoutPanel _fields = new TableLayoutPanel();
        private readonly Dictionary<string, Func<string>> _readers = new Dictionary<string, Func<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string, string?, string, IReadOnlyDictionary<string, string>, RemoteTestResult> _test;
        private readonly Func<string, string?, string, IReadOnlyDictionary<string, string>, RemoteTestResult> _save;
        private string? _originalRemoteName;

        public RemoteConfigEditorForm(string engineDisplayName, RemoteProviderInfo provider, string initialName,
            string? originalRemoteName, IReadOnlyDictionary<string, string> initialValues,
            IEnumerable<string> existingNames,
            Func<string, string?, string, IReadOnlyDictionary<string, string>, RemoteTestResult> test,
            Func<string, string?, string, IReadOnlyDictionary<string, string>, RemoteTestResult> save)
        {
            _provider = provider;
            _originalRemoteName = originalRemoteName;
            _existingNames = new HashSet<string>(existingNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            _test = test;
            _save = save;

            Text = (originalRemoteName == null ? "Новое подключение" : "Изменение подключения") + " — " + provider.Name;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = true;
            ShowInTaskbar = false;
            ClientSize = new Size(820, 680);
            MinimumSize = new Size(700, 520);
            Font = new Font("Segoe UI", 9F);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            var nameLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            nameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            nameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            nameLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            nameLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            nameLayout.Controls.Add(new Label { Text = "Имя подключения", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            _name.Dock = DockStyle.Fill;
            _name.Text = initialName;
            _name.TextChanged += (s, e) => ValidateName();
            nameLayout.Controls.Add(_name, 1, 0);
            _validation.Dock = DockStyle.Fill;
            _validation.TextAlign = ContentAlignment.MiddleLeft;
            nameLayout.Controls.Add(_validation, 1, 1);
            root.Controls.Add(nameLayout, 0, 0);

            _showAdvanced.Text = "Показать расширенные параметры backend-а";
            _showAdvanced.Dock = DockStyle.Fill;
            _showAdvanced.CheckedChanged += (s, e) => UpdateAdvancedVisibility();
            root.Controls.Add(_showAdvanced, 0, 1);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BorderStyle = BorderStyle.FixedSingle };
            _fields.Dock = DockStyle.Top;
            _fields.AutoSize = true;
            _fields.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _fields.ColumnCount = 2;
            _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
            _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _fields.Padding = new Padding(8);
            scroll.Controls.Add(_fields);
            root.Controls.Add(scroll, 0, 2);

            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.ForeColor = Color.FromArgb(75, 75, 75);
            root.Controls.Add(_status, 0, 3);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var cancel = new Button { Text = "Закрыть", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            var saveButton = new Button { Text = "Сохранить", Width = 100, Height = 28 };
            var testButton = new Button { Text = "Проверить подключение", Width = 170, Height = 28 };
            cancel.Click += (s, e) => Close();
            saveButton.Click += (s, e) => SaveValues();
            testButton.Click += (s, e) => TestValues();
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(saveButton);
            buttons.Controls.Add(testButton);
            root.Controls.Add(buttons, 0, 4);
            Controls.Add(root);
            AcceptButton = saveButton;
            CancelButton = cancel;

            BuildFields(initialValues);
            ValidateName();
        }

        public string RemoteName => _name.Text.Trim();
        public bool WasSaved { get; private set; }

        private void BuildFields(IReadOnlyDictionary<string, string> values)
        {
            int row = 0;
            foreach (RemoteConfigOption option in _provider.Options)
            {
                string value = values.TryGetValue(option.Name, out string? configured) ? configured : option.DefaultValue;
                var label = new Label
                {
                    Text = option.Name + (option.Required ? " *" : ""),
                    Dock = DockStyle.Fill,
                    AutoSize = true,
                    MaximumSize = new Size(220, 0),
                    TextAlign = ContentAlignment.TopLeft,
                    Padding = new Padding(0, 7, 6, 3)
                };
                Control editor;
                Func<string> reader;
                if (string.Equals(option.Type, "bool", StringComparison.OrdinalIgnoreCase))
                {
                    var check = new CheckBox { Dock = DockStyle.Left, Checked = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1" };
                    editor = check;
                    reader = () => check.Checked ? "true" : "false";
                }
                else if (option.Exclusive && option.Examples.Count > 0)
                {
                    var combo = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
                    foreach (RemoteConfigExample example in option.Examples) combo.Items.Add(new EditorExampleItem(example));
                    int selected = Enumerable.Range(0, combo.Items.Count)
                        .FirstOrDefault(index => string.Equals(((EditorExampleItem)combo.Items[index]).Value, value, StringComparison.OrdinalIgnoreCase));
                    if (combo.Items.Count > 0) combo.SelectedIndex = selected;
                    editor = combo;
                    reader = () => (combo.SelectedItem as EditorExampleItem)?.Value ?? string.Empty;
                }
                else
                {
                    var text = new TextBox { Dock = DockStyle.Top, Text = value, UseSystemPasswordChar = option.IsPassword };
                    editor = text;
                    reader = () => text.Text;
                }

                var help = new Label
                {
                    Text = option.Help,
                    Dock = DockStyle.Top,
                    AutoSize = true,
                    MaximumSize = new Size(520, 0),
                    ForeColor = Color.FromArgb(90, 90, 90),
                    Padding = new Padding(0, 3, 0, 7)
                };
                var cell = new Panel { Dock = DockStyle.Fill, AutoSize = true, MinimumSize = new Size(0, 34), Padding = new Padding(0, 4, 4, 4) };
                cell.Controls.Add(help);
                cell.Controls.Add(editor);
                _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _fields.Controls.Add(label, 0, row);
                _fields.Controls.Add(cell, 1, row);
                _readers[option.Name] = reader;
                row++;
            }
            if (_provider.Options.Count == 0)
            {
                _fields.Controls.Add(new Label
                {
                    Text = "Для этого backend-а движок не предоставил параметров в каталоге. Проверьте, что rclone/bclone обновлён.",
                    AutoSize = true,
                    MaximumSize = new Size(700, 0),
                    Padding = new Padding(10)
                }, 0, 0);
                _fields.SetColumnSpan(_fields.Controls[_fields.Controls.Count - 1], 2);
            }
            UpdateAdvancedVisibility();
        }

        private void UpdateAdvancedVisibility()
        {
            for (int row = 0; row < _provider.Options.Count; row++)
            {
                if (!_provider.Options[row].Advanced) continue;
                Control? label = _fields.GetControlFromPosition(0, row);
                Control? value = _fields.GetControlFromPosition(1, row);
                if (label != null) label.Visible = _showAdvanced.Checked;
                if (value != null) value.Visible = _showAdvanced.Checked;
            }
        }

        private IReadOnlyDictionary<string, string> ReadValues()
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, Func<string>> item in _readers) values[item.Key] = item.Value();
            return values;
        }

        private void ValidateName()
        {
            string name = RemoteName;
            bool syntaxOk = !string.IsNullOrWhiteSpace(name) && name.Length <= 128 &&
                            name.IndexOfAny(new[] { ':', '/', '\\', '[', ']', '\r', '\n', '\0' }) < 0;
            bool duplicate = syntaxOk && _existingNames.Contains(name) &&
                             !string.Equals(name, _originalRemoteName, StringComparison.OrdinalIgnoreCase);
            if (!syntaxOk)
            {
                _validation.Text = "Имя обязательно; нельзя использовать :, /, \\, [ или ].";
                _validation.ForeColor = Color.DarkRed;
            }
            else if (duplicate)
            {
                _validation.Text = "Remote с таким именем уже существует.";
                _validation.ForeColor = Color.DarkRed;
            }
            else
            {
                _validation.Text = "Имя свободно.";
                _validation.ForeColor = Color.DarkGreen;
            }
        }

        private bool NameIsAvailable()
        {
            ValidateName();
            return _validation.ForeColor == Color.DarkGreen;
        }

        private void TestValues()
        {
            if (!NameIsAvailable()) return;
            UseWaitCursor = true;
            try
            {
                RemoteTestResult result = _test(RemoteName, _originalRemoteName, _provider.Name, ReadValues());
                _status.Text = result.Success ? "Проверка пройдена: " + result.Message : "Проверка не пройдена: " + result.Message;
                _status.ForeColor = result.Success ? Color.DarkGreen : Color.DarkRed;
                if (!result.Success)
                {
                    AppLogger.Error("Проверка параметров cloud remote", new InvalidOperationException(result.Message));
                    ErrorDialog.Show(this, result.Message, "Проверка подключения");
                }
            }
            catch (Exception ex)
            {
                _status.Text = "Ошибка проверки: " + ex.Message;
                _status.ForeColor = Color.DarkRed;
                AppLogger.Error("Проверка параметров cloud remote", ex);
                ErrorDialog.Show(this, ex.Message, "Ошибка проверки подключения");
            }
            finally { UseWaitCursor = false; }
        }

        private void SaveValues()
        {
            if (!NameIsAvailable()) return;
            UseWaitCursor = true;
            try
            {
                string? previousName = _originalRemoteName;
                RemoteTestResult result = _save(RemoteName, _originalRemoteName, _provider.Name, ReadValues());
                if (previousName != null) _existingNames.Remove(previousName);
                _originalRemoteName = RemoteName;
                _existingNames.Add(RemoteName);
                WasSaved = true;
                if (result.Success)
                {
                    _status.Text = "Сохранено. Проверка после сохранения пройдена: " + result.Message;
                    _status.ForeColor = Color.DarkGreen;
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else
                {
                    _status.Text = "Подключение сохранено, но проверка не пройдена: " + result.Message + " Исправьте параметры и сохраните ещё раз.";
                    _status.ForeColor = Color.DarkRed;
                    AppLogger.Error("Проверка сохранённого cloud remote", new InvalidOperationException(result.Message));
                    ErrorDialog.Show(this, result.Message, "Проверка подключения");
                }
            }
            catch (Exception ex)
            {
                _status.Text = "Не удалось сохранить: " + ex.Message;
                _status.ForeColor = Color.DarkRed;
                AppLogger.Error("Сохранение cloud remote", ex);
                ErrorDialog.Show(this, ex.Message, "Ошибка сохранения подключения");
            }
            finally { UseWaitCursor = false; }
        }

        private sealed class EditorExampleItem
        {
            private readonly RemoteConfigExample _example;
            public EditorExampleItem(RemoteConfigExample example) { _example = example; }
            public string Value => _example.Value;
            public override string ToString() => string.IsNullOrWhiteSpace(_example.Help)
                ? _example.Value : _example.Value + " — " + _example.Help;
        }
    }
}
