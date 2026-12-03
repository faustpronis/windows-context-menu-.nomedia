using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using FolderTools.Core;

namespace FolderTools.App
{
    internal sealed class CloudTransferService
    {
        public SftpTransferResult Transfer(Destination destination, TransferAction action, IReadOnlyList<string> items,
            string? configPassword, Func<string, SftpConflictPolicy?>? chooseConflictPolicy, Action<SftpTransferProgress>? progress,
            CancellationToken cancellationToken)
        {
            if (destination == null || destination.Type != DestinationType.Cloud)
                throw new ArgumentException("Требуется облачное назначение.", nameof(destination));
            if (string.IsNullOrWhiteSpace(destination.CloudRemoteName))
                throw new InvalidOperationException("В облачном назначении не выбран remote.");
            if (!Enum.TryParse(destination.CloudEngine, true, out RemoteEngine engine))
                throw new InvalidOperationException("Неизвестный движок облачного назначения.");
            string relative = NormalizeRelativePath(destination.CloudPath);
            IReadOnlyList<string> configured = RcloneBackendManager.GetConfiguredRemoteNames(engine, configPassword);
            if (!configured.Contains(destination.CloudRemoteName!, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Выбранный remote «" + destination.CloudRemoteName + "» отсутствует в конфигурации " + destination.CloudEngine + ". Откройте настройки Cloud и выберите существующий профиль.");
            var completed = new List<string>();
            var errors = new List<string>();
            var skipped = new List<string>();
            var sources = (items ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            long total = 0;
            foreach (string source in sources)
                if (File.Exists(source)) total += new FileInfo(source).Length;
                else if (Directory.Exists(source)) total += Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            long uploaded = 0;
            int done = 0;
            bool cancelled = false;
            Report("Подготовка облачной передачи…", "", 0, total, done, sources.Count);

            foreach (string source in sources)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool isDirectory = Directory.Exists(source);
                    if (!isDirectory && !File.Exists(source)) throw new FileNotFoundException("Локальный объект не найден.", source);
                    var snapshot = CaptureSnapshot(source, isDirectory);
                    string leaf = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrWhiteSpace(leaf)) throw new InvalidOperationException("Нельзя передать корень диска как отдельный файл или каталог.");
                    string parent = RemotePath(destination.CloudRemoteName!, relative);
                    string target = JoinRemote(parent, leaf);
                    bool exists = RemoteObjectExists(engine, parent, leaf, configPassword, cancellationToken);
                    SftpConflictPolicy conflictPolicy = SftpConflictPolicy.SkipExisting;
                    if (exists)
                    {
                        conflictPolicy = chooseConflictPolicy?.Invoke(target) ?? throw new OperationCanceledException(cancellationToken);
                    }
                    if (exists && conflictPolicy == SftpConflictPolicy.SkipExisting)
                    {
                        skipped.Add(source + " (уже существует в облаке)");
                        done++;
                        Report("Пропущен существующий объект", source, uploaded, total, done, sources.Count);
                        continue;
                    }

                    string conflictTarget = string.Empty;
                    if (exists && conflictPolicy == SftpConflictPolicy.PreserveExistingWithConflictRename)
                    {
                        DateTime conflictTime = DateTime.Now;
                        for (int n = 1; n < 10000; n++)
                        {
                            string conflictName = CreateConflictName(leaf, conflictTime, n, isDirectory);
                            if (!RemoteObjectExists(engine, parent, conflictName, configPassword, cancellationToken))
                            {
                                conflictTarget = JoinRemote(parent, conflictName);
                                break;
                            }
                        }
                        if (conflictTarget.Length == 0) throw new IOException("Не удалось подобрать имя для сохранения существующего объекта.");
                        RunChecked(engine, new[] { "moveto", target, conflictTarget }, configPassword, null, cancellationToken);
                        Report("Сохранён предыдущий объект: " + conflictTarget, source, uploaded, total, done, sources.Count);
                    }

                    string command = isDirectory ? "copy" : "copyto";
                    var copyArgs = new List<string> { command, source, target };
                    if (isDirectory) copyArgs.Add("--create-empty-src-dirs");
                    copyArgs.AddRange(new[] { "--stats", "1s", "--stats-one-line", "--stats-log-level", "NOTICE" });
                    RunChecked(engine, copyArgs,
                        configPassword, line => ReportStats(line, source, uploaded, total, done, sources.Count), cancellationToken);

                    if (action == TransferAction.Move)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Report("Проверка загруженных данных перед удалением источника…", source, uploaded, total, done, sources.Count);
                        RunChecked(engine, new[] { "check", "--one-way", "--download", source, target }, configPassword,
                            line => ReportStats(line, source, uploaded, total, done, sources.Count), cancellationToken);
                        if (!SnapshotMatches(source, isDirectory, snapshot))
                            throw new IOException("Локальный источник изменился во время передачи; он сохранён и не удалён.");
                        if (isDirectory) Directory.Delete(source, true); else File.Delete(source);
                    }
                    uploaded += snapshot.Sum(x => x.Length);
                    completed.Add(source + " → " + target);
                    done++;
                    Report("Объект передан", source, uploaded, total, done, sources.Count);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    errors.Add(source + ": " + ex.Message);
                    Report("Ошибка передачи", source, uploaded, total, done, sources.Count);
                    if (action == TransferAction.Move) break;
                }
            }
            Report(cancelled ? "Передача отменена — локальные источники сохранены" : errors.Count == 0 ? "Передача завершена" : "Передача завершена с ошибками", "", uploaded, total, done, sources.Count);
            return new SftpTransferResult(completed, errors, cancelled, uploaded, skipped);

            void Report(string status, string current, long bytes, long bytesTotal, int completedItems, int totalItems)
            {
                progress?.Invoke(new SftpTransferProgress { Status = status, CurrentFile = current, BytesTransferredTotal = Math.Min(bytes, bytesTotal), BytesTotal = bytesTotal, CompletedItems = completedItems, TotalItems = totalItems });
            }
            void ReportStats(string line, string current, long baseBytes, long bytesTotal, int completedItems, int totalItems)
            {
                // rclone's stats text is human-readable and version-dependent; use only its
                // percentage to drive the bar and retain the original line for context.
                Match match = Regex.Match(line, @"(?<percent>\d+(?:\.\d+)?)%");
                long measured = baseBytes;
                if (bytesTotal > 0 && match.Success && double.TryParse(match.Groups["percent"].Value,
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double percent))
                    measured = (long)(bytesTotal * Math.Max(0, Math.Min(100, percent)) / 100.0);
                Report("Передача в облако… " + line.Trim(), current, measured, bytesTotal, completedItems, totalItems);
            }
        }

        internal static string NormalizeRelativePath(string? path)
        {
            string value = (path ?? string.Empty).Replace('\\', '/').Trim('/');
            if (value.Length == 0) return string.Empty;
            string[] segments = value.Split('/');
            if (segments.Any(s => s.Length == 0 || s == "." || s == ".." || s.Contains(":") || s.IndexOfAny(Path.GetInvalidPathChars()) >= 0))
                throw new InvalidOperationException("Путь облачного назначения содержит недопустимый сегмент.");
            return string.Join("/", segments);
        }

        internal static string RemotePath(string remote, string relative) => remote + ":" + (relative.Length == 0 ? string.Empty : "/" + relative);
        internal static string JoinRemote(string parent, string leaf) => parent.TrimEnd('/') + "/" + leaf;

        private static bool RemoteObjectExists(RemoteEngine engine, string parent, string leaf, string? password, CancellationToken token)
        {
            var result = RcloneBackendManager.RunTransferCommand(engine, new[] { "lsjson", parent }, password, null, token);
            if (result.Cancelled) throw new OperationCanceledException(token);
            if (result.ExitCode != 0) throw new IOException("Не удалось проверить папку назначения: " + FirstLine(result.Error));
            try
            {
                var serializer = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
                object? parsed = serializer.DeserializeObject(result.Output);
                return (parsed as object[] ?? Array.Empty<object>()).OfType<IDictionary<string, object>>()
                    .Any(entry => string.Equals(entry.ContainsKey("Name") ? Convert.ToString(entry["Name"]) : string.Empty, leaf, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) { throw new InvalidDataException("Не удалось проверить конфликт в облачной папке: " + ex.Message, ex); }
        }

        private static void RunChecked(RemoteEngine engine, IEnumerable<string> args, string? password, Action<string>? line, CancellationToken token)
        {
            var result = RcloneBackendManager.RunTransferCommand(engine, args, password, line, token);
            if (result.Cancelled) throw new OperationCanceledException(token);
            if (result.ExitCode != 0) throw new IOException(FirstLine(string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error));
        }

        private sealed class SnapshotEntry { public string Path = string.Empty; public long Length; public DateTime LastWrite; }
        private static string CreateConflictName(string name, DateTime timestamp, int sequence, bool directory)
        {
            if (!directory) return SftpConflictNaming.CreateName(name, timestamp, sequence);
            return name + "-conflict-" + timestamp.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture) +
                   (sequence == 1 ? string.Empty : "-" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        private static List<SnapshotEntry> CaptureSnapshot(string source, bool directory)
        {
            IEnumerable<string> paths = directory ? Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories) : new[] { source };
            return paths.Select(path => { var info = new FileInfo(path); return new SnapshotEntry { Path = path, Length = info.Length, LastWrite = info.LastWriteTimeUtc }; }).ToList();
        }
        private static bool SnapshotMatches(string source, bool directory, List<SnapshotEntry> before)
        {
            try
            {
                List<SnapshotEntry> after = CaptureSnapshot(source, directory);
                return before.Count == after.Count && before.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Zip(after.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase),
                    (a, b) => string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) && a.Length == b.Length && a.LastWrite == b.LastWrite).All(x => x);
            }
            catch { return false; }
        }
        private static string FirstLine(string value) => (value ?? "Неизвестная ошибка").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Неизвестная ошибка";
    }
}
