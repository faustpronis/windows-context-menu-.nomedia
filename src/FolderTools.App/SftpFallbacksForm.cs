using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    internal sealed class SftpFallbacksForm : Form
    {
        private readonly ListBox _list = new ListBox();
        private readonly List<SftpEndpoint> _endpoints;
        private readonly Destination _primary;
        private readonly string _username;
        private readonly string _password;
        private readonly string? _masterOverride;
        private readonly string? _masterHint;
        private readonly bool _hasPortableCredentials;
        private readonly Func<SftpEndpoint, string, bool> _trustHost;

        public IReadOnlyList<SftpEndpoint> Endpoints => _endpoints.Select(e => e.Clone()).ToList();
        public string? MasterPasswordUsed { get; private set; }

        public SftpFallbacksForm(
            Destination primary,
            IEnumerable<SftpEndpoint> endpoints,
            string username,
            string password,
            string? masterOverride,
            string? masterHint,
            bool hasPortableCredentials,
            Func<SftpEndpoint, string, bool> trustHost)
        {
            _primary = primary.Clone();
            _endpoints = (endpoints ?? Enumerable.Empty<SftpEndpoint>()).Select(e => e.Clone()).ToList();
            _username = username ?? string.Empty;
            _password = password ?? string.Empty;
            _masterOverride = masterOverride;
            _masterHint = masterHint;
            _hasPortableCredentials = hasPortableCredentials;
            _trustHost = trustHost ?? throw new ArgumentNullException(nameof(trustHost));

            Text = "Дополнительные SFTP-серверы";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(710, 400);
            MinimumSize = new Size(600, 350);
            Font = new Font("Segoe UI", 9F);
            BuildLayout();
            RefreshList();
        }

        private void BuildLayout()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            _list.Dock = DockStyle.Fill;
            _list.IntegralHeight = false;
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();
            _list.DoubleClick += (s, e) => EditEndpoint();
            layout.Controls.Add(_list, 0, 0);

            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
            for (int i = 0; i < 6; i++) actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            AddAction(actions, "Добавить…", AddEndpoint, 0);
            AddAction(actions, "Изменить…", EditEndpoint, 1);
            AddAction(actions, "Проверить", TestSelected, 2);
            AddAction(actions, "Удалить", RemoveEndpoint, 3);
            AddAction(actions, "Выше", () => MoveEndpoint(-1), 4);
            AddAction(actions, "Ниже", () => MoveEndpoint(1), 5);
            layout.Controls.Add(actions, 1, 0);

            var note = new Label
            {
                Text = "Порядок в списке — приоритет подключения. Пустые логин/пароль/путь наследуются от основного SFTP-сервера. Пароли резервных адресов хранятся только в переносимом зашифрованном виде.",
                Dock = DockStyle.Fill, ForeColor = Color.FromArgb(70, 70, 70), AutoEllipsis = true
            };
            layout.Controls.Add(note, 0, 1);
            layout.SetColumnSpan(note, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var ok = new Button { Text = "Готово", Width = 100, Height = 28, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
            layout.Controls.Add(buttons, 0, 2); layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout); AcceptButton = ok; CancelButton = cancel;
        }

        private static void AddAction(TableLayoutPanel panel, string text, Action action, int row)
        {
            var button = new Button { Text = text, Dock = DockStyle.Fill, Margin = new Padding(3) };
            button.Click += (s, e) => action();
            panel.Controls.Add(button, 0, row);
        }

        private void RefreshList(int selected = 0)
        {
            _list.Items.Clear();
            for (int i = 0; i < _endpoints.Count; i++) _list.Items.Add(new EndpointItem(i + 1, _endpoints[i]));
            if (_list.Items.Count > 0) _list.SelectedIndex = Math.Max(0, Math.Min(selected, _list.Items.Count - 1));
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            int index = _list.SelectedIndex;
            foreach (Control control in ((TableLayoutPanel)_list.Parent.Controls[1]).Controls)
            {
                if (control is Button button)
                {
                    if (button.Text == "Изменить…" || button.Text == "Проверить" || button.Text == "Удалить") button.Enabled = index >= 0;
                    if (button.Text == "Выше") button.Enabled = index > 0;
                    if (button.Text == "Ниже") button.Enabled = index >= 0 && index < _endpoints.Count - 1;
                }
            }
        }

        private void AddEndpoint()
        {
            if (_endpoints.Count >= 7)
            {
                MessageBox.Show(this, "Можно настроить не более семи резервных адресов.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var editor = new SftpEndpointEditorForm(_primary, null, _username, _password, _masterOverride, _masterHint, _trustHost))
            {
                if (editor.ShowDialog(this) != DialogResult.OK) return;
                SftpEndpoint endpoint = editor.ResultEndpoint!;
                if (IsDuplicate(endpoint, -1)) return;
                if (!StorePendingPassword(endpoint, editor.PendingPassword)) return;
                _endpoints.Add(endpoint);
                RefreshList(_endpoints.Count - 1);
            }
        }

        private void EditEndpoint()
        {
            int index = _list.SelectedIndex;
            if (index < 0) return;
            SftpEndpoint old = _endpoints[index];
            using (var editor = new SftpEndpointEditorForm(_primary, old, _username, _password, _masterOverride, _masterHint, _trustHost))
            {
                if (editor.ShowDialog(this) != DialogResult.OK) return;
                SftpEndpoint endpoint = editor.ResultEndpoint!;
                if (IsDuplicate(endpoint, index)) return;
                if (!StorePendingPassword(endpoint, editor.PendingPassword)) return;
                _endpoints[index] = endpoint;
                RefreshList(index);
            }
        }

        private bool IsDuplicate(SftpEndpoint endpoint, int excludedIndex)
        {
            bool duplicate = endpoint.Port == _primary.SftpPort &&
                string.Equals(endpoint.Host, _primary.SftpHost, StringComparison.OrdinalIgnoreCase);
            for (int i = 0; !duplicate && i < _endpoints.Count; i++)
                if (i != excludedIndex && _endpoints[i].Port == endpoint.Port &&
                    string.Equals(_endpoints[i].Host, endpoint.Host, StringComparison.OrdinalIgnoreCase)) duplicate = true;
            if (duplicate)
                MessageBox.Show(this, "Этот адрес уже указан как основной сервер или другой резервный адрес.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            return duplicate;
        }

        private bool StorePendingPassword(SftpEndpoint endpoint, string pendingPassword)
        {
            if (pendingPassword.Length == 0) return true;
            string? master = _masterOverride ?? SftpCredentialStore.GetLocalMasterPassword();
            if (master == null)
            {
                if (_hasPortableCredentials)
                {
                    MessageBox.Show(this, "Сначала разблокируйте сохранённые переносимые учётные данные или задайте мастер-пароль в настройках. Это нужно, чтобы пароли всех SFTP-адресов использовали один мастер-пароль.",
                        "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                master = MasterPasswordEntryForm.Prompt(this, _masterHint,
                    "Задайте мастер-пароль для шифрования пароля резервного сервера.");
                if (master == null) return false;
            }
            endpoint.PasswordEncrypted = PortableCredentialCrypto.Encrypt(pendingPassword, master);
            SftpCredentialStore.SaveLocalMasterPassword(master);
            MasterPasswordUsed = master;
            return true;
        }

        private void TestSelected()
        {
            int index = _list.SelectedIndex;
            if (index < 0) return;
            SftpEndpoint endpoint = _endpoints[index];
            using (var editor = new SftpEndpointEditorForm(_primary, endpoint, _username, _password, _masterOverride, _masterHint, _trustHost, testOnly: true))
            {
                editor.ShowDialog(this);
                if (editor.ResultEndpoint != null && editor.ResultEndpoint.Port == endpoint.Port &&
                    string.Equals(editor.ResultEndpoint.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase))
                    _endpoints[index].HostKeyFingerprint = editor.ResultEndpoint.HostKeyFingerprint;
            }
            RefreshList(index);
        }

        private void RemoveEndpoint()
        {
            int index = _list.SelectedIndex;
            if (index < 0) return;
            if (MessageBox.Show(this, "Удалить резервный адрес «" + _endpoints[index].Host + "»?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _endpoints.RemoveAt(index);
            RefreshList(index);
        }

        private void MoveEndpoint(int delta)
        {
            int index = _list.SelectedIndex;
            int target = index + delta;
            if (index < 0 || target < 0 || target >= _endpoints.Count) return;
            SftpEndpoint value = _endpoints[index];
            _endpoints[index] = _endpoints[target];
            _endpoints[target] = value;
            RefreshList(target);
        }

        private sealed class EndpointItem
        {
            private readonly int _priority;
            private readonly SftpEndpoint _endpoint;
            public EndpointItem(int priority, SftpEndpoint endpoint) { _priority = priority; _endpoint = endpoint; }
            public override string ToString()
            {
                string user = string.IsNullOrWhiteSpace(_endpoint.Username) ? "основной логин" : _endpoint.Username!;
                string path = string.IsNullOrWhiteSpace(_endpoint.RemotePath) ? "основной путь" : _endpoint.RemotePath!;
                return _priority + ". " + _endpoint.Host + ":" + _endpoint.Port + "  |  " + user + "  |  " + path;
            }
        }
    }

    internal sealed class SftpEndpointEditorForm : Form
    {
        private readonly Destination _primary;
        private readonly SftpEndpoint? _original;
        private readonly string _primaryUsername;
        private readonly string _primaryPassword;
        private readonly string? _masterOverride;
        private readonly string? _masterHint;
        private readonly Func<SftpEndpoint, string, bool> _trustHost;
        private readonly bool _testOnly;
        private SftpEndpoint? _lastTestedEndpoint;
        private readonly TextBox _host = new TextBox();
        private readonly NumericUpDown _port = new NumericUpDown();
        private readonly TextBox _username = new TextBox();
        private readonly TextBox _password = new TextBox();
        private readonly TextBox _path = new TextBox();
        private readonly CheckBox _inheritPassword = new CheckBox { Text = "Использовать пароль основного сервера", AutoSize = true };
        public SftpEndpoint? ResultEndpoint { get; private set; }
        public string PendingPassword => _inheritPassword.Checked ? string.Empty : _password.Text;

        public SftpEndpointEditorForm(Destination primary, SftpEndpoint? endpoint, string primaryUsername, string primaryPassword,
            string? masterOverride, string? masterHint, Func<SftpEndpoint, string, bool> trustHost, bool testOnly = false)
        {
            _primary = primary.Clone(); _original = endpoint?.Clone(); _primaryUsername = primaryUsername;
            _primaryPassword = primaryPassword; _masterOverride = masterOverride; _masterHint = masterHint;
            _trustHost = trustHost; _testOnly = testOnly;
            Text = endpoint == null ? "Новый резервный SFTP-сервер" : "Параметры резервного SFTP-сервера";
            StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false; ClientSize = new Size(590, 315);
            Font = new Font("Segoe UI", 9F); BuildLayout(); LoadValues();
        }

        private void BuildLayout()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            AddRow(layout, 0, "Адрес:", _host);
            _port.Minimum = 1; _port.Maximum = 65535; _port.Width = 120; AddRow(layout, 1, "Порт:", _port);
            AddRow(layout, 2, "Логин (необязательно):", _username);
            _password.UseSystemPasswordChar = true; AddRow(layout, 3, "Пароль:", _password);
            AddRow(layout, 4, "Удалённый путь:", _path);
            layout.Controls.Add(_inheritPassword, 1, 5);
            _inheritPassword.CheckedChanged += (s, e) => { _password.Enabled = !_inheritPassword.Checked; if (_inheritPassword.Checked) _password.Clear(); };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var ok = new Button { Text = _testOnly ? "Закрыть" : "Сохранить", Width = 100, Height = 28 };
            ok.Click += (s, e) => { if (_testOnly) { DialogResult = DialogResult.Cancel; Close(); } else Save(); };
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            var test = new Button { Text = "Проверить подключение", Width = 170, Height = 28 }; test.Click += (s, e) => TestConnection();
            buttons.Controls.Add(ok); buttons.Controls.Add(cancel); buttons.Controls.Add(test);
            layout.Controls.Add(buttons, 0, 6); layout.SetColumnSpan(buttons, 2); Controls.Add(layout); AcceptButton = ok; CancelButton = cancel;
        }

        private static void AddRow(TableLayoutPanel panel, int row, string title, Control control)
        {
            control.Dock = DockStyle.Fill;
            panel.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            panel.Controls.Add(control, 1, row);
        }

        private void LoadValues()
        {
            _host.Text = _original?.Host ?? string.Empty; _port.Value = _original != null && _original.Port >= 1 && _original.Port <= 65535 ? _original.Port : _primary.SftpPort;
            _username.Text = _original?.Username ?? string.Empty; _path.Text = _original?.RemotePath ?? string.Empty;
            _password.Text = string.Empty;
            _inheritPassword.Checked = string.IsNullOrWhiteSpace(_original?.PasswordEncrypted);
            _password.Enabled = !_inheritPassword.Checked;
        }

        private void Save()
        {
            string host = _host.Text.Trim(); int port = Decimal.ToInt32(_port.Value);
            if (host.Length == 0) { MessageBox.Show(this, "Укажите адрес сервера.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            SftpEndpoint endpoint = _original?.Clone() ?? new SftpEndpoint();
            if (!string.Equals(endpoint.Host, host, StringComparison.OrdinalIgnoreCase) || endpoint.Port != port) endpoint.HostKeyFingerprint = null;
            endpoint.Host = host; endpoint.Port = port; endpoint.Username = string.IsNullOrWhiteSpace(_username.Text) ? null : _username.Text.Trim();
            endpoint.RemotePath = string.IsNullOrWhiteSpace(_path.Text) ? null : _path.Text.Trim();
            if (_inheritPassword.Checked) endpoint.PasswordEncrypted = null;
            if (_lastTestedEndpoint != null && _lastTestedEndpoint.Port == port &&
                string.Equals(_lastTestedEndpoint.Host, host, StringComparison.OrdinalIgnoreCase))
                endpoint.HostKeyFingerprint = _lastTestedEndpoint.HostKeyFingerprint;
            ResultEndpoint = endpoint; DialogResult = DialogResult.OK; Close();
        }

        private void TestConnection()
        {
            try
            {
                string host = _host.Text.Trim();
                if (host.Length == 0) throw new InvalidOperationException("Укажите адрес сервера.");
                SftpEndpoint endpoint = _original?.Clone() ?? new SftpEndpoint();
                endpoint.Host = host; endpoint.Port = Decimal.ToInt32(_port.Value);
                endpoint.Username = string.IsNullOrWhiteSpace(_username.Text) ? null : _username.Text.Trim();
                endpoint.RemotePath = string.IsNullOrWhiteSpace(_path.Text) ? null : _path.Text.Trim();
                if (!string.Equals(endpoint.Host, _original?.Host, StringComparison.OrdinalIgnoreCase) || endpoint.Port != (_original?.Port ?? -1)) endpoint.HostKeyFingerprint = null;
                string user = endpoint.Username ?? _primaryUsername;
                string password = _primaryPassword;
                if (_password.Text.Length > 0) password = _password.Text;
                else if (!_inheritPassword.Checked && !string.IsNullOrWhiteSpace(endpoint.PasswordEncrypted))
                {
                    string? master = _masterOverride ?? SftpCredentialStore.GetLocalMasterPassword();
                    if (master == null) master = MasterPasswordEntryForm.Prompt(this, _masterHint);
                    if (master == null) return;
                    password = PortableCredentialCrypto.Decrypt(endpoint.PasswordEncrypted!, master);
                    SftpCredentialStore.SaveLocalMasterPassword(master);
                }
                if (string.IsNullOrWhiteSpace(user)) throw new InvalidOperationException("Укажите логин или сохраните его в основном SFTP-подключении.");

                Destination testDestination = _primary.Clone();
                testDestination.SftpHost = host; testDestination.SftpPort = endpoint.Port;
                testDestination.SftpRemotePath = endpoint.RemotePath ?? _primary.SftpRemotePath;
                testDestination.SftpHostKeyFingerprint = endpoint.HostKeyFingerprint;
                testDestination.SftpFallbacks = new List<SftpEndpoint>();
                var profile = new SftpEndpointProfile(new SftpEndpoint { Host = host, Port = endpoint.Port, HostKeyFingerprint = endpoint.HostKeyFingerprint, IsPrimary = true },
                    user, password, testDestination.SftpRemotePath ?? string.Empty);
                SftpConnectionTestReport report = SftpTransferService.TestConnectionDetailed(testDestination, user, password, _trustHost, new[] { profile });
                endpoint.HostKeyFingerprint = testDestination.SftpHostKeyFingerprint;
                if (_original != null) _original.HostKeyFingerprint = endpoint.HostKeyFingerprint;
                ResultEndpoint = endpoint;
                _lastTestedEndpoint = endpoint.Clone();
                string text = FormatReport(report);
                if (report.DirectoryMissing && report.ConnectionSucceeded &&
                    MessageBox.Show(this, text + "\r\n\r\nСоздать удалённую папку и отсутствующие родительские каталоги?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    SftpTransferService.CreateRemoteDirectory(testDestination, user, password, _trustHost);
                    report = SftpTransferService.TestConnectionDetailed(testDestination, user, password, _trustHost, new[] { profile });
                }
                bool passed = report.ConnectionSucceeded && report.DirectoryExists && report.DirectoryReadable && report.DirectoryWritable;
                MessageBox.Show(this, FormatReport(report), "Проверка резервного SFTP", MessageBoxButtons.OK,
                    passed ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                if (!_testOnly && ResultEndpoint != null) ResultEndpoint.HostKeyFingerprint = endpoint.HostKeyFingerprint;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось проверить сервер:\r\n" + ex.Message, "Проверка резервного SFTP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string FormatReport(SftpConnectionTestReport report)
        {
            return "Подключение: " + report.ConnectionMessage + "\r\n" +
                   "Папка: " + report.DirectoryMessage + "\r\n" +
                   "Чтение: " + report.ReadMessage + "\r\n" +
                   "Запись: " + report.WriteMessage;
        }
    }
}
