using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    internal static class AppLogger
    {
        public const string FileName = "FolderTools.log";
        private const long MaxBytes = 1024 * 1024;
        private static readonly object Sync = new object();
        private static readonly Regex SecretAssignment = new Regex(
            "(?i)(password|passwd|pass|token|secret|client_secret|access_key)\\s*[:=]\\s*(\\\"[^\\\"]*\\\"|'[^']*'|[^,;\\s]+)",
            RegexOptions.Compiled);

        public static void Error(string context, Exception exception)
        {
            try
            {
                if (!AppConfig.LogErrors) return;
                string message = SecretAssignment.Replace(exception.Message ?? string.Empty, "$1=[REDACTED]");
                if (message.Length > 12000) message = message.Substring(0, 12000) + "…[обрезано]";
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                    + " [ERROR] " + context + " (" + exception.GetType().Name + "): " + message;
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);
                byte[] bytes = new UTF8Encoding(false).GetBytes(line + Environment.NewLine);
                lock (Sync)
                {
                    if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > MaxBytes)
                    {
                        string rotated = path + ".1";
                        if (File.Exists(rotated)) File.Delete(rotated);
                        File.Move(path, rotated);
                    }
                    using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                        stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception)
            {
                // Logging is optional and must never interfere with the operation.
            }
        }
    }

    internal static class ErrorDialog
    {
        public static void Show(IWin32Window? owner, string message, string title)
        {
            using (var form = new Form
            {
                Text = title,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = true,
                ShowInTaskbar = false,
                ClientSize = new System.Drawing.Size(680, 360),
                MinimumSize = new System.Drawing.Size(480, 250),
                Font = new System.Drawing.Font("Segoe UI", 9F)
            })
            {
                var text = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = true,
                    Text = message
                };
                var buttons = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    Height = 44,
                    FlowDirection = FlowDirection.RightToLeft,
                    Padding = new Padding(8)
                };
                var close = new Button { Text = "Закрыть", Width = 90, DialogResult = DialogResult.OK };
                var copy = new Button { Text = "Копировать", Width = 100 };
                copy.Click += (sender, args) =>
                {
                    try { Clipboard.SetText(text.Text); }
                    catch (Exception ex) { MessageBox.Show(form, "Не удалось скопировать текст: " + ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                };
                buttons.Controls.Add(close);
                buttons.Controls.Add(copy);
                form.Controls.Add(text);
                form.Controls.Add(buttons);
                form.AcceptButton = close;
                if (owner == null) form.ShowDialog();
                else form.ShowDialog(owner);
            }
        }
    }
}
