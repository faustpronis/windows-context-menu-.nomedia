using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace FolderTools.App
{
    internal sealed class RemoteProviderCatalogForm : Form
    {
        private readonly TextBox _filter = new TextBox();
        private readonly ListBox _providers = new ListBox();
        private readonly List<RemoteProviderInfo> _allProviders;
        private readonly Button _select = new Button();

        public RemoteProviderCatalogForm(string engineName, IEnumerable<RemoteProviderInfo> providers)
        {
            _allProviders = (providers ?? Enumerable.Empty<RemoteProviderInfo>()).ToList();
            Text = engineName + " — поддерживаемые backend-ы (" + _allProviders.Count + ")";
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = true;
            ShowInTaskbar = false;
            ClientSize = new Size(700, 500);
            Font = new Font("Segoe UI", 9F);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(10)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

            var label = new Label { Text = "Фильтр backend-ов:", Dock = DockStyle.Fill };
            _filter.Dock = DockStyle.Fill;
            _filter.TextChanged += (s, e) => Reload();
            _providers.Dock = DockStyle.Fill;
            _providers.IntegralHeight = false;
            _providers.HorizontalScrollbar = true;
            _providers.DoubleClick += (s, e) => AcceptSelection();
            _providers.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    AcceptSelection();
                }
            };
            Reload();

            var footer = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Выберите хранилище и нажмите «Настроить»; далее FolderTools проведёт по вопросам выбранного backend-а.",
                ForeColor = Color.FromArgb(80, 80, 80),
                Padding = new Padding(0, 7, 0, 0)
            };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false
            };
            _select.Text = "Настроить выбранный";
            _select.Width = 155;
            _select.Height = 28;
            _select.Click += (s, e) => AcceptSelection();
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(_select);
            layout.Controls.Add(label, 0, 0);
            layout.Controls.Add(_filter, 0, 1);
            layout.Controls.Add(_providers, 0, 2);
            layout.Controls.Add(footer, 0, 3);
            layout.Controls.Add(buttons, 0, 4);
            Controls.Add(layout);
            AcceptButton = _select;
            CancelButton = cancel;
            _providers.SelectedIndexChanged += (s, e) => _select.Enabled = _providers.SelectedItem != null;
        }

        public RemoteProviderInfo? SelectedProvider => _providers.SelectedItem as RemoteProviderInfo;

        private void AcceptSelection()
        {
            if (SelectedProvider == null) return;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void Reload()
        {
            string filter = (_filter.Text ?? string.Empty).Trim();
            _providers.BeginUpdate();
            _providers.Items.Clear();
            foreach (RemoteProviderInfo provider in _allProviders.Where(item =>
                         filter.Length == 0 || item.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                         item.Description.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                _providers.Items.Add(provider);
            }
            _providers.EndUpdate();
            if (_providers.Items.Count > 0) _providers.SelectedIndex = 0;
            _select.Enabled = _providers.SelectedItem != null;
        }
    }

    internal sealed class RemoteConfigPasswordForm : Form
    {
        private readonly TextBox _password = new TextBox();

        public RemoteConfigPasswordForm(string engineName)
        {
            Text = "Пароль конфигурации " + engineName;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(430, 135);
            Font = new Font("Segoe UI", 9F);

            var note = new Label
            {
                Dock = DockStyle.Top,
                Height = 48,
                Text = "Если файл конфигурации rclone зашифрован, введите его пароль. " +
                       "Пустое поле подходит для незашифрованной конфигурации.",
                Padding = new Padding(0, 0, 0, 5)
            };
            _password.Dock = DockStyle.Top;
            _password.UseSystemPasswordChar = true;
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 38,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false
            };
            var ok = new Button { Text = "Продолжить", Width = 100, Height = 28, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Отмена", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(_password);
            Controls.Add(buttons);
            Controls.Add(note);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public string Password => _password.Text;
    }
}
