using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                WorkDirectoryMigration.MigrateLegacyDirectories(AppDomain.CurrentDomain.BaseDirectory);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Миграция рабочих папок", ex);
                ErrorDialog.Show(null, "Не удалось завершить перенос рабочих папок FolderTools в FolderTools-wd. " +
                          "Перенос можно повторить после закрытия программы и проверки прав доступа.\r\n\r\n" + ex.Message, "FolderTools");
                return 2;
            }

            ParsedCommand command = CommandLine.Parse(args);
            try
            {
                if (command.Kind != CommandKind.Install
                    && command.Kind != CommandKind.Uninstall
                    && command.Kind != CommandKind.Version
                    && command.Kind != CommandKind.Help)
                {
                    ContextMenuInstaller.EnsureInstalled();
                }
                return Run(command);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Необработанная ошибка", ex);
                ErrorDialog.Show(null, ex.Message, "FolderTools");
                return 2;
            }
        }

        private static int Run(ParsedCommand command)
        {
            switch (command.Kind)
            {
                case CommandKind.Nomedia:
                    return RunNomedia(command.Folder);
                case CommandKind.ShellNew:
                    return RunShellNew(command.Folder);
                case CommandKind.Deskedit:
                    return RunDeskedit(command.Folder);
                case CommandKind.Install:
                    ContextMenuInstaller.Install();
                    Report(
                        "FolderTools " + ProductInfo.Version + " зарегистрирован в контекстном меню папок.",
                        ProductInfo.ExecutablePath + "\n" +
                        "Правый клик по папке (или по пустому месту внутри неё) → FolderTools.");
                    return 0;
                case CommandKind.Uninstall:
                    ContextMenuInstaller.Uninstall();
                    Report(
                        "FolderTools удалён из контекстного меню папок.",
                        "Если меню осталось открытым, закройте и откройте его снова.");
                    return 0;
                case CommandKind.Settings:
                    return RunSettings();
                case CommandKind.CopyTo:
                    return RunTransfer(TransferAction.Copy, command);
                case CommandKind.MoveTo:
                    return RunTransfer(TransferAction.Move, command);
                case CommandKind.SelectFolderCopy:
                case CommandKind.SelectFolderMove:
                    return RunSelectFolder(command);
                case CommandKind.CopyPaths:
                    return RunCopyPaths(command);
                case CommandKind.AsUser:
                    return AsUserService.Run(command, true);
                case CommandKind.AsUserExecute:
                    return AsUserService.ExecuteRequest(command.Items.Count > 0 ? command.Items[0] : string.Empty);
                case CommandKind.AsUserBroker:
                    return AsUserBroker.Dispatch(command);
                case CommandKind.AsUserApps:
                    return RunAsUserApps(command);
                case CommandKind.SetDeskEdit:
                    ContextMenuInstaller.SetDeskEditPath(command.Value);
                    Report("Путь к DeskEdit сохранён.", command.Value);
                    return 0;
                case CommandKind.Version:
                    Report(ProductInfo.VersionText, ProductInfo.ExecutablePath);
                    return 0;
                case CommandKind.Help:
                    ShowInfo(CommandLine.HelpText);
                    return 0;
                default:
                    ShowError("Неизвестная команда. " + CommandLine.HelpText);
                    return 2;
            }
        }

        /// <summary>
        /// Writes to the calling console when there is one, otherwise shows a dialog:
        /// the same command is used both from a shell and from Explorer.
        /// </summary>
        public static void Report(string message, string? detail = null)
        {
            string text = string.IsNullOrWhiteSpace(detail) ? message : message + "\n" + detail;
            if (ConsoleSupport.TryAttach())
            {
                Console.WriteLine(text);
                return;
            }

            ShowInfo(text);
        }

        private static int RunSettings()
        {
            return SettingsWindowCoordinator.Run(() =>
            {
                using (var form = new SettingsForm())
                {
                    form.ShowDialog();
                }

                return 0;
            });
        }

        /// <summary>
        /// Catalog maintenance until the settings window grows a page for it:
        /// asuser-apps list | add "&lt;путь&gt;" [метка] | remove &lt;id&gt; | extensions [.exe;.bat]
        /// </summary>
        private static int RunAsUserApps(ParsedCommand command)
        {
            string action = (command.Value ?? "list").Trim().ToLowerInvariant();
            switch (action)
            {
                case "add":
                    if (command.Items.Count == 0)
                    {
                        ShowError("Укажите путь к программе: FolderTools.exe asuser-apps add \"C:\\App\\app.exe\" [метка]");
                        return 2;
                    }

                    AsUserSettings.AddApp(command.Items[0], command.Items.Count > 1 ? command.Items[1] : null);
                    ContextMenuInstaller.RefreshMenu();
                    Report("Программа добавлена в «Открыть иным пользователем как».", command.Items[0]);
                    return 0;
                case "remove":
                    if (command.Items.Count == 0 || !AsUserSettings.RemoveApp(command.Items[0]))
                    {
                        ShowError("Такой программы нет в списке: " + (command.Items.Count > 0 ? command.Items[0] : "(не указано)"));
                        return 2;
                    }

                    ContextMenuInstaller.RefreshMenu();
                    Report("Программа удалена из списка.", command.Items[0]);
                    return 0;
                case "extensions":
                    if (command.Items.Count == 0)
                    {
                        Report("Расширения «Запустить как…»:", string.Join(" ", AsUserSettings.Extensions()));
                        return 0;
                    }

                    AsUserSettings.SetExtensions(command.Items[0].Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                    ContextMenuInstaller.RefreshMenu();
                    Report("Расширения обновлены:", string.Join(" ", AsUserSettings.Extensions()));
                    return 0;
                default:
                    var lines = new System.Text.StringBuilder();
                    foreach (var app in AsUserSettings.Apps())
                    {
                        lines.AppendLine(app.Id + "  " + app.Label + "  " + app.ExecutablePath);
                    }

                    foreach (var account in UserAccountEnumerator.Collect())
                    {
                        lines.AppendLine(account.Sid + "  " + account.DisplayName + "  " + account.Kind
                            + (account.NeedsCredentialPrompt ? "  пароль" : string.Empty));
                    }

                    Report("Каталог программ и учётных записей:", lines.ToString().TrimEnd());
                    return 0;
            }
        }

        private static int RunCopyPaths(ParsedCommand command)
        {
            if (command.Items.Count == 0)
            {
                ShowError("Не выбраны файлы или папки для копирования пути.");
                return 2;
            }

            try
            {
                CopyPathsService.EnqueueAndCopy(command.Items);
                return 0;
            }
            catch (Exception ex)
            {
                ShowError("Не удалось скопировать пути в буфер обмена:\n" + ex.Message);
                return 3;
            }
        }

        /// <summary>
        /// Routes one selected item to the folder behind the chosen destination.
        ///
        /// The shell runs the verb once per selected item, so each invocation carries a
        /// single path. Nothing is shown on success: the file simply appears in the
        /// target folder, which is the whole point of the menu item.
        /// </summary>
        private static int RunTransfer(TransferAction action, ParsedCommand command)
        {
            if (string.IsNullOrWhiteSpace(command.Folder))
            {
                ShowError("Не указан получатель.");
                return 2;
            }

            if (command.Items.Count == 0)
            {
                ShowError("Не выбраны файлы или папки.");
                return 2;
            }

            FolderToolsSettings settings = ContextMenuInstaller.LoadSettings();
            Destination? destination = settings.Destinations
                .FirstOrDefault(d => string.Equals(d.Id, command.Folder, StringComparison.OrdinalIgnoreCase));
            if (destination == null)
            {
                ShowError("Выбранное назначение не найдено в настройках.");
                return 3;
            }

            string? rejection = TransferRequestValidator.Validate(
                destination,
                command.Items,
                path => Directory.Exists(path));

            if (rejection != null)
            {
                ShowError(rejection);
                return 3;
            }

            if (destination.Type == DestinationType.Cloud)
            {
                return RunCloudTransfer(action, destination, command.Items);
            }

            if (destination.Type == DestinationType.Sftp)
            {
                return RunSftpTransfer(action, destination, settings, command.Items);
            }

            var service = new TransferService();
            TransferResult result = service.Transfer(action, destination.Path, command.Items);

            if (result.HasErrors)
            {
                string verb = action == TransferAction.Copy ? "скопировать" : "переместить";
                ShowError(
                    "Не удалось " + verb + " часть объектов в «" + destination.DisplayName + "»:\n\n" +
                    string.Join("\n", result.Errors));
                return 4;
            }

            return 0;
        }

        private static int RunCloudTransfer(TransferAction action, Destination destination, System.Collections.Generic.IReadOnlyList<string> items)
        {
            RemoteEngine engine = string.Equals(destination.CloudEngine, "bclone", StringComparison.OrdinalIgnoreCase) ? RemoteEngine.Bclone : RemoteEngine.Rclone;
            return RunCloudTransferWithoutConfigPassword(action, destination, items, engine);
        }

        private static int RunCloudTransferWithoutConfigPassword(
            TransferAction action,
            Destination destination,
            System.Collections.Generic.IReadOnlyList<string> items,
            RemoteEngine engine)
        {
            try
            {
                var service = new CloudTransferService();
                SftpTransferProgressForm dialog = null!;
                SftpConflictPolicy? selectedConflictPolicy = null;
                using (dialog = new SftpTransferProgressForm((progress, token) => service.Transfer(destination, action, items, null,
                    target => dialog.InvokeOnUi<SftpConflictPolicy?>(() =>
                    {
                        if (selectedConflictPolicy.HasValue) return selectedConflictPolicy;
                        if (!CloudTransferOptionsForm.TryShow(dialog, target, out SftpConflictPolicy selected)) return null;
                        selectedConflictPolicy = selected;
                        return selected;
                    }), progress, token), "Облако — передача файлов"))
                {
                    dialog.ShowDialog();
                }
                if (dialog.Failure != null)
                {
                    ShowError("Ошибка облачной передачи через " + (engine == RemoteEngine.Rclone ? "rclone" : "bclone") + ":\n\n" + dialog.Failure.Message);
                    return 4;
                }
                SftpTransferResult result = dialog.Result ?? new SftpTransferResult(Array.Empty<string>(), new[] { "Передача не вернула результат." }, false, 0);
                ShowTransferResult(result, destination, action, engine == RemoteEngine.Rclone ? "rclone" : "bclone");
                return result.HasErrors ? 4 : result.Cancelled ? 6 : 0;
            }
            catch (Exception ex)
            {
                ShowError("Ошибка облачной передачи в «" + destination.DisplayName + "»:\n\n" + ex.Message);
                return 4;
            }
        }

        private static int RunSftpTransfer(
            TransferAction action,
            Destination destination,
            FolderToolsSettings settings,
            System.Collections.Generic.IReadOnlyList<string> items,
            SftpTransferOptions? inlineOptions = null,
            bool overrideFallbackPaths = false)
        {
            SftpCredentialLookup credentials;
            try
            {
                credentials = SftpCredentialStore.GetForUse(destination, settings.MasterPasswordHint, null);
            }
            catch (Exception ex)
            {
                ShowError("Не удалось прочитать защищённые учётные данные SFTP:\n" + ex.Message);
                return 5;
            }

            if (credentials.State != SftpCredentialState.Available)
            {
                string reason = credentials.State == SftpCredentialState.NeedsReentry
                    ? "Не удалось разблокировать переносимый пароль SFTP. Проверьте мастер-пароль или задайте пароль в настройках этой папки."
                    : "Для этой SFTP-папки ещё не задан пароль.";
                ShowError(reason + "\n\nОткройте FolderTools → Настройки… и измените параметры SFTP-папки.");
                return 5;
            }

            System.Collections.Generic.List<SftpEndpointProfile> endpointProfiles;
            try
            {
                endpointProfiles = SftpCredentialStore.ResolveEndpointProfiles(destination, credentials, settings.MasterPasswordHint, null);
                if (overrideFallbackPaths)
                    endpointProfiles = endpointProfiles.Select(p => new SftpEndpointProfile(p.Endpoint, p.Username, p.Password, destination.SftpRemotePath ?? string.Empty)).ToList();
            }
            catch (Exception ex)
            {
                ShowError("Не удалось разблокировать учётные данные резервного SFTP-сервера:\n" + ex.Message);
                return 5;
            }

            SftpParentMetadata? parentMetadata = null;
            string? metadataError = null;
            if (inlineOptions == null)
            {
                try
                {
                    using (SftpDirectoryBrowserSession session = SftpTransferService.OpenDirectoryBrowser(destination,
                        credentials.Username ?? string.Empty, credentials.Password ?? string.Empty,
                        (endpoint, fingerprint) => ConfirmAndRememberSftpHostKey(endpoint, fingerprint, destination, settings),
                        endpointProfiles))
                    {
                        parentMetadata = session.GetDirectoryMetadata(session.BaseRemotePath);
                    }
                }
                catch (Exception ex) { metadataError = ex.Message; }
            }
            SftpTransferOptions transferOptions;
            if (inlineOptions != null)
            {
                transferOptions = inlineOptions;
            }
            else
            {
                var initialOptions = new SftpTransferOptions { FileMode = destination.SftpChmodMode ?? "0644" };
                if (!SftpTransferOptionsForm.TryShow(null, initialOptions, destination.SftpBookmarks, parentMetadata, metadataError,
                    out transferOptions))
                    return 0;
            }

            try
            {
                var service = new SftpTransferService();
                SftpTransferProgressForm dialog = null!;
                SftpConflictPolicy? selectedConflictPolicy = null;
                using (dialog = new SftpTransferProgressForm((progress, cancellationToken) => service.Transfer(
                    destination,
                    action,
                    items,
                    credentials.Username ?? string.Empty,
                    credentials.Password ?? string.Empty,
                    (endpoint, fingerprint) => dialog.InvokeOnUi(() =>
                        ConfirmAndRememberSftpHostKey(endpoint, fingerprint, destination, settings, dialog)),
                    progress,
                    cancellationToken,
                    transferOptions,
                    target => dialog.InvokeOnUi<SftpConflictPolicy?>(() =>
                    {
                        if (selectedConflictPolicy.HasValue) return selectedConflictPolicy;
                        if (!CloudTransferOptionsForm.TryShow(dialog, target, out SftpConflictPolicy selected)) return null;
                        selectedConflictPolicy = selected;
                        return selected;
                    }),
                    endpointProfiles)))
                {
                    dialog.ShowDialog();
                }

                if (dialog.Failure != null)
                {
                    ShowError("Ошибка SFTP-подключения к «" + destination.DisplayName + "»:\n\n" + dialog.Failure.Message);
                    return 4;
                }

                SftpTransferResult result = dialog.Result ?? new SftpTransferResult(
                    Array.Empty<string>(), new[] { "Передача не вернула результат." }, false, 0);
                ShowSftpTransferResult(result, destination, action);
                return result.HasErrors ? 4 : (result.Cancelled ? 6 : 0);
            }
            catch (Exception ex)
            {
                ShowError("Ошибка SFTP-подключения к «" + destination.DisplayName + "»:\n\n" + ex.Message);
                return 4;
            }
        }

        private static int RunSelectFolder(ParsedCommand command)
        {
            TransferAction action = command.Kind == CommandKind.SelectFolderMove ? TransferAction.Move : TransferAction.Copy;
            if (string.IsNullOrWhiteSpace(command.Folder) || command.Items.Count == 0)
            {
                ShowError("Для выбора удалённой папки требуется выбрать получателя и хотя бы один локальный объект.");
                return 2;
            }
            FolderToolsSettings settings = ContextMenuInstaller.LoadSettings();
            Destination? destination = settings.Destinations.FirstOrDefault(d => string.Equals(d.Id, command.Folder, StringComparison.OrdinalIgnoreCase));
            if (destination == null || (destination.Type != DestinationType.Sftp && destination.Type != DestinationType.Cloud))
            {
                ShowError("Выбор папки доступен только для настроенных SFTP- или облачных получателей.");
                return 3;
            }
            if (destination.Type == DestinationType.Cloud)
            {
                return RunSelectCloudFolder(action, destination, command.Items);
            }
            SftpCredentialLookup credentials;
            try { credentials = SftpCredentialStore.GetForUse(destination, settings.MasterPasswordHint, null); }
            catch (Exception ex) { ShowError("Не удалось прочитать учётные данные SFTP:\n" + ex.Message); return 5; }
            if (credentials.State != SftpCredentialState.Available)
            {
                ShowError("Пароль SFTP недоступен. Откройте настройки FolderTools и разблокируйте подключение.");
                return 5;
            }
            System.Collections.Generic.List<SftpEndpointProfile> endpointProfiles;
            try { endpointProfiles = SftpCredentialStore.ResolveEndpointProfiles(destination, credentials, settings.MasterPasswordHint, null); }
            catch (Exception ex) { ShowError("Не удалось разблокировать учётные данные резервного SFTP-сервера:\n" + ex.Message); return 5; }
            try
            {
                Destination connection = destination.Clone();
                string selectedRemotePath;
                SftpTransferOptions selectedOptions;
                using (SftpDirectoryBrowserSession session = SftpTransferService.OpenDirectoryBrowser(connection,
                    credentials.Username ?? string.Empty, credentials.Password ?? string.Empty,
                    (endpoint, fingerprint) => ConfirmAndRememberSftpHostKey(endpoint, fingerprint, connection, settings),
                    endpointProfiles))
                using (var browser = new SftpRemoteFolderBrowserForm(session,
                    string.IsNullOrWhiteSpace(destination.SftpStartPath) ? session.BaseRemotePath : destination.SftpStartPath!, destination.SftpBookmarks))
                {
                    if (browser.ShowDialog() != DialogResult.OK) return 0;
                    selectedRemotePath = browser.SelectedPath;
                    selectedOptions = browser.SelectedOptions;
                    destination.SftpBookmarks = browser.Bookmarks.Select(b => b.Clone()).ToList();
                    destination.SftpHostKeyFingerprint = connection.SftpHostKeyFingerprint;
                    destination.SftpFallbacks = connection.SftpFallbacks;
                    ContextMenuInstaller.SaveSettings(settings);
                }
                Destination transferDestination = destination.Clone();
                transferDestination.SftpRemotePath = selectedRemotePath;
                return RunSftpTransfer(action, transferDestination, settings, command.Items, selectedOptions, overrideFallbackPaths: true);
            }
            catch (Exception ex) { ShowError("Не удалось открыть удалённый файловый менеджер:\n" + ex.Message); return 4; }
        }

        private static int RunSelectCloudFolder(
            TransferAction action,
            Destination destination,
            System.Collections.Generic.IReadOnlyList<string> items)
        {
            RemoteEngine engine = string.Equals(destination.CloudEngine, "bclone", StringComparison.OrdinalIgnoreCase)
                ? RemoteEngine.Bclone
                : RemoteEngine.Rclone;
            Destination selectedDestination;
            using (var browser = new CloudDestinationForm(engine, null, destination, selectionOnly: true))
            {
                if (browser.ShowDialog() != DialogResult.OK) return 0;
                selectedDestination = browser.Result;
            }

            return RunCloudTransferWithoutConfigPassword(
                action,
                selectedDestination,
                items,
                engine);
        }

        private static bool ConfirmAndRememberSftpHostKey(
            SftpEndpoint endpoint,
            string fingerprint,
            Destination destination,
            FolderToolsSettings settings,
            IWin32Window? owner = null)
        {
            DialogResult answer = MessageBox.Show(
                owner,
                "У этого адреса ещё не сохранён SSH-ключ. Сверьте fingerprint с администратором сервера.\n\n" +
                "Сервер: " + endpoint.Host + ":" + endpoint.Port + "\n" +
                "SHA-256: " + fingerprint + "\n\nДоверять этому ключу и сохранить его только для этого адреса?",
                "Проверка SSH-ключа сервера",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (answer != DialogResult.Yes)
            {
                return false;
            }

            if (endpoint.IsPrimary)
            {
                destination.SftpHostKeyFingerprint = fingerprint;
            }
            else
            {
                SftpEndpoint? backup = destination.SftpFallbacks.FirstOrDefault(e =>
                    e.Port == endpoint.Port && string.Equals(e.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase));
                if (backup != null)
                {
                    backup.HostKeyFingerprint = fingerprint;
                }
            }
            ContextMenuInstaller.SaveSettings(settings);
            return true;
        }

        private static void ShowSftpTransferResult(SftpTransferResult result, Destination destination, TransferAction action)
        {
            ShowTransferResult(result, destination, action, "SFTP");
        }

        private static void ShowTransferResult(SftpTransferResult result, Destination destination, TransferAction action, string provider)
        {
            string state = result.Cancelled ? "отменена" : result.HasErrors ? "завершена с ошибками" : "завершена успешно";
            string title = provider + (action == TransferAction.Copy ? "-копирование" : "-перемещение");
            string text = "Передача в «" + destination.DisplayName + "» " + state + ".\n\n" +
                          "Успешно: " + result.Completed.Count + "\n" +
                          "Пропущено: " + result.Skipped.Count + "\n" +
                          "Ошибок: " + result.Errors.Count + "\n" +
                          "Передано: " + FormatBytes(result.BytesTransferred);
            if (result.Errors.Count > 0)
            {
                text += "\n\n" + string.Join("\n", result.Errors.Take(8));
                if (result.Errors.Count > 8)
                {
                    text += "\n… и ещё " + (result.Errors.Count - 8) + " ошибок.";
                }
            }

            if (result.Skipped.Count > 0)
            {
                text += "\n\nПропущенные объекты:\n" + string.Join("\n", result.Skipped.Take(8));
                if (result.Skipped.Count > 8) text += "\n… и ещё " + (result.Skipped.Count - 8) + " объектов.";
            }

            MessageBox.Show(text, title, MessageBoxButtons.OK,
                result.HasErrors || result.Cancelled ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes + " Б";
            }
            double value = bytes;
            string[] units = { "КБ", "МБ", "ГБ", "ТБ" };
            int unit = -1;
            do
            {
                value /= 1024.0;
                unit++;
            } while (value >= 1024.0 && unit < units.Length - 1);
            return value.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " " + units[unit];
        }

        private static int RunNomedia(string? folder)
        {
            if (!TryResolveFolder(folder, out string target))
            {
                return 2;
            }

            NomediaResult result = NomediaService.Ensure(target, DateTime.Now);
            if (!AppConfig.ShowSuccess)
            {
                return 0;
            }

            switch (result.Outcome)
            {
                case NomediaOutcome.Created:
                    ShowInfo(".nomedia создан в папке:\n" + target + "\n\n" + result.Block);
                    break;
                case NomediaOutcome.Appended:
                    ShowInfo(".nomedia обновлён: добавлена запись для этой папки.\n\n" + result.Block);
                    break;
                case NomediaOutcome.AlreadyPresent:
                    ShowInfo("Запись для этой папки уже есть в .nomedia.\nИзменений не требуется.");
                    break;
            }

            return 0;
        }

        /// <summary>
        /// Turns the placeholder Explorer creates for the New menu entry into a real
        /// .nomedia. Nothing is reported on success: the entry is meant to behave like
        /// the built-in "New folder" command.
        /// </summary>
        private static int RunShellNew(string? placeholder)
        {
            if (string.IsNullOrWhiteSpace(placeholder))
            {
                ShowError("Не передан файл, созданный проводником.");
                return 2;
            }

            ShellNewService.CreateFromPlaceholder(placeholder!, DateTime.Now);
            return 0;
        }

        private static int RunDeskedit(string? folder)
        {
            if (!TryResolveFolder(folder, out string target))
            {
                return 2;
            }

            string? editor = AppConfig.ResolveDeskEdit();
            var service = new DeskeditService(new ProcessLauncher());
            DeskeditOutcome outcome = service.OpenFolder(editor, target);

            switch (outcome)
            {
                case DeskeditOutcome.Launched:
                    return 0;
                case DeskeditOutcome.EditorMissing:
                    ShowError(
                        "Не найден DeskEdit.exe (Desktop.ini Editor).\n\n" +
                        "Скачайте его и распакуйте, например, в C:\\Tools\\DeskEdit:\n" +
                        AppConfig.DeskEditDownloadPage + "\n\n" +
                        "Затем укажите путь командой:\n" +
                        "  FolderTools.exe set-deskedit \"C:\\Tools\\DeskEdit\\DeskEdit_x64.exe\"");
                    return 3;
                default:
                    ShowError("Не удалось запустить DeskEdit.exe.");
                    return 3;
            }
        }

        private static bool TryResolveFolder(string? folder, out string target)
        {
            target = PathUtil.NormalizeDriveRoot(folder);
            if (string.IsNullOrWhiteSpace(target))
            {
                ShowError("Не указана папка.\n\n" + CommandLine.HelpText);
                return false;
            }

            if (!System.IO.Directory.Exists(target))
            {
                ShowError("Папка не найдена:\n" + target);
                return false;
            }

            return true;
        }

        private static void ShowInfo(string message)
        {
            MessageBox.Show(message, "FolderTools", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static void ShowError(string message)
        {
            ErrorDialog.Show(null, message, "FolderTools");
        }
    }
}
