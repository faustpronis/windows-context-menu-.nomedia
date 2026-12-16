using System;
using System.Collections.Generic;
using System.Linq;

namespace FolderTools.Core
{
    /// <summary>
    /// One program the "open as another user" cascade can offer. The id comes from the executable
    /// name, so a registered command line keeps working after a settings reload.
    /// </summary>
    public sealed class AssociatedApp
    {
        public AssociatedApp(string label, string executablePath, string? id = null)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new ArgumentException("Executable path must not be empty.", nameof(executablePath));
            }

            ExecutablePath = executablePath.Trim();
            Id = string.IsNullOrWhiteSpace(id) ? IdFromPath(ExecutablePath) : id!.Trim();
            Label = string.IsNullOrWhiteSpace(label) ? Id : label.Trim();
        }

        public string Id { get; }

        public string Label { get; }

        public string ExecutablePath { get; }

        /// <summary>Notepad.exe becomes NOTEPAD; the id is a menu key, never a path.</summary>
        public static string IdFromPath(string executablePath)
        {
            string name = (executablePath ?? string.Empty).Trim();
            int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
            if (slash >= 0 && slash + 1 < name.Length)
            {
                name = name.Substring(slash + 1);
            }

            int dot = name.LastIndexOf('.');
            if (dot > 0)
            {
                name = name.Substring(0, dot);
            }

            string letters = new string(name.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
            return letters.Length == 0 ? "APP" : letters;
        }
    }

    /// <summary>
    /// Registration for the three "as another user" commands.
    ///
    /// "Запустить как" is registered per extension under SystemFileAssociations, because it must be
    /// visible on executables and scripts only while the shared files store would show it on every
    /// file. Both "open as" verbs live in the files store next to copy and move, since they apply to
    /// any file; their program list is the level below the account.
    /// </summary>
    public static class AsUserMenuLayout
    {
        public const string MenuKey = "FolderTools";
        public const string ClassesRoot = MenuLayout.ClassesRoot;

        public const string RunAsRootKey = "FolderTools.RunAs";
        public const string RunAsVerbStore = "FolderTools.RunAs";
        public const string OpenAsVerbStore = "FolderTools.OpenAs";
        public const string OpenAsWithVerbStore = "FolderTools.OpenAsWith";
        public const string OpenAsWithAppsStore = "FolderTools.OpenAsWith.Apps";

        public const string RunAsLabel = "Запустить как…";
        public const string OpenAsLabel = "Открыть иным пользователем";
        public const string OpenAsWithLabel = "Открыть иным пользователем как";

        public const string RunAsCommand = "asuser-run";
        public const string OpenAsCommand = "asuser-open";
        public const string OpenAsWithCommand = "asuser-open-with";

        public const string OpenAsVerbKey = "07openas";
        public const string OpenAsWithVerbKey = "08openaswith";

        /// <summary>Executables and scripts; the settings window may extend the list.</summary>
        public static readonly string[] DefaultRunAsExtensions =
        {
            ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".js", ".jse", ".wsf", ".com", ".scr", ".msi", ".msc"
        };

        public static IReadOnlyList<RegistryEntry> Build(
            string exePath,
            IEnumerable<UserAccount>? accounts,
            IEnumerable<AssociatedApp>? apps = null,
            IEnumerable<string>? runAsExtensions = null)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                throw new ArgumentException("Executable path must not be empty.", nameof(exePath));
            }

            var entries = new List<RegistryEntry>();
            List<UserAccount> users = UserAccount.Order(accounts ?? Enumerable.Empty<UserAccount>()).ToList();
            if (users.Count == 0)
            {
                return entries;
            }

            List<AssociatedApp> appList = DeduplicateApps(apps);

            AddRunAsTrees(entries, exePath, runAsExtensions ?? DefaultRunAsExtensions);
            AddFilesCascadeRoot(entries, exePath, OpenAsVerbKey, OpenAsLabel, OpenAsVerbStore);
            AddFilesCascadeRoot(entries, exePath, OpenAsWithVerbKey, OpenAsWithLabel, OpenAsWithVerbStore);

            string runAsStore = Join(ClassesRoot, RunAsVerbStore, "shell");
            string openAsStore = Join(ClassesRoot, OpenAsVerbStore, "shell");
            string openAsWithStore = Join(ClassesRoot, OpenAsWithVerbStore, "shell");
            string sharedApps = Join(ClassesRoot, OpenAsWithAppsStore, "shell");

            for (int index = 0; index < users.Count; index++)
            {
                UserAccount account = users[index];
                string key = UserAccount.VerbKeyName(account, index + 1);

                AddUserVerb(entries, Join(runAsStore, key), account, exePath, RunAsCommand);
                AddUserVerb(entries, Join(openAsStore, key), account, exePath, OpenAsCommand);
                AddUserVerb(entries, Join(openAsWithStore, key), account, exePath, OpenAsWithCommand, withApps: true);

                foreach (RegistryEntry entry in AppEntries(
                    Join(openAsWithStore, key, "ExtendedSubCommandsKey", "Shell"), account, key, appList, exePath))
                {
                    entries.Add(entry);
                }

                foreach (RegistryEntry entry in AppEntries(sharedApps, account, key, appList, exePath))
                {
                    entries.Add(entry);
                }
            }

            return entries;
        }

        /// <summary>Root of a files-side cascade inside the shared verb store.</summary>
        private static void AddFilesCascadeRoot(
            List<RegistryEntry> entries, string exePath, string verbKey, string label, string store)
        {
            string root = Join(ClassesRoot, @"*\shell\FolderTools\ExtendedSubCommandsKey\Shell", verbKey);
            entries.Add(new RegistryEntry(root, "MUIVerb", label));
            entries.Add(new RegistryEntry(root, "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(root, "ExtendedSubCommandsKey", store));
        }

        private static void AddRunAsTrees(
            List<RegistryEntry> entries, string exePath, IEnumerable<string> extensions)
        {
            foreach (string extension in NormalizeExtensions(extensions))
            {
                string root = Join(ClassesRoot, "SystemFileAssociations", extension, "shell", RunAsRootKey);
                entries.Add(new RegistryEntry(root, "MUIVerb", RunAsLabel));
                entries.Add(new RegistryEntry(root, "Icon", "\"" + exePath + "\",0"));
                entries.Add(new RegistryEntry(root, "ExtendedSubCommandsKey", RunAsVerbStore));
            }
        }

        private static void AddUserVerb(
            List<RegistryEntry> entries, string verb, UserAccount account, string exePath, string command, bool withApps = false)
        {
            entries.Add(new RegistryEntry(verb, "MUIVerb", account.DisplayName));
            entries.Add(new RegistryEntry(verb, "Icon", "\"" + exePath + "\",0"));

            if (withApps)
            {
                // The program list is the next level, so this key is a cascade, not a command.
                entries.Add(new RegistryEntry(verb, "ExtendedSubCommandsKey", OpenAsWithAppsStore));
                return;
            }

            entries.Add(new RegistryEntry(verb, "MultiSelectModel", "Player"));
            entries.Add(new RegistryEntry(verb + @"\command", null,
                "\"" + exePath + "\" " + command + " \"" + account.Sid + "\" \"%1\""));
        }

        private static IEnumerable<RegistryEntry> AppEntries(
            string shellPath, UserAccount account, string accountKey, List<AssociatedApp> apps, string exePath)
        {
            foreach (AssociatedApp app in apps)
            {
                string key = Join(shellPath, accountKey + "_" + app.Id);
                yield return new RegistryEntry(key, "MUIVerb", app.Label);
                yield return new RegistryEntry(key, "Icon", "\"" + app.ExecutablePath + "\",0");
                yield return new RegistryEntry(key + @"\command", null,
                    "\"" + exePath + "\" " + OpenAsWithCommand + " \"" + account.Sid + "\" \""
                    + app.Id + "\" \"%1\"");
            }
        }

        private static List<AssociatedApp> DeduplicateApps(IEnumerable<AssociatedApp>? apps)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<AssociatedApp>();
            foreach (AssociatedApp app in apps ?? Enumerable.Empty<AssociatedApp>())
            {
                if (app == null || string.IsNullOrWhiteSpace(app.Id) || !seen.Add(app.Id))
                {
                    continue;
                }

                list.Add(app);
            }

            return list;
        }

        private static IEnumerable<string> NormalizeExtensions(IEnumerable<string> extensions)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in extensions)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string extension = raw.Trim();
                if (!extension.StartsWith(".", StringComparison.Ordinal))
                {
                    extension = "." + extension;
                }

                extension = extension.ToLowerInvariant();
                if (seen.Add(extension))
                {
                    yield return extension;
                }
            }
        }

        private static string Join(params string[] parts)
        {
            return string.Join("\\", parts.Where(part => !string.IsNullOrEmpty(part)));
        }
    }
}
