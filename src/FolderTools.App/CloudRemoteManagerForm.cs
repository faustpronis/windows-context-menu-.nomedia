using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace FolderTools.App
{
    internal sealed class CloudRemoteManagerForm : Form
    {
        private readonly RemoteEngine _engine;
        private readonly string? _configPassword;
        private readonly ListBox _remotes = new ListBox();
        private readonly Button _edit = new Button();
        private readonly Button _remove = new Button();
        private readonly Button _test = new Button();
        private readonly Label _status = new Label();

        public CloudRemoteManagerForm(RemoteEngine engine, string? configPassword)
        {
            _engine = engine;
            _configPassword = configPassword;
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
                string? selected = SelectedRemote;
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
                _status.Text = _remotes.Items.Count == 0
                    ? "В конфиге пока нет облачных remote-ов. Нажмите «Добавить…» и выберите backend."
                    : "Выберите remote для изменения, удаления или проверки. Двойной щелчок открывает настройку.";
            }
            catch (Exception ex)
            {
                _status.Text = "Не удалось прочитать конфиг: " + ex.Message;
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
                    using (var nameForm = new RemoteConfigNameForm(catalog.SelectedProvider.Name))
                    {
                        if (nameForm.ShowDialog(this) != DialogResult.OK) return;
                        string name = nameForm.RemoteName;
                        if (!RemoteNameIsValid(name))
                        {
                            MessageBox.Show(this,
                                "Имя должно быть непустым и не содержать :, /, \\, [ или ].",
                                "Облачный remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        if (RcloneBackendManager.GetConfiguredRemoteNames(_engine, _configPassword)
                            .Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
                        {
                            MessageBox.Show(this, "Remote с таким именем уже есть. Выберите другое имя или измените существующее подключение.",
                                "Облачный remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }

                        bool completed = RemoteConfigWizard.Run(this, _engine, _configPassword,
                            name, catalog.SelectedProvider.Name, isNew: true);
                        if (completed) LoadRemotes();
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось добавить remote:\r\n" + ex.Message,
                    "FolderTools — " + EngineDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static bool RemoteNameIsValid(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 128) return false;
            return name.IndexOfAny(new[] { ':', '/', '\\', '[', ']', '\r', '\n', '\0' }) < 0;
        }

        private void EditRemote()
        {
            string? name = SelectedRemote;
            if (name == null) return;
            bool completed = RemoteConfigWizard.Run(this, _engine, _configPassword, name, null, isNew: false);
            if (completed) LoadRemotes();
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
                MessageBox.Show(this, "Не удалось удалить remote:\r\n" + ex.Message,
                    "FolderTools — " + EngineDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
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
                MessageBox.Show(this, result.Message, "Проверка " + name,
                    MessageBoxButtons.OK, result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось проверить remote:\r\n" + ex.Message,
                    "FolderTools — " + EngineDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                UseWaitCursor = false;
            }
        }
    }

    internal static class RemoteConfigWizard
    {
        public static bool Run(IWin32Window owner, RemoteEngine engine, string? configPassword,
            string name, string? provider, bool isNew)
        {
            byte[]? previousConfig = null;
            bool snapshotCaptured = isNew;
            bool done = false;
            try
            {
                if (!isNew)
                {
                    previousConfig = RcloneBackendManager.CaptureConfig(engine);
                    if (previousConfig == null)
                        throw new InvalidOperationException("Файл конфига не найден; редактирование существующего remote остановлено.");
                    snapshotCaptured = true;
                }
                RemoteConfigStep step = isNew
                    ? RcloneBackendManager.BeginCreateRemote(engine, name, provider ?? string.Empty, configPassword)
                    : RcloneBackendManager.BeginUpdateRemote(engine, name, configPassword);

                while (!step.IsComplete)
                {
                    using (var prompt = new RemoteConfigQuestionForm(name, step.Option!, step.Error))
                    {
                        if (prompt.ShowDialog(owner) != DialogResult.OK)
                        {
                            string rollbackError = RollBack(engine, name, configPassword, isNew, previousConfig);
                            if (rollbackError.Length > 0)
                                MessageBox.Show(owner, "Настройка отменена, но откат не завершился. Проверьте конфиг вручную:\r\n" + rollbackError,
                                    "FolderTools — remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return false;
                        }
                        step = RcloneBackendManager.ContinueRemoteConfig(engine, name, step.State,
                            prompt.Answer, configPassword);
                    }
                }

                if (!string.IsNullOrWhiteSpace(step.Error))
                    throw new InvalidOperationException(step.Error);
                done = true;
                MessageBox.Show(owner, "Remote «" + name + "» сохранён в конфиге "
                    + (engine == RemoteEngine.Rclone ? "rclone" : "bclone") + ".",
                    "FolderTools — cloud remote", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                string rollbackError = done || !snapshotCaptured
                    ? string.Empty
                    : RollBack(engine, name, configPassword, isNew, previousConfig);
                string detail = "Не удалось завершить настройку remote «" + name + "»:\r\n" + ex.Message;
                if (rollbackError.Length > 0) detail += "\r\n\r\nОткат также завершился ошибкой: " + rollbackError;
                MessageBox.Show(owner, detail,
                    "FolderTools — remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                if (previousConfig != null) Array.Clear(previousConfig, 0, previousConfig.Length);
            }
        }

        private static string RollBack(RemoteEngine engine, string name, string? configPassword,
            bool isNew, byte[]? previousConfig)
        {
            try
            {
                if (isNew)
                {
                    bool exists = RcloneBackendManager.GetConfiguredRemoteNames(engine, configPassword)
                        .Any(remote => string.Equals(remote, name, StringComparison.OrdinalIgnoreCase));
                    if (exists) RcloneBackendManager.DeleteRemote(engine, name, configPassword);
                }
                else RcloneBackendManager.RestoreConfig(engine, previousConfig);
                return string.Empty;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    internal sealed class RemoteConfigNameForm : Form
    {
        private readonly TextBox _name = new TextBox();
        public RemoteConfigNameForm(string defaultName)
        {
            Text = "Имя облачного remote";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(430, 145);
            Font = new Font("Segoe UI", 9F);
            var label = new Label { Text = "Имя подключения (например, cloud):", Dock = DockStyle.Top, Height = 30 };
            _name.Dock = DockStyle.Top;
            _name.Text = defaultName;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, FlowDirection = FlowDirection.RightToLeft };
            var ok = new Button { Text = "Далее", Width = 90, Height = 28, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(_name);
            Controls.Add(buttons);
            Controls.Add(label);
            AcceptButton = ok;
            CancelButton = cancel;
        }
        public string RemoteName => _name.Text.Trim();
    }

    internal sealed class RemoteConfigQuestionForm : Form
    {
        private readonly RemoteConfigOption _option;
        private readonly TextBox _value = new TextBox();
        private readonly ComboBox _choices = new ComboBox();

        public RemoteConfigQuestionForm(string remoteName, RemoteConfigOption option, string error)
        {
            _option = option;
            Text = "Настройка «" + remoteName + "» — " + option.Name;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(560, option.Examples.Count > 0 ? 390 : 340);
            Font = new Font("Segoe UI", 9F);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, option.Examples.Count > 0 ? 64 : 1));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

            var title = new Label
            {
                Text = option.Name + (option.Required ? " (обязательно)" : "")
                       + (option.IsPassword ? " — секретное значение" : ""),
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold)
            };
            var help = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = SystemColors.Control,
                Text = string.IsNullOrWhiteSpace(option.Help) ? "Введите значение для этого backend-а." : option.Help
            };
            _value.Dock = DockStyle.Fill;
            _value.UseSystemPasswordChar = option.IsPassword;
            _value.Text = option.DefaultValue;

            _choices.Dock = DockStyle.Fill;
            _choices.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (RemoteConfigExample example in option.Examples)
                _choices.Items.Add(new RemoteConfigExampleItem(example));
            if (option.Examples.Count > 0)
            {
                RemoteConfigExampleItem? initial = _choices.Items.Cast<RemoteConfigExampleItem>()
                    .FirstOrDefault(item => string.Equals(item.Value, option.DefaultValue, StringComparison.OrdinalIgnoreCase));
                if (initial != null) _choices.SelectedItem = initial;
                else if (!option.Exclusive) _choices.Text = option.DefaultValue;
                _choices.SelectedIndexChanged += (s, e) => _value.Text = SelectedChoiceValue();
            }

            var errorLabel = new Label
            {
                Dock = DockStyle.Fill,
                Text = error,
                ForeColor = Color.DarkRed,
                Visible = !string.IsNullOrWhiteSpace(error)
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var ok = new Button { Text = "Продолжить", Width = 110, Height = 28, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            ok.Click += (s, e) =>
            {
                string answer = Answer;
                if (option.Required && string.IsNullOrWhiteSpace(answer))
                {
                    DialogResult = DialogResult.None;
                    MessageBox.Show(this, "Для этого параметра нужно указать значение.", Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            layout.Controls.Add(title, 0, 0);
            layout.Controls.Add(help, 0, 1);
            layout.Controls.Add(_value, 0, 2);
            if (option.Examples.Count > 0) layout.Controls.Add(_choices, 0, 3);
            layout.Controls.Add(errorLabel, 0, 4);
            layout.Controls.Add(buttons, 0, 5);
            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;
            if (option.Exclusive && option.Examples.Count > 0)
            {
                _value.Visible = false;
                _choices.SelectedIndexChanged += (s, e) => { };
            }
        }

        public string Answer
        {
            get
            {
                if (_option.Exclusive && _option.Examples.Count > 0) return SelectedChoiceValue();
                return _value.Text;
            }
        }

        private string SelectedChoiceValue()
        {
            return (_choices.SelectedItem as RemoteConfigExampleItem)?.Value ?? _choices.Text;
        }

        private sealed class RemoteConfigExampleItem
        {
            private readonly RemoteConfigExample _example;
            public RemoteConfigExampleItem(RemoteConfigExample example) { _example = example; }
            public string Value => _example.Value;
            public override string ToString() => string.IsNullOrWhiteSpace(_example.Help)
                ? _example.Value : _example.Value + " — " + _example.Help;
        }
    }
}
