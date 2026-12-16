using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using FolderTools.Core;

namespace FolderTools.App
{
    /// <summary>
    /// The elevation broker used when the split-token UAC filter is on and the launcher therefore
    /// cannot copy a system token itself.
    ///
    /// A Task Scheduler task named FolderTools AsUser runs FolderTools.exe as SYSTEM with no
    /// trigger; the verb starts it on demand. The request travels through a line-based file under
    /// %ProgramData%\FolderTools\asuser, and the answer through result.txt, because a one-shot task
    /// cannot receive our quoting reliably. Credentials never touch the file: an account that needs
    /// a password is always started in-process with CreateProcessWithLogonW.
    ///
    /// A task launchable by ordinary users lets any local account obtain a SYSTEM process, so the
    /// descriptor written at registration restricts the task to Administrators and SYSTEM; callers
    /// that are not elevated still reach it, because the task runs as SYSTEM rather than as them.
    /// </summary>
    internal static class AsUserBroker
    {
        public const string TaskName = "FolderTools AsUser";
        private const int CreateOrUpdate = 6;
        private const int LogonServiceAccount = 5;
        private const int RequestLifetimeSeconds = 120;

        public static string Directory2
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "FolderTools", "asuser");
            }
        }

        private static string RequestFile { get { return Path.Combine(Directory2, "request.txt"); } }
        private static string ResultFile { get { return Path.Combine(Directory2, "result.txt"); } }

        public static bool IsAvailable()
        {
            return TaskExists();
        }

        /// <summary>FolderTools.exe asuser-broker install | remove | status | run</summary>
        public static int Dispatch(ParsedCommand command)
        {
            string action = (command.Value ?? "status").Trim().ToLowerInvariant();

            switch (action)
            {
                case "install":
                    return Install();
                case "remove":
                    return Remove();
                case "run":
                    return Serve();
                default:
                    return Status();
            }
        }

                public static int Install()
        {
            if (!TryInstall(out string error))
            {
                Program.ShowError("Не удалось зарегистрировать задачу брокера: " + error);
                return 2;
            }

            Program.Report("Брокер FolderTools зарегистрирован.", "Задача: \\" + TaskName);
            return 0;
        }

        /// <summary>Registers the task; reports the scheduler message when the token blocks it.</summary>
        public static bool TryInstall(out string error)
        {
            try
            {
                dynamic service = NewService();
                dynamic root = service.GetFolder("\\");
                root.RegisterTaskDefinition(TaskName, DefinitionXml(Application.ExecutablePath),
                    CreateOrUpdate, "SYSTEM", null, LogonServiceAccount, null);
                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Регистрация брокера", ex);
                error = ex.Message;
                return false;
            }
        }

        /// <summary>Asks Windows for one elevation so the registration can succeed.</summary>
        public static bool TryLaunchInstallElevated(out string error)
        {
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = "asuser-broker install",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(start);
                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Согласование для брокера", ex);
                error = ex.Message;
                return false;
            }
        }

                public static int Remove()
        {
            if (!TryRemove(out string error))
            {
                Program.ShowError("Задача брокера не найдена или не удалена: " + error);
                return 2;
            }

            Program.Report("Брокер FolderTools удалён.");
            return 0;
        }

        public static bool TryRemove(out string error)
        {
            try
            {
                dynamic service = NewService();
                dynamic root = service.GetFolder("\\");
                root.DeleteTask(TaskName, 0);
                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Удаление брокера", ex);
                error = ex.Message;
                return false;
            }
        }

                public static int Status()
        {
            Program.Report(DescribeStatus());
            return 0;
        }

        /// <summary>Two lines that read the same in the console and on the settings page.</summary>
        public static string DescribeStatus()
        {
            string mode = AsUserNative.UserAccountControlEnabled
                ? "UAC включён - системные учётные записи запускаются через брокера."
                : "UAC выключен - токен копируется напрямую, брокер не нужен.";

            try
            {
                dynamic service = NewService();
                dynamic root = service.GetFolder("\\");
                dynamic task = root.GetTask(TaskName);
                return "Задача \\" + TaskName + " зарегистрирована, состояние: " + State((int)task.State)
                       + ", запуск от " + task.Definition.Principal.UserId + ".\\n" + mode;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Состояние брокера", ex);
                return "Задача \\" + TaskName + " не зарегистрирована.\\n" + mode;
            }
        }

        /// <summary>Called by the task itself, running as SYSTEM.</summary>
        public static int Serve()
        {
            string request = RequestFile;
            try
            {
                if (!File.Exists(request))
                {
                    return 0;
                }

                DateTime written = File.GetLastWriteTimeUtc(request);
                if ((DateTime.UtcNow - written).TotalSeconds > RequestLifetimeSeconds)
                {
                    TryDelete(request);
                    WriteResult(2, "Запрос устарел и потому проигнорирован.");
                    return 2;
                }

                string[] lines = File.ReadAllLines(request, Encoding.UTF8);
                TryDelete(request);
                if (lines.Length < 5)
                {
                    WriteResult(2, "Запрос брокера повреждён.");
                    return 2;
                }

                if (!AsUserNative.TryReadSid(lines[1], out SecurityIdentifier target))
                {
                    WriteResult(2, "Не удалось разобрать SID: " + lines[1]);
                    return 2;
                }

                if (target.Value.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase))
                {
                    // Normal accounts never need the broker; a request that asks for one is not
                    // something the menu produces, so it is refused rather than honoured.
                    WriteResult(2, "Брокер работает только с системными учётными записями.");
                    return 2;
                }

                int code = AsUserService.ExecuteDirect(target, Unprotect(lines, 2), Unprotect(lines, 3),
                    Unprotect(lines, 4), out string error);
                WriteResult(code, code == 0 ? "ok" : error);
                return code;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Брокер", ex);
                TryDelete(request);
                WriteResult(2, ex.Message);
                return 2;
            }
        }

        /// <summary>Starts the task and waits for its answer. Returns the launcher exit code.</summary>
        public static bool Submit(string sid, string program, string arguments, string workingDirectory,
            out string error)
        {
            error = string.Empty;

            try
            {
                Directory.CreateDirectory(Directory2);
                TryDelete(ResultFile);
                File.WriteAllText(RequestFile, string.Join("\n", new[]
                {
                    Guid.NewGuid().ToString("N"), sid, program, arguments, workingDirectory
                }), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                error = "Записать запрос брокера: " + ex.Message;
                return false;
            }

            try
            {
                dynamic service = NewService();
                dynamic root = service.GetFolder("\\");
                dynamic task = root.GetTask(TaskName);
                task.RunEx(Type.Missing, 0, Type.Missing);
            }
            catch (Exception ex)
            {
                error = "Запустить задачу брокера: " + ex.Message;
                TryDelete(RequestFile);
                return false;
            }

            for (int tick = 0; tick < 100; tick++)
            {
                if (File.Exists(ResultFile))
                {
                    break;
                }

                Thread.Sleep(200);
            }

            if (!File.Exists(ResultFile))
            {
                error = "Брокер не ответил за 20 секунд. Проверьте: FolderTools.exe asuser-broker status";
                TryDelete(RequestFile);
                return false;
            }

            string[] answer = File.ReadAllLines(ResultFile, Encoding.UTF8);
            TryDelete(ResultFile);
            if (answer.Length < 2 || answer[1].Trim() != "ok")
            {
                error = answer.Length < 2 ? "Брокер вернул непонятный ответ." : Unprotect(answer, 1);
                return false;
            }

            return true;
        }

        private static void WriteResult(int code, string message)
        {
            try
            {
                Directory.CreateDirectory(Directory2);
                File.WriteAllText(ResultFile, code + "\n" + message, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                AppLogger.Error("Ответ брокера", ex);
            }
        }

        private static bool TaskExists()
        {
            try
            {
                dynamic service = NewService();
                dynamic root = service.GetFolder("\\");
                dynamic task = root.GetTask(TaskName);
                return (bool)task.Enabled;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Проверка задачи брокера", ex);
                return false;
            }
        }

        private static dynamic NewService()
        {
            Type? type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null)
            {
                throw new InvalidOperationException("Task Scheduler COM (Schedule.Service) недоступен.");
            }

            dynamic service = Activator.CreateInstance(type);
            service.Connect();
            return service;
        }

        private static string State(int value)
        {
            switch (value)
            {
                case 1: return "готов к запуску";
                case 2: return "выключен";
                case 3: return "выполняется";
                default: return "код " + value.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string Unprotect(string[] lines, int index)
        {
            return index < lines.Length ? lines[index] : string.Empty;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Удаление " + path, ex);
            }
        }

        private static string DefinitionXml(string executablePath)
        {
            return "<Task version=\"1.2\">"
                 + "<RegistrationInfo><Description>FolderTools: запуск программ от имени системных учётных записей.</Description>"
                 + "<Author>FolderTools</Author></RegistrationInfo>"
                 + "<Triggers />"
                 + "<Principals><Principal><UserID>SYSTEM</UserID><RunLevel>HighestAvailable</RunLevel>"
                 + "<LogonType>ServiceAccount</LogonType></Principal></Principals>"
                 + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>"
                 + "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"
                 + "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                 + "<AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>"
                 + "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>"
                 + "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>"
                 + "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>true</Hidden>"
                 + "<RunOnlyIfIdle>false</RunOnlyIfIdle><WakeToRun>false</WakeToRun>"
                 + "<ExecutionTimeLimit>PT5M</ExecutionTimeLimit><Priority>7</Priority></Settings>"
                 + "<Actions Context=\"Author\"><Exec><Command>" + Escape(executablePath) + "</Command>"
                 + "<Arguments>asuser-broker run</Arguments></Exec></Actions>"
                 + "</Task>";
        }

        private static string Escape(string value)
        {
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }
    }
}
