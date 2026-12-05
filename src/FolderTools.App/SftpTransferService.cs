using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FolderTools.Core;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FolderTools.App
{
    internal sealed class SftpTransferProgress
    {
        public string Status { get; set; } = string.Empty;
        public string ConnectionStatus { get; set; } = string.Empty;
        public string CurrentFile { get; set; } = string.Empty;
        public long FileBytesTransferred { get; set; }
        public long FileBytesTotal { get; set; }
        public long BytesTransferredTotal { get; set; }
        public long BytesTotal { get; set; }
        public int CompletedItems { get; set; }
        public int TotalItems { get; set; }
    }

    internal sealed class SftpTransferResult
    {
        public SftpTransferResult(IReadOnlyList<string> completed, IReadOnlyList<string> errors, bool cancelled, long bytesTransferred, IReadOnlyList<string>? skipped = null)
        {
            Completed = completed;
            Errors = errors;
            Cancelled = cancelled;
            BytesTransferred = bytesTransferred;
            Skipped = skipped ?? Array.Empty<string>();
        }

        public IReadOnlyList<string> Completed { get; }
        public IReadOnlyList<string> Errors { get; }
        public bool Cancelled { get; }
        public long BytesTransferred { get; }
        public IReadOnlyList<string> Skipped { get; }
        public bool HasErrors => Errors.Count > 0;
    }

    internal sealed class SftpConnectionTestReport
    {
        public bool ConnectionSucceeded { get; set; }
        public bool DirectoryExists { get; set; }
        public bool DirectoryReadable { get; set; }
        public bool DirectoryWritable { get; set; }
        public bool DirectoryMissing { get; set; }
        public string ConnectionMessage { get; set; } = string.Empty;
        public string DirectoryMessage { get; set; } = string.Empty;
        public string ReadMessage { get; set; } = string.Empty;
        public string WriteMessage { get; set; } = string.Empty;
    }

    internal sealed class SftpConnectedEndpoint : IDisposable
    {
        public SftpConnectedEndpoint(SftpClient client, string remotePath, SftpEndpoint endpoint)
        { Client = client; RemotePath = remotePath; Endpoint = endpoint; }
        public SftpClient Client { get; }
        public string RemotePath { get; }
        public SftpEndpoint Endpoint { get; }
        public void Dispose() => Client.Dispose();
    }

    internal sealed class SftpParentMetadata
    {
        public SftpParentMetadata(string permissions, int userId, int groupId)
        { Permissions = permissions; UserId = userId; GroupId = groupId; }
        public string Permissions { get; }
        public int UserId { get; }
        public int GroupId { get; }
        public bool HasPermissionBits => Permissions != "0000";
        public bool HasOwnershipValues => UserId != 0 || GroupId != 0;
        public string Summary => "Папка сообщает серверу chmod " + Permissions + ", UID " + UserId + ", GID " + GroupId + ".";
    }

    /// <summary>
    /// SFTP upload with primary-first, sequential endpoint failover.
    /// Unknown host keys are never accepted implicitly.
    /// </summary>
    internal sealed class SftpTransferService
    {
        public SftpTransferResult Transfer(
            Destination destination,
            TransferAction action,
            IEnumerable<string> items,
            string username,
            string password,
            Func<SftpEndpoint, string, bool> trustUnknownHost,
            Action<SftpTransferProgress>? reportProgress = null,
            CancellationToken cancellationToken = default(CancellationToken),
            SftpTransferOptions? transferOptions = null,
            Func<string, SftpConflictPolicy?>? chooseConflictPolicy = null,
            IReadOnlyList<SftpEndpointProfile>? endpointProfiles = null)
        {
            Validate(destination, username, password, trustUnknownHost);
            if ((destination.SftpChmodExtensions ?? new List<string>()).Count > 0 &&
                !SftpPermissionRules.TryParseMode(destination.SftpChmodMode, out _))
            {
                throw new ArgumentException("Некорректный chmod режим в настройках SFTP.");
            }

            var completed = new List<string>();
            var errors = new List<string>();
            var skipped = new List<string>();
            SftpTransferOptions options = transferOptions ?? new SftpTransferOptions();
            List<string> sources = (items ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToList();
            var files = new List<string>();
            foreach (string source in sources)
            {
                if (File.Exists(source))
                {
                    files.Add(source);
                }
                else if (Directory.Exists(source))
                {
                    files.AddRange(Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories));
                }
            }

            long totalBytes = 0;
            foreach (string file in files)
            {
                totalBytes = checked(totalBytes + new FileInfo(file).Length);
            }

            var tracker = new ProgressTracker(reportProgress, totalBytes, sources.Count);
            tracker.Report("Проверка SFTP-адресов…", string.Empty, 0, 0);
            long uploadedBytes = 0;
            bool cancelled = false;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using (SftpConnectedEndpoint connected = ConnectFastest(destination, username, password, trustUnknownHost, tracker, cancellationToken, endpointProfiles))
                {
                    SftpClient client = connected.Client;
                    string targetRoot = NormalizeRemotePath(connected.RemotePath);
                    foreach (string source in sources)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            if (!File.Exists(source) && !Directory.Exists(source))
                            {
                                throw new FileNotFoundException("Локальный объект не найден.", source);
                            }

                            string leaf = PathUtil.GetLeafName(source);
                            bool isDirectory = Directory.Exists(source);
                            string target = JoinRemote(targetRoot, leaf);
                            if (isDirectory)
                            {
                                bool allUploaded = UploadDirectory(client, source, target, destination, options, tracker, cancellationToken, skipped, chooseConflictPolicy);
                                if (action == TransferAction.Move)
                                {
                                    if (allUploaded) Directory.Delete(source, true);
                                    else skipped.Add(source + " (пропущены вложенные объекты)");
                                }
                                if (!allUploaded) { tracker.CompleteItem(source); continue; }
                            }
                            else
                            {
                                if (!UploadFileAtomically(client, source, target, destination, options, tracker, cancellationToken, chooseConflictPolicy))
                                { skipped.Add(source); tracker.CompleteItem(source); continue; }
                                if (action == TransferAction.Move)
                                {
                                    File.Delete(source);
                                }
                            }

                            completed.Add(source + " → " + target);
                            tracker.CompleteItem(source);
                        }
                        catch (OperationCanceledException)
                        {
                            cancelled = true;
                            break;
                        }
                        catch (Exception ex)
                        {
                            errors.Add(source + ": " + ex.Message);
                            tracker.FailItem(source);
                            if (action == TransferAction.Move)
                            {
                                break;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            uploadedBytes = tracker.BytesTransferred;
            tracker.Report(cancelled ? "Передача отменена" : (errors.Count == 0 ? "Передача завершена" : "Передача завершена с ошибками"), string.Empty, 0, 0);
            return new SftpTransferResult(completed, errors, cancelled, uploadedBytes, skipped);
        }

        internal static void TestConnection(
            Destination destination,
            string username,
            string password,
            Func<SftpEndpoint, string, bool> trustUnknownHost)
        {
            SftpConnectionTestReport report = TestConnectionDetailed(destination, username, password, trustUnknownHost);
            if (!report.ConnectionSucceeded || !report.DirectoryExists || !report.DirectoryReadable || !report.DirectoryWritable)
            {
                throw new IOException(string.Join("\n", new[]
                {
                    report.ConnectionMessage,
                    report.DirectoryMessage,
                    report.ReadMessage,
                    report.WriteMessage
                }.Where(message => !string.IsNullOrWhiteSpace(message))));
            }
        }

        internal static SftpConnectionTestReport TestConnectionDetailed(
            Destination destination,
            string username,
            string password,
            Func<SftpEndpoint, string, bool> trustUnknownHost,
            IReadOnlyList<SftpEndpointProfile>? endpointProfiles = null)
        {
            var report = new SftpConnectionTestReport();
            try
            {
                Validate(destination, username, password, trustUnknownHost);
                Destination connection = destination.Clone();
                using (SftpConnectedEndpoint connected = ConnectFastest(connection, username, password, trustUnknownHost, null, CancellationToken.None, endpointProfiles, validateDirectory: false))
                {
                    SftpClient client = connected.Client;
                    CopyHostKeys(connection, destination);
                    report.ConnectionSucceeded = true;
                    report.ConnectionMessage = "Сервер «" + connected.Endpoint.Host + ":" + connected.Endpoint.Port + "» доступен, SSH-аутентификация прошла.";

                    string remotePath = NormalizeRemotePath(connected.RemotePath);
                    try
                    {
                        if (!client.Exists(remotePath))
                        {
                            report.DirectoryMissing = true;
                            report.DirectoryMessage = "Удалённая папка не существует: " + remotePath;
                            report.ReadMessage = "Чтение не проверено: папка отсутствует.";
                            report.WriteMessage = "Запись не проверена: папка отсутствует.";
                            return report;
                        }
                        if (!client.GetAttributes(remotePath).IsDirectory)
                        {
                            report.DirectoryMessage = "Путь существует, но это не папка: " + remotePath;
                            report.ReadMessage = "Чтение не проверено: путь не является папкой.";
                            report.WriteMessage = "Запись не проверена: путь не является папкой.";
                            return report;
                        }

                        report.DirectoryExists = true;
                        report.DirectoryMessage = "Папка существует.";
                    }
                    catch (Exception ex)
                    {
                        report.DirectoryMessage = "Не удалось проверить папку: " + HumanizeSftpError(ex);
                        report.ReadMessage = "Чтение не проверено.";
                        report.WriteMessage = "Запись не проверена.";
                        return report;
                    }

                    try
                    {
                        client.ListDirectory(remotePath).Take(1).ToList();
                        report.DirectoryReadable = true;
                        report.ReadMessage = "Содержимое папки доступно для чтения.";
                    }
                    catch (Exception ex)
                    {
                        report.ReadMessage = "Не удалось прочитать содержимое папки: " + HumanizeSftpError(ex);
                    }

                    string probe = JoinRemote(remotePath, ".foldertools-write-test-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        using (Stream output = client.Create(probe))
                        {
                            output.WriteByte(0x46);
                            output.Flush();
                        }
                        report.DirectoryWritable = true;
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            if (client.Exists(probe))
                            {
                                client.DeleteFile(probe);
                            }
                        }
                        catch
                        {
                            report.WriteMessage = "Не удалось удалить временный тестовый файл «" + probe + "». ";
                        }
                        report.WriteMessage += "Запись не подтверждена: " + HumanizeSftpError(ex);
                    }

                    if (report.DirectoryWritable)
                    {
                        try
                        {
                            client.DeleteFile(probe);
                            report.WriteMessage = "Запись и удаление временного тестового файла работают.";
                        }
                        catch (Exception ex)
                        {
                            report.WriteMessage = "Запись разрешена, но тестовый файл не удалось удалить: " + probe +
                                                  ". Причина: " + HumanizeSftpError(ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                report.ConnectionMessage = HumanizeConnectionError(ex);
            }

            return report;
        }

        internal static void CreateRemoteDirectory(
            Destination destination,
            string username,
            string password,
            Func<SftpEndpoint, string, bool> trustUnknownHost)
        {
            try
            {
                Validate(destination, username, password, trustUnknownHost);
                Destination connection = destination.Clone();
                connection.SftpRemotePath = ".";
                using (SftpConnectedEndpoint connected = ConnectFastest(connection, username, password, trustUnknownHost, null, CancellationToken.None))
                {
                    SftpClient client = connected.Client;
                    CopyHostKeys(connection, destination);
                    string path = NormalizeRemotePath(connected.RemotePath);
                    if (path.Length == 0 || path == ".")
                    {
                        throw new ArgumentException("Не задан путь удалённой папки для создания.");
                    }
                    if (!path.StartsWith("/", StringComparison.Ordinal))
                    {
                        path = JoinRemote(client.WorkingDirectory, path);
                    }

                    string current = "/";
                    foreach (string segment in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        current = current == "/" ? "/" + segment : current + "/" + segment;
                        if (client.Exists(current))
                        {
                            if (!client.GetAttributes(current).IsDirectory)
                            {
                                throw new IOException("Часть пути существует, но не является папкой: " + current);
                            }
                        }
                        else
                        {
                            client.CreateDirectory(current);
                        }
                    }
                }
            }
            catch (Exception ex) when (!(ex is ArgumentException) && !(ex is IOException && ex.Message.StartsWith("Часть пути", StringComparison.Ordinal)))
            {
                throw new IOException("Не удалось создать удалённую папку: " + HumanizeSftpError(ex), ex);
            }
        }

        private static void CopyHostKeys(Destination source, Destination target)
        {
            target.SftpHostKeyFingerprint = source.SftpHostKeyFingerprint;
            target.SftpFallbacks = source.SftpFallbacks;
        }

        private static string HumanizeConnectionError(Exception exception)
        {
            string type = exception.GetType().Name;
            string message = HumanizeSftpError(exception);
            string fullMessage = exception.ToString();
            if (type.IndexOf("Authentication", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fullMessage.IndexOf("authentication failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fullMessage.IndexOf("permission denied (password)", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "SFTP-сервер отвечает, но не принял логин/пароль: " + message;
            }
            if (type.IndexOf("Socket", StringComparison.OrdinalIgnoreCase) >= 0 ||
                type.IndexOf("Timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                type.IndexOf("Connection", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Не удалось установить соединение с SFTP-сервером. Проверьте адрес, порт и сеть: " + message;
            }
            return "Не удалось подключиться к SFTP-серверу: " + message;
        }

        private static string HumanizeSftpError(Exception exception)
        {
            string message = exception.Message ?? string.Empty;
            if (message.IndexOf("permission denied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                exception.GetType().Name.IndexOf("PermissionDenied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                exception is UnauthorizedAccessException)
            {
                return "у пользователя нет необходимых прав доступа (Permission denied).";
            }
            if (message.IndexOf("no such file", StringComparison.OrdinalIgnoreCase) >= 0 ||
                exception is DirectoryNotFoundException ||
                exception.GetType().Name.IndexOf("PathNotFound", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "указанный путь не найден на сервере.";
            }
            if (message.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                exception.GetType().Name.IndexOf("Timeout", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "истекло время ожидания ответа сервера.";
            }
            return message.Length == 0 ? exception.GetType().Name : message;
        }

        internal static SftpDirectoryBrowserSession OpenDirectoryBrowser(
            Destination destination,
            string username,
            string password,
            Func<SftpEndpoint, string, bool> trustUnknownHost,
            IReadOnlyList<SftpEndpointProfile>? endpointProfiles = null)
        {
            Destination connection = destination.Clone();
            connection.SftpRemotePath = ".";
            Validate(connection, username, password, trustUnknownHost);
            SftpConnectedEndpoint connected = ConnectFastest(connection, username, password, trustUnknownHost, null, CancellationToken.None, endpointProfiles);
            destination.SftpHostKeyFingerprint = connection.SftpHostKeyFingerprint;
            destination.SftpFallbacks = connection.SftpFallbacks;
            return new SftpDirectoryBrowserSession(connected.Client, connected.RemotePath);
        }

        private static SftpConnectedEndpoint ConnectFastest(
            Destination destination,
            string username,
            string password,
            Func<SftpEndpoint, string, bool> trustUnknownHost,
            ProgressTracker? progress,
            CancellationToken cancellationToken,
            IReadOnlyList<SftpEndpointProfile>? endpointProfiles = null,
            bool validateDirectory = true)
        {
            if (endpointProfiles == null && (destination.SftpFallbacks ?? new List<SftpEndpoint>())
                    .Any(e => !string.IsNullOrWhiteSpace(e.PasswordEncrypted)))
                throw new InvalidOperationException("Сначала разблокируйте пароль резервного сервера мастер-паролем.");
            List<SftpEndpointProfile> endpoints = endpointProfiles == null
                ? BuildDefaultProfiles(destination, username, password)
                : endpointProfiles.ToList();
            if (endpoints.Count == 0) throw new IOException("Не настроено ни одного SFTP-адреса.");
            var failures = new List<string>();
            var history = new List<string>();
            for (int index = 0; index < endpoints.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SftpEndpointProfile profile = endpoints[index];
                string role = profile.Endpoint.IsPrimary ? "основной" : "резервный " + index;
                string status = "Проверяется " + role + " сервер «" + profile.DisplayName + "» (" + (index + 1) + "/" + endpoints.Count + ")…";
                history.Add(status);
                progress?.SetConnectionStatus(history);
                progress?.Report(status, string.Empty, 0, 0);
                try
                {
                    SftpConnectedEndpoint connected = ConnectCandidate(
                        destination, profile, trustUnknownHost, cancellationToken, validateDirectory);
                    string success = "Подключено к " + role + " серверу «" + profile.DisplayName + "»; используется путь «" + connected.RemotePath + "».";
                    history.Add(success);
                    progress?.SetConnectionStatus(history);
                    progress?.Report(success, string.Empty, 0, 0);
                    return connected;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    string failure = role + " сервер «" + profile.DisplayName + "»: " + HumanizeConnectionError(ex);
                    failures.Add(failure);
                    history.Add(failure);
                    progress?.SetConnectionStatus(history);
                    if (index + 1 < endpoints.Count)
                    {
                        string next = "Не удалось подключиться; переключение на следующий адрес «" + endpoints[index + 1].DisplayName + "»…";
                        history.Add(next);
                        progress?.SetConnectionStatus(history);
                        progress?.Report(next, string.Empty, 0, 0);
                    }
                }
            }

            string allFailures = failures.Count == 0 ? "Нет доступных адресов." : string.Join("\n", failures);
            throw new IOException("Не удалось подключиться ни к одному SFTP-адресу:\n" + allFailures);
        }

        private static SftpConnectedEndpoint ConnectCandidate(
            Destination destination,
            SftpEndpointProfile profile,
            Func<SftpEndpoint, string, bool> trustUnknownHost,
            CancellationToken cancellationToken,
            bool validateDirectory)
        {
            SftpEndpoint endpoint = profile.Endpoint;
            for (int keyAttempt = 0; keyAttempt < 2; keyAttempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? pinnedFingerprint = NormalizeFingerprint(endpoint.HostKeyFingerprint);
                string? unknownFingerprint = null;
                var client = new SftpClient(endpoint.Host.Trim(), endpoint.Port, profile.Username, profile.Password)
                {
                    OperationTimeout = TimeSpan.FromSeconds(60),
                    KeepAliveInterval = TimeSpan.FromSeconds(15)
                };
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(30);
                client.HostKeyReceived += (sender, args) =>
                {
                    string actual = NormalizeFingerprint(args.FingerPrintSHA256) ?? string.Empty;
                    if (string.IsNullOrEmpty(pinnedFingerprint))
                    {
                        unknownFingerprint = actual;
                        args.CanTrust = false;
                        return;
                    }
                    args.CanTrust = string.Equals(pinnedFingerprint, actual, StringComparison.Ordinal);
                };

                try
                {
                    client.ConnectAsync(cancellationToken).GetAwaiter().GetResult();
                    cancellationToken.ThrowIfCancellationRequested();
                    string remotePath = NormalizeRemotePath(profile.RemotePath);
                    if (remotePath == ".") remotePath = client.WorkingDirectory;
                    if (validateDirectory)
                    {
                        if (!client.Exists(remotePath) || !client.GetAttributes(remotePath).IsDirectory)
                            throw new DirectoryNotFoundException("Удалённая папка не найдена: " + remotePath);
                        client.ListDirectory(remotePath).Take(1).ToList();
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    return new SftpConnectedEndpoint(client, remotePath, endpoint);
                }
                catch (Exception) when (!string.IsNullOrWhiteSpace(unknownFingerprint) && string.IsNullOrEmpty(pinnedFingerprint))
                {
                    client.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!trustUnknownHost(endpoint, unknownFingerprint!))
                        throw new IOException("SSH-ключ не подтверждён пользователем.");
                    SaveFingerprint(destination, endpoint, unknownFingerprint!);
                    if (keyAttempt == 1) throw new IOException("Не удалось установить доверенное SSH-соединение.");
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            }
            throw new IOException("Не удалось подключиться к SFTP-серверу.");
        }

        private static List<SftpEndpoint> GetEndpoints(Destination destination)
        {
            var endpoints = new List<SftpEndpoint>
            {
                new SftpEndpoint
                {
                    Host = destination.SftpHost!.Trim(),
                    Port = destination.SftpPort,
                    HostKeyFingerprint = destination.SftpHostKeyFingerprint,
                    IsPrimary = true
                }
            };
            foreach (SftpEndpoint backup in destination.SftpFallbacks ?? new List<SftpEndpoint>())
            {
                if (endpoints.Count >= 8)
                {
                    break;
                }
                if (!string.IsNullOrWhiteSpace(backup.Host) && backup.Port >= 1 && backup.Port <= 65535 &&
                    !endpoints.Any(existing => existing.Port == backup.Port && string.Equals(existing.Host, backup.Host, StringComparison.OrdinalIgnoreCase)))
                {
                    endpoints.Add(backup.Clone());
                }
            }
            return endpoints;
        }

        private static List<SftpEndpointProfile> BuildDefaultProfiles(Destination destination, string username, string password)
        {
            return GetEndpoints(destination).Select(endpoint => new SftpEndpointProfile(
                endpoint,
                string.IsNullOrWhiteSpace(endpoint.Username) ? username : endpoint.Username!,
                password,
                string.IsNullOrWhiteSpace(endpoint.RemotePath) ? destination.SftpRemotePath ?? string.Empty : endpoint.RemotePath!)).ToList();
        }

        private static void SaveFingerprint(Destination destination, SftpEndpoint endpoint, string fingerprint)
        {
            endpoint.HostKeyFingerprint = fingerprint;
            if (endpoint.IsPrimary)
            {
                destination.SftpHostKeyFingerprint = fingerprint;
                return;
            }

            SftpEndpoint? backup = (destination.SftpFallbacks ?? new List<SftpEndpoint>())
                .FirstOrDefault(e => e.Port == endpoint.Port && string.Equals(e.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase));
            if (backup != null)
            {
                backup.HostKeyFingerprint = fingerprint;
            }
        }

        private static void Validate(
            Destination destination,
            string username,
            string password,
            Func<SftpEndpoint, string, bool> trustUnknownHost)
        {
            if (destination == null || destination.Type != DestinationType.Sftp)
            {
                throw new ArgumentException("Получатель не настроен как SFTP.", nameof(destination));
            }
            if (string.IsNullOrWhiteSpace(destination.SftpHost))
            {
                throw new ArgumentException("Не указан адрес SFTP-сервера.");
            }
            if (destination.SftpPort < 1 || destination.SftpPort > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(destination), "Порт SFTP должен быть от 1 до 65535.");
            }
            if (string.IsNullOrWhiteSpace(destination.SftpRemotePath))
            {
                throw new ArgumentException("Не указана удалённая папка SFTP.");
            }
            if ((destination.SftpFallbacks ?? new List<SftpEndpoint>()).Count > 7)
            {
                throw new ArgumentException("Можно настроить не более семи резервных SFTP-адресов.");
            }
            if (string.IsNullOrWhiteSpace(username) || password == null)
            {
                throw new ArgumentException("Для этого SFTP-получателя нужно заново указать имя пользователя и пароль.");
            }
            if (trustUnknownHost == null)
            {
                throw new ArgumentNullException(nameof(trustUnknownHost));
            }
        }

        private static string? NormalizeFingerprint(string? fingerprint)
        {
            return string.IsNullOrWhiteSpace(fingerprint) ? null : fingerprint!.Trim();
        }

        private static string FindAvailablePath(SftpClient client, string parent, string name, bool directory)
        {
            string candidate = JoinRemote(parent, name);
            if (!client.Exists(candidate))
            {
                return candidate;
            }
            string extension = string.Empty;
            string stem = name;
            if (!directory)
            {
                int dot = name.LastIndexOf('.');
                if (dot > 0 && dot < name.Length - 1)
                {
                    stem = name.Substring(0, dot);
                    extension = name.Substring(dot);
                }
            }
            for (int i = 2; i < 10000; i++)
            {
                candidate = JoinRemote(parent, stem + " (" + i + ")" + extension);
                if (!client.Exists(candidate))
                {
                    return candidate;
                }
            }
            throw new IOException("Не удалось подобрать свободное имя для «" + name + "».");
        }

        private static bool UploadDirectory(
            SftpClient client,
            string localDirectory,
            string remoteDirectory,
            Destination destination,
            SftpTransferOptions options,
            ProgressTracker tracker,
            CancellationToken cancellationToken,
            List<string> skipped,
            Func<string, SftpConflictPolicy?>? chooseConflictPolicy)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool complete = true;
            string? displaced = null;
            SftpConflictPolicy displacedPolicy = options.ConflictPolicy;
            if (client.Exists(remoteDirectory) && !client.GetAttributes(remoteDirectory).IsDirectory)
            {
                options.ConflictPolicy = chooseConflictPolicy?.Invoke(remoteDirectory) ?? throw new OperationCanceledException(cancellationToken);
                if (options.ConflictPolicy == SftpConflictPolicy.SkipExisting) { skipped.Add(localDirectory); return false; }
                displacedPolicy = options.ConflictPolicy;
                displaced = options.ConflictPolicy == SftpConflictPolicy.PreserveExistingWithConflictRename
                    ? FindConflictPath(client, remoteDirectory)
                    : remoteDirectory + ".foldertools-" + Guid.NewGuid().ToString("N") + ".backup";
                client.RenameFile(remoteDirectory, displaced);
            }
            try
            {
                if (!client.Exists(remoteDirectory)) client.CreateDirectory(remoteDirectory);
                foreach (string file in Directory.GetFiles(localDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!UploadFileAtomically(client, file, JoinRemote(remoteDirectory, Path.GetFileName(file)), destination, options, tracker, cancellationToken, chooseConflictPolicy))
                    { skipped.Add(file); complete = false; }
                }
                foreach (string subdirectory in Directory.GetDirectories(localDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!UploadDirectory(client, subdirectory, JoinRemote(remoteDirectory, Path.GetFileName(subdirectory)), destination, options, tracker, cancellationToken, skipped, chooseConflictPolicy)) complete = false;
                }
                if (options.ApplyExplicitPermissions || options.UserId.HasValue || options.GroupId.HasValue)
                    ApplyRemoteMetadata(client, remoteDirectory, options.ApplyExplicitPermissions ? options.DirectoryMode : null, options);
                if (displaced != null && displacedPolicy == SftpConflictPolicy.ReplaceAll) DeleteRemoteObject(client, displaced);
                return complete;
            }
            catch
            {
                if (displaced != null && client.Exists(displaced))
                {
                    try { if (client.Exists(remoteDirectory)) DeleteRemoteObject(client, remoteDirectory); client.RenameFile(displaced, remoteDirectory); } catch { }
                }
                throw;
            }
        }

        private static bool UploadFileAtomically(
            SftpClient client,
            string localFile,
            string remoteFile,
            Destination destination,
            SftpTransferOptions options,
            ProgressTracker tracker,
            CancellationToken cancellationToken,
            Func<string, SftpConflictPolicy?>? chooseConflictPolicy)
        {
            bool conflictDetected = client.Exists(remoteFile);
            if (conflictDetected)
            {
                options.ConflictPolicy = chooseConflictPolicy?.Invoke(remoteFile) ?? throw new OperationCanceledException(cancellationToken);
                if (options.ConflictPolicy == SftpConflictPolicy.SkipExisting) return false;
            }
            string temporary = remoteFile + ".foldertools-" + Guid.NewGuid().ToString("N") + ".uploading";
            string? displaced = null;
            long expectedLength = new FileInfo(localFile).Length;
            tracker.BeginFile(localFile, expectedLength);
            try
            {
                using (var input = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    client.UploadFile(input, temporary, false, uploaded =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        long current = uploaded > (ulong)expectedLength ? expectedLength : (long)uploaded;
                        tracker.UpdateFile(current);
                    });
                }

                cancellationToken.ThrowIfCancellationRequested();
                long actualLength = client.GetAttributes(temporary).Size;
                if (actualLength != expectedLength)
                {
                    throw new IOException("Размер загруженного файла не совпадает с исходным.");
                }

                if (SftpPermissionRules.ShouldApply(localFile, destination.SftpChmodExtensions))
                {
                    if (!SftpPermissionRules.TryParseMode(destination.SftpChmodMode, out short mode))
                    {
                        throw new IOException("Некорректный chmod режим в настройках SFTP.");
                    }
                    client.ChangePermissions(temporary, mode);
                }
                if (options.ApplyExplicitPermissions || options.UserId.HasValue || options.GroupId.HasValue)
                    ApplyRemoteMetadata(client, temporary, options.ApplyExplicitPermissions ? options.FileMode : null, options);

                cancellationToken.ThrowIfCancellationRequested();
                if (client.Exists(remoteFile))
                {
                    if (!conflictDetected)
                    {
                        options.ConflictPolicy = chooseConflictPolicy?.Invoke(remoteFile) ?? throw new OperationCanceledException(cancellationToken);
                        if (options.ConflictPolicy == SftpConflictPolicy.SkipExisting)
                        {
                            client.DeleteFile(temporary);
                            return false;
                        }
                    }
                    displaced = options.ConflictPolicy == SftpConflictPolicy.PreserveExistingWithConflictRename
                        ? FindConflictPath(client, remoteFile)
                        : remoteFile + ".foldertools-" + Guid.NewGuid().ToString("N") + ".backup";
                    client.RenameFile(remoteFile, displaced);
                }
                try { client.RenameFile(temporary, remoteFile); }
                catch
                {
                    if (displaced != null && client.Exists(displaced) && !client.Exists(remoteFile)) client.RenameFile(displaced, remoteFile);
                    throw;
                }
                if (displaced != null && options.ConflictPolicy == SftpConflictPolicy.ReplaceAll) DeleteRemoteObject(client, displaced);
                tracker.CompleteFile(localFile, expectedLength);
                return true;
            }
            catch
            {
                try
                {
                    if (client.Exists(temporary))
                    {
                        client.DeleteFile(temporary);
                    }
                }
                catch
                {
                    // Preserve the transfer error. A leftover temporary file is not a completed target.
                }
                throw;
            }
        }

        private static string FindConflictPath(SftpClient client, string path)
        {
            int slash = path.LastIndexOf('/');
            string parent = slash <= 0 ? string.Empty : path.Substring(0, slash);
            string name = slash < 0 ? path : path.Substring(slash + 1);
            DateTime timestamp = DateTime.Now;
            for (int sequence = 1; sequence < 10000; sequence++)
            {
                string candidate = JoinRemote(parent, SftpConflictNaming.CreateName(name, timestamp, sequence));
                if (!client.Exists(candidate)) return candidate;
            }
            throw new IOException("Не удалось подобрать имя для резервного объекта: " + path);
        }

        private static void MoveConflictAside(SftpClient client, string path) => client.RenameFile(path, FindConflictPath(client, path));

        private static void DeleteRemoteObject(SftpClient client, string path)
        {
            if (!client.Exists(path)) return;
            if (client.GetAttributes(path).IsDirectory) DeleteRemoteDirectory(client, path);
            else client.DeleteFile(path);
        }

        private static void ApplyRemoteMetadata(SftpClient client, string path, string? mode, SftpTransferOptions options)
        {
            var attributes = client.GetAttributes(path);
            if (!string.IsNullOrWhiteSpace(mode))
            {
                if (!SftpPermissionRules.TryParseMode(mode, out short parsed)) throw new IOException("Некорректный chmod режим: " + mode);
                attributes.SetPermissions(parsed);
            }
            if (options.UserId.HasValue) attributes.UserId = options.UserId.Value;
            if (options.GroupId.HasValue) attributes.GroupId = options.GroupId.Value;
            client.SetAttributes(path, attributes);
        }

        private static void DeleteRemoteDirectory(SftpClient client, string remoteDirectory)
        {
            foreach (ISftpFile entry in client.ListDirectory(remoteDirectory))
            {
                if (entry.Name == "." || entry.Name == "..")
                {
                    continue;
                }
                if (entry.IsDirectory)
                {
                    DeleteRemoteDirectory(client, entry.FullName);
                }
                else
                {
                    client.DeleteFile(entry.FullName);
                }
            }
            client.DeleteDirectory(remoteDirectory);
        }

        private static string NormalizeRemotePath(string path)
        {
            string normalized = (path ?? string.Empty).Trim().Replace('\\', '/');
            while (normalized.Length > 1 && normalized.EndsWith("/", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(0, normalized.Length - 1);
            }
            return normalized;
        }

        private static string JoinRemote(string parent, string child)
        {
            return NormalizeRemotePath(parent) + "/" + child.Trim('/');
        }

        private sealed class ProgressTracker
        {
            private readonly Action<SftpTransferProgress>? _report;
            private readonly long _totalBytes;
            private readonly int _totalItems;
            private long _bytesTransferred;
            private long _currentBytes;
            private long _currentFileLength;
            private int _completedItems;
            private string _currentFile = string.Empty;
            private string _connectionStatus = string.Empty;

            public ProgressTracker(Action<SftpTransferProgress>? report, long totalBytes, int totalItems)
            {
                _report = report;
                _totalBytes = totalBytes;
                _totalItems = totalItems;
            }

            public long BytesTransferred => _bytesTransferred;

            public void SetConnectionStatus(IEnumerable<string> lines)
            {
                _connectionStatus = string.Join(Environment.NewLine, lines ?? Enumerable.Empty<string>());
            }

            public void BeginFile(string file, long length)
            {
                _currentFile = file;
                _currentFileLength = length;
                _currentBytes = 0;
                Report("Загрузка файла…", file, 0, length);
            }

            public void UpdateFile(long bytes)
            {
                long current = Math.Max(0, Math.Min(bytes, _currentFileLength));
                if (current > _currentBytes)
                {
                    _bytesTransferred += current - _currentBytes;
                }
                _currentBytes = current;
                Report("Загрузка файла…", _currentFile, _currentBytes, _currentFileLength);
            }

            public void CompleteFile(string file, long length)
            {
                if (length > _currentBytes)
                {
                    _bytesTransferred += length - _currentBytes;
                }
                _currentBytes = length;
                _currentFileLength = 0;
                Report("Файл загружен", file, length, length);
                _currentBytes = 0;
            }

            public void CompleteItem(string source)
            {
                _completedItems++;
                Report("Объект отправлен", source, 0, 0);
            }

            public void FailItem(string source)
            {
                _currentBytes = 0;
                _currentFileLength = 0;
                Report("Ошибка объекта", source, 0, 0);
            }

            public void Report(string status, string file, long fileBytes, long fileTotal)
            {
                if (_report == null)
                {
                    return;
                }
                try
                {
                    _report(new SftpTransferProgress
                    {
                        Status = status,
                        ConnectionStatus = _connectionStatus,
                        CurrentFile = file,
                        FileBytesTransferred = fileBytes,
                        FileBytesTotal = fileTotal,
                        BytesTransferredTotal = BytesTransferred,
                        BytesTotal = _totalBytes,
                        CompletedItems = _completedItems,
                        TotalItems = _totalItems
                    });
                }
                catch
                {
                    // Progress UI closing must not interrupt or corrupt an SFTP transfer.
                }
            }
        }
    }

    internal sealed class SftpRemoteDirectory
    {
        public SftpRemoteDirectory(string name, string fullName)
        {
            Name = name;
            FullName = fullName;
        }

        public string Name { get; }
        public string FullName { get; }

        public override string ToString() => Name;
    }

    internal sealed class SftpRemoteEntry
    {
        public SftpRemoteEntry(string name, string fullName, bool isDirectory, int userId, int groupId)
        { Name = name; FullName = fullName; IsDirectory = isDirectory; UserId = userId; GroupId = groupId; }
        public string Name { get; }
        public string FullName { get; }
        public bool IsDirectory { get; }
        public int UserId { get; }
        public int GroupId { get; }
        public override string ToString() => IsDirectory ? Name + "/" : Name;
    }

    internal sealed class SftpDirectoryBrowserSession : IDisposable
    {
        private readonly SftpClient _client;

        internal SftpDirectoryBrowserSession(SftpClient client, string? baseRemotePath = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            BaseRemotePath = string.IsNullOrWhiteSpace(baseRemotePath) ? client.WorkingDirectory : baseRemotePath!;
        }

        public string HomeDirectory => _client.WorkingDirectory;
        public string BaseRemotePath { get; }

        public IReadOnlyList<SftpRemoteDirectory> ListDirectories(string path)
        {
            string normalized = (path ?? string.Empty).Trim().Replace('\\', '/');
            if (normalized.Length == 0)
            {
                normalized = _client.WorkingDirectory;
            }
            while (normalized.Length > 1 && normalized.EndsWith("/", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(0, normalized.Length - 1);
            }

            if (!_client.Exists(normalized) || !_client.GetAttributes(normalized).IsDirectory)
            {
                throw new DirectoryNotFoundException("Удалённая папка не найдена: " + normalized);
            }

            return _client.ListDirectory(normalized)
                .Where(entry => entry.IsDirectory && entry.Name != "." && entry.Name != "..")
                .Select(entry => new SftpRemoteDirectory(entry.Name, entry.FullName))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public IReadOnlyList<SftpRemoteEntry> ListEntries(string path)
        {
            string normalized = NormalizeBrowserPath(path);
            if (!_client.Exists(normalized) || !_client.GetAttributes(normalized).IsDirectory)
                throw new DirectoryNotFoundException("Удалённая папка не найдена: " + normalized);
            return _client.ListDirectory(normalized)
                .Where(entry => entry.Name != "." && entry.Name != "..")
                .Select(entry => new SftpRemoteEntry(entry.Name, entry.FullName, entry.IsDirectory, entry.Attributes.UserId, entry.Attributes.GroupId))
                .OrderByDescending(entry => entry.IsDirectory).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public string CreateDirectory(string parent, string name)
        {
            ValidateBrowserLeaf(name);
            string path = JoinBrowserPath(parent, name);
            if (_client.Exists(path)) throw new IOException("Элемент уже существует: " + path);
            _client.CreateDirectory(path);
            return path;
        }

        public void DeleteEntry(SftpRemoteEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (entry.IsDirectory) _client.DeleteDirectory(entry.FullName); // SFTP/RFC operation is non-recursive.
            else _client.DeleteFile(entry.FullName);
        }

        private string NormalizeBrowserPath(string path)
        {
            string normalized = (path ?? string.Empty).Trim().Replace('\\', '/');
            return normalized.Length == 0 ? _client.WorkingDirectory : normalized;
        }

        private string JoinBrowserPath(string parent, string child)
        {
            string normalized = NormalizeBrowserPath(parent).TrimEnd('/');
            return (normalized.Length == 0 ? "/" : normalized + "/") + child;
        }

        private static void ValidateBrowserLeaf(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || name.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new ArgumentException("Введите только имя папки, без пути.", nameof(name));
        }

        public string GetDirectorySummary(string path)
        {
            return GetDirectoryMetadata(path).Summary;
        }

        public SftpParentMetadata GetDirectoryMetadata(string path)
        {
            string normalized = (path ?? string.Empty).Trim().Replace('\\', '/');
            if (normalized.Length == 0) normalized = _client.WorkingDirectory;
            var attributes = _client.GetAttributes(normalized);
            if (!attributes.IsDirectory) throw new IOException("Путь назначения не является каталогом: " + normalized);
            int mode = 0;
            if (attributes.OwnerCanRead) mode |= 0400;
            if (attributes.OwnerCanWrite) mode |= 0200;
            if (attributes.OwnerCanExecute) mode |= 0100;
            if (attributes.GroupCanRead) mode |= 0040;
            if (attributes.GroupCanWrite) mode |= 0020;
            if (attributes.GroupCanExecute) mode |= 0010;
            if (attributes.OthersCanRead) mode |= 0004;
            if (attributes.OthersCanWrite) mode |= 0002;
            if (attributes.OthersCanExecute) mode |= 0001;
            if (attributes.IsUIDBitSet) mode |= 04000;
            if (attributes.IsGroupIDBitSet) mode |= 02000;
            if (attributes.IsStickyBitSet) mode |= 01000;
            return new SftpParentMetadata(Convert.ToString(mode, 8).PadLeft(4, '0'), attributes.UserId, attributes.GroupId);
        }

        public void Dispose()
        {
            _client.Dispose();
        }
    }
}
