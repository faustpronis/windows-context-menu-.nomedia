using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    /// <summary>
    /// Answers the three as-user verbs.
    ///
    /// The working directory is always the folder holding the clicked file, which is what the
    /// request asked for: a program started as another user still finds itself in the folder that
    /// was open. "Open" relies on cmd start, so the association that Windows picks is the one of
    /// the target account, not of the caller. Built-in accounts cannot be logged on with a
    /// password, so they are started by copying a token, and that needs elevation.
    /// </summary>
    internal static class AsUserService
    {
        public static int Run(ParsedCommand command, bool allowElevation)
        {
            string sid = command.Folder ?? string.Empty;
            string action = command.Value ?? string.Empty;
            if (command.Items.Count == 0 || string.IsNullOrWhiteSpace(sid))
            {
                ShowError("Не указано, кого запускать и над каким файлом.");
                return 2;
            }

            if (!AsUserNative.TryReadSid(sid, out SecurityIdentifier target))
            {
                ShowError("Не удалось разобрать идентификатор учётной записи: " + sid);
                return 2;
            }

            string path = command.Items[0];
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                ShowError("Объект не найден: " + path);
                return 2;
            }

            string workingDirectory = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? Environment.CurrentDirectory;

            string program;
            string arguments;
            switch (action)
            {
                case AsUserMenuLayout.RunAsCommand:
                    program = path;
                    arguments = string.Empty;
                    break;
                case AsUserMenuLayout.OpenAsCommand:
                    // cmd start keeps the shell's own resolution, so the target account's
                    // associations and its own default browser or editor decide.
                    program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                    arguments = "/d /c start \"\" \"" + path + "\"";
                    break;
                case AsUserMenuLayout.OpenAsWithCommand:
                    AssociatedApp? app = AsUserSettings.Resolve(command.Items.Count > 1 ? command.Items[1] : string.Empty);
                    if (app == null)
                    {
                        ShowError("Программа не найдена в списке «Открыть иным пользователем как». "
                                  + "Добавьте её заново: FolderTools.exe asuser-apps add \"<путь>\".");
                        return 2;
                    }

                    program = app.ExecutablePath;
                    arguments = "\"" + path + "\"";
                    break;
                default:
                    ShowError("Неизвестное действие: " + action);
                    return 2;
            }

            return Launch(target, program, arguments, workingDirectory, allowElevation);
        }

        private static int Launch(SecurityIdentifier target, string program, string arguments,
            string workingDirectory, bool allowElevation)
        {
            UserAccountKind kind = UserAccount.ClassifySid(target.Value, CurrentSid(), null);

            if (kind == UserAccountKind.Current)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = program,
                        Arguments = arguments,
                        WorkingDirectory = workingDirectory,
                        UseShellExecute = true
                    });
                    return 0;
                }
                catch (Exception ex)
                {
                    ShowError("Не удалось запустить: " + ex.Message);
                    return 2;
                }
            }

            if (kind == UserAccountKind.Regular)
            {
                return LaunchWithCredentials(target, program, arguments, workingDirectory);
            }

            if (AsUserNative.LaunchWithCopiedToken(target, program, arguments, workingDirectory, out string tokenError))
            {
                return 0;
            }

            // UAC on means the split token cannot copy a system token even for an administrator.
            // The scheduled task does it instead, so the verb stays prompt-free once installed.
            if (AsUserNative.UserAccountControlEnabled && AsUserBroker.IsAvailable())
            {
                if (AsUserBroker.Submit(target.Value, program, arguments, workingDirectory, out string brokerError))
                {
                    return 0;
                }

                tokenError = tokenError + "\r\n\r\nБрокер: " + brokerError;
                ShowError("Не удалось запустить от имени " + AsUserNative.Describe(target)
                          + ".\r\n\r\n" + tokenError);
                return 2;
            }

            if (allowElevation && !AsUserNative.IsElevated)
            {
                // UAC off makes this silent; with UAC on it is the single consent prompt that then
                // runs the copy-the-token path in the elevated instance.
                if (RelaunchElevated(target, program, arguments, workingDirectory))
                {
                    return 0;
                }
            }

            ShowError("Не удалось запустить от имени " + AsUserNative.Describe(target) + ".\r\n\r\n" + tokenError);
            return 2;
        }

        private static int LaunchWithCredentials(SecurityIdentifier target, string program, string arguments,
            string workingDirectory)
        {
            string qualified = AsUserNative.Describe(target);
            AsUserNative.SplitQualified(qualified, out string domain, out string user);

            UserAccount? known = null;
            foreach (UserAccount account in UserAccountEnumerator.Collect())
            {
                if (account.Sid.Equals(target.Value, StringComparison.OrdinalIgnoreCase))
                {
                    known = account;
                    break;
                }
            }

            string? password = null;
            if (known == null || known.HasPassword)
            {
                if (!AsUserNative.PromptForCredentials(qualified, out string prompted, out string? promptedDomain, out password))
                {
                    return 0;
                }

                if (!string.IsNullOrWhiteSpace(prompted) && !prompted.Equals(user, StringComparison.OrdinalIgnoreCase))
                {
                    AsUserNative.SplitQualified(prompted.Contains("\\") ? prompted : domain + "\\" + prompted,
                        out domain, out user);
                }

                if (!string.IsNullOrWhiteSpace(promptedDomain))
                {
                    domain = promptedDomain;
                }
            }

            if (AsUserNative.LaunchWithLogon(user, domain, password, program, arguments, workingDirectory, out string error))
            {
                return 0;
            }

            ShowError("Не удалось запустить от имени " + domain + "\\" + user + ".\r\n\r\n" + error);
            return 2;
        }

        private static bool RelaunchElevated(SecurityIdentifier target, string program, string arguments,
            string workingDirectory)
        {
            try
            {
                string exe = Application.ExecutablePath;
                string requestFile = WriteRequest(target, program, arguments, workingDirectory);
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "asuser-execute \"" + requestFile + "\"",
                    Verb = "runas",
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Запуск с повышением", ex);
                return false;
            }
        }

        /// <summary>
        /// The elevated instance cannot inherit our command line quoting safely, so the request goes
        /// through a one-shot file the caller writes and the elevated reader deletes.
        /// </summary>
        private static string WriteRequest(SecurityIdentifier target, string program, string arguments, string workingDirectory)
        {
            string folder = Path.Combine(Path.GetTempPath(), "FolderTools");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "asuser-" + Guid.NewGuid().ToString("N") + ".request");
            File.WriteAllText(file, target.Value + "\n" + program + "\n" + arguments + "\n" + workingDirectory,
                new System.Text.UTF8Encoding(false));
            return file;
        }

        /// <summary>Used by the broker: no elevation retry, no further relaunch.</summary>
        public static int ExecuteDirect(SecurityIdentifier target, string program, string arguments,
            string workingDirectory, out string error)
        {
            bool ok = AsUserNative.LaunchWithCopiedToken(target, program, arguments, workingDirectory, out error);
            return ok ? 0 : 2;
        }

        public static int ExecuteRequest(string requestFile)
        {
            try
            {
                string[] lines = File.ReadAllLines(requestFile);
                File.Delete(requestFile);
                if (lines.Length < 4 || !AsUserNative.TryReadSid(lines[0], out SecurityIdentifier target))
                {
                    ShowError("Файл запроса повреждён.");
                    return 2;
                }

                return Launch(target, lines[1], lines[2], lines[3], false);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
                return 2;
            }
        }

        private static string? CurrentSid()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    return identity.User?.Value;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void ShowError(string message)
        {
            if (ConsoleSupport.TryAttach())
            {
                Console.Error.WriteLine(message);
                return;
            }

            ErrorDialog.Show(null, message, "FolderTools");
        }
    }
}
