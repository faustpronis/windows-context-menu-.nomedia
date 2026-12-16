using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using FolderTools.Core;

namespace FolderTools.App
{
    /// <summary>
    /// What the as-user menu is built from: which extensions get "Запустить как…", which programs
    /// the "Открыть иным пользователем как" cascade offers, and the account list. Both the
    /// registration and the launcher read this, so a menu entry and the code that answers it can
    /// never disagree. Kept in HKCU\Software\FolderTools until the settings window grows a page.
    /// </summary>
    internal static class AsUserSettings
    {
        private const string ConfigKey = @"Software\FolderTools";
        private const string ExtensionsValue = "AsUserExtensions";
        private const string AppsValue = "AsUserApps";
        private const string FingerprintValue = "AsUserFingerprint";

        public static string[] Extensions()
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(ConfigKey))
            {
                IReadOnlyList<string> list = AsUserStoreFormat.NormalizeList(key?.GetValue(ExtensionsValue) as string);
                if (list.Count > 0)
                {
                    return list.ToArray();
                }
            }

            return (string[])AsUserMenuLayout.DefaultRunAsExtensions.Clone();
        }

        public static void SetExtensions(IEnumerable<string> extensions)
        {
            Write(ExtensionsValue, AsUserStoreFormat.Join(extensions));
        }

        public static List<AssociatedApp> Apps()
        {
            var apps = new List<AssociatedApp>(BuiltIn());

            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(ConfigKey))
            {
                string[] stored = key?.GetValue(AppsValue) as string[] ?? Array.Empty<string>();
                foreach (string line in stored)
                {
                    AssociatedApp? app = ParseApp(line);
                    if (app != null && !apps.Any(existing => existing.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        apps.Add(app);
                    }
                }
            }

            return apps;
        }

        /// <summary>The programmes the catalogue always offers, whatever the registry holds.</summary>
        public static IReadOnlyList<AssociatedApp> BuiltInApps()
        {
            return BuiltIn().ToList();
        }

        /// <summary>Only what the user added: this is the part the settings page edits.</summary>
        public static List<AssociatedApp> CustomApps()
        {
            var builtIn = new HashSet<string>(BuiltIn().Select(app => app.Id), StringComparer.OrdinalIgnoreCase);
            var apps = new List<AssociatedApp>();

            foreach (string line in ReadApps())
            {
                AssociatedApp? app = ParseApp(line);
                if (app == null || builtIn.Contains(app.Id)
                    || apps.Any(existing => existing.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                apps.Add(app!);
            }

            return apps;
        }

        /// <summary>Replaces the user part of the catalogue; built-ins are never stored.</summary>
        public static void SetApps(IEnumerable<AssociatedApp> apps)
        {
            var lines = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (AssociatedApp app in apps)
            {
                if (app == null || string.IsNullOrWhiteSpace(app.ExecutablePath) || app.Id.Length == 0
                    || !seen.Add(app.Id))
                {
                    continue;
                }

                lines.Add(AsUserStoreFormat.FormatApp(app.Label, app.ExecutablePath));
            }

            Write(AppsValue, lines.ToArray());
        }

        public static AssociatedApp? Resolve(string id)
        {
            return Apps().FirstOrDefault(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        }

        public static void AddApp(string executablePath, string? label)
        {
            if (!File.Exists(executablePath))
            {
                throw new FileNotFoundException("Программа не найдена: " + executablePath);
            }

            AssociatedApp app = new AssociatedApp(string.IsNullOrWhiteSpace(label)
                ? Path.GetFileNameWithoutExtension(executablePath) : label!, executablePath);
            List<string> lines = ReadApps().ToList();
            lines.RemoveAll(line =>
            {
                AssociatedApp? existing = ParseApp(line);
                return existing != null && existing.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase);
            });
            lines.Add(app.Label + "|" + app.ExecutablePath);
            Write(AppsValue, lines.ToArray());
        }

        public static bool RemoveApp(string id)
        {
            List<string> lines = ReadApps().ToList();
            int before = lines.Count;
            lines.RemoveAll(line =>
            {
                AssociatedApp? app = ParseApp(line);
                return app != null && app.Id.Equals(id, StringComparison.OrdinalIgnoreCase);
            });

            if (lines.Count == before)
            {
                return false;
            }

            Write(AppsValue, lines.ToArray());
            return true;
        }

        public static IReadOnlyList<RegistryEntry> Entries(string exePath)
        {
            return AsUserMenuLayout.Build(exePath, UserAccountEnumerator.Collect(), Apps(), Extensions());
        }

        /// <summary>
        /// Cheap change detector: a user added in Computer Management has to widen the menu without
        /// waiting for the next release, so EnsureInstalled compares this and re-registers.
        /// </summary>
        public static string Fingerprint(string exePath)
        {
            int appCount = Apps().Count;
            string accounts = string.Join(",", UserAccountEnumerator.Collect().Select(account => account.Sid));
            string extensions = string.Join(",", Extensions());
            return accounts + "|" + extensions + "|" + appCount + "|" + exePath;
        }

        public static bool FingerprintMatches(string exePath)
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(ConfigKey))
            {
                return string.Equals(key?.GetValue(FingerprintValue) as string, Fingerprint(exePath),
                    StringComparison.Ordinal);
            }
        }

        public static void SaveFingerprint(string exePath)
        {
            Write(FingerprintValue, Fingerprint(exePath));
        }

        private static IEnumerable<AssociatedApp> BuiltIn()
        {
            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            yield return new AssociatedApp("Блокнот", Path.Combine(windir, "System32", "notepad.exe"));
            yield return new AssociatedApp("WordPad", Path.Combine(windir, "System32", "write.exe"));
            yield return new AssociatedApp("Paint", Path.Combine(windir, "System32", "mspaint.exe"));
            yield return new AssociatedApp("Проводник", Path.Combine(windir, "explorer.exe"));
            yield return new AssociatedApp("Командная строка", Path.Combine(windir, "System32", "cmd.exe"));
            yield return new AssociatedApp("PowerShell", Path.Combine(windir, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"));
        }

        private static IEnumerable<string> ReadApps()
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(ConfigKey))
            {
                return key?.GetValue(AppsValue) as string[] ?? Array.Empty<string>();
            }
        }

        private static AssociatedApp? ParseApp(string line)
        {
            if (!AsUserStoreFormat.TryParseApp(line, out string label, out string path))
            {
                return null;
            }

            return new AssociatedApp(label, path);
        }

        private static void Write(string name, object value)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(ConfigKey))
            {
                key.SetValue(name, value);
            }
        }
    }
}
