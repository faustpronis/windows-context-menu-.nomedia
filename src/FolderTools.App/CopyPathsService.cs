using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FolderTools.App
{
    /// <summary>
    /// Explorer may start one verb process per selected object. This short-lived queue
    /// coalesces those calls and writes the complete selection to the clipboard once.
    /// </summary>
    internal static class CopyPathsService
    {
        private const int CollectionWindowMilliseconds = 1200;
        private const int QuietWindowMilliseconds = 350;
        private static readonly string MutexName = "Local\\FolderTools.CopyPaths." + Environment.UserName;

        public static void EnqueueAndCopy(IEnumerable<string> selectedPaths)
        {
            string[] incoming = selectedPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path.Trim())
                .ToArray();
            if (incoming.Length == 0)
                throw new ArgumentException("Список путей пуст.", nameof(selectedPaths));

            string queuePath = GetQueuePath();
            Directory.CreateDirectory(Path.GetDirectoryName(queuePath)!);
            using (var mutex = new Mutex(false, MutexName))
            {
                WithMutex(mutex, () =>
                {
                    List<string> paths = ReadQueue(queuePath);
                    DateTime lastWrite = File.Exists(queuePath) ? File.GetLastWriteTimeUtc(queuePath) : DateTime.MinValue;
                    if (DateTime.UtcNow - lastWrite > TimeSpan.FromSeconds(10))
                        paths.Clear();
                    foreach (string path in incoming)
                    {
                        if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                            paths.Add(path);
                    }
                    File.WriteAllLines(queuePath, paths.Select(path => Convert.ToBase64String(Encoding.UTF8.GetBytes(path))), new UTF8Encoding(false));
                    File.SetLastWriteTimeUtc(queuePath, DateTime.UtcNow);
                });

                Thread.Sleep(CollectionWindowMilliseconds);
                WithMutex(mutex, () =>
                {
                    if (!File.Exists(queuePath)) return;
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(queuePath) < TimeSpan.FromMilliseconds(QuietWindowMilliseconds))
                        return;

                    List<string> paths = ReadQueue(queuePath);
                    if (paths.Count == 0)
                    {
                        File.Delete(queuePath);
                        return;
                    }

                    string text = string.Join(Environment.NewLine, paths.Select(path => "\"" + path + "\""));
                    SetClipboardText(text);
                    File.Delete(queuePath);
                });
            }
        }

        private static void SetClipboardText(string text)
        {
            Exception? lastError = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Clipboard.SetText(text, TextDataFormat.UnicodeText);
                    return;
                }
                catch (Exception ex) when (ex is ExternalException || ex is ThreadStateException || ex is InvalidOperationException)
                {
                    lastError = ex;
                    Thread.Sleep(120);
                }
            }
            throw new InvalidOperationException("Буфер обмена занят или недоступен.", lastError);
        }

        private static List<string> ReadQueue(string queuePath)
        {
            if (!File.Exists(queuePath)) return new List<string>();
            var paths = new List<string>();
            foreach (string line in File.ReadAllLines(queuePath, Encoding.UTF8))
            {
                try
                {
                    string path = Encoding.UTF8.GetString(Convert.FromBase64String(line));
                    if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase)) paths.Add(path);
                }
                catch (FormatException)
                {
                    // Ignore a partial/corrupt line; the Explorer command can still
                    // copy the remaining valid paths rather than fail the whole action.
                }
            }
            return paths;
        }

        private static string GetQueuePath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
                throw new InvalidOperationException("Не найден каталог LocalAppData текущего пользователя.");
            return Path.Combine(localAppData, "FolderTools", "copy-paths.queue");
        }

        private static void WithMutex(Mutex mutex, Action action)
        {
            bool acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new TimeoutException("Истекло ожидание блокировки копирования путей.");
                action();
            }
            finally
            {
                if (acquired) mutex.ReleaseMutex();
            }
        }
    }
}
