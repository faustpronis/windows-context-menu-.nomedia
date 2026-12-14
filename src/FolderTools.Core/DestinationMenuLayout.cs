using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FolderTools.Core
{
    /// <summary>
    /// Builds the registry layout for the copy/move verbs.
    ///
    /// The verbs are static, but each one carries an <c>AppliesTo</c> filter written in
    /// Advanced Query Syntax, so Explorer hides it unless the selected item matches the
    /// configured extension patterns. AQS supports '*' and '?' wildcards, which map
    /// directly onto the user's '*' and '!' syntax, so no shell extension is needed.
    ///
    /// Destinations that target folders are registered under the Directory target
    /// instead, because a folder has no file name extension to filter on. Destinations
    /// grouped into a category become one submenu, which keeps the root menu short.
    ///
    /// Each submenu is written in both forms the shell accepts, exactly like the main
    /// FolderTools menu: an <c>ExtendedSubCommandsKey</c> value naming a verb store
    /// under HKEY_CLASSES_ROOT, and the same verbs inline under an
    /// <c>ExtendedSubCommandsKey</c> subkey.
    /// </summary>
    public static class DestinationMenuLayout
    {
        public const string FileRoot = "FolderTools";
        public const string CopyRoot = "01copyto";
        public const string MoveRoot = "02moveto";

        /// <summary>
        /// Registry entries for every configured destination, for both actions.
        /// A destination with no usable patterns is skipped, so a folder prepared in
        /// the GUI but not yet enabled stays out of the menu.
        /// </summary>
        public static IReadOnlyList<RegistryEntry> Build(string exePath, FolderToolsSettings settings)
        {
            return Build(exePath, settings, PathUtil.GetDirectoryName(exePath));
        }

        /// <summary>
        /// Registry entries for every configured destination, resolving per-entry icons
        /// against <paramref name="baseDirectory"/> (the folder holding the exe), because
        /// the settings file stores them relatively.
        /// </summary>
        public static IReadOnlyList<RegistryEntry> Build(
            string exePath,
            FolderToolsSettings settings,
            string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                throw new ArgumentException("Executable path must not be empty.", nameof(exePath));
            }

            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            var entries = new List<RegistryEntry>();
            IReadOnlyList<Destination> destinations = settings.EnabledDestinations();

            foreach (string target in MenuLayout.FileTargets)
            {
                // Both file and folder actions live under one branded FolderTools root.
                bool isFiles = target == "*";
                List<Destination> applicable = destinations
                    .Where(d => AppliesToTarget(d, target))
                    .ToList();

                string shell = MenuLayout.ClassesRoot + "\\" + target + @"\shell";
                string root = shell + "\\" + FileRoot;

                if (isFiles)
                {
                    entries.Add(new RegistryEntry(root, "MUIVerb", "FolderTools"));
                    entries.Add(new RegistryEntry(root, "Icon", "\"" + exePath + "\",0"));
                    entries.Add(new RegistryEntry(root, "ExtendedSubCommandsKey", "FolderTools.FileTools"));
                    AddCopyPathsVerb(entries,
                        root + @"\ExtendedSubCommandsKey\Shell\04copypaths",
                        MenuLayout.ClassesRoot + @"\FolderTools.FileTools\shell\04copypaths",
                        exePath);
                    entries.Add(new RegistryEntry(root + @"\ExtendedSubCommandsKey\Shell\90settings", "MUIVerb", "Настройки…"));
                    entries.Add(new RegistryEntry(root + @"\ExtendedSubCommandsKey\Shell\90settings\command", null, "\"" + exePath + "\" settings"));
                    entries.Add(new RegistryEntry(MenuLayout.ClassesRoot + @"\FolderTools.FileTools\shell\90settings", "MUIVerb", "Настройки…"));
                    entries.Add(new RegistryEntry(MenuLayout.ClassesRoot + @"\FolderTools.FileTools\shell\90settings\command", null, "\"" + exePath + "\" settings"));
                }
                else
                {
                    AddCopyPathsVerb(entries,
                        root + @"\ExtendedSubCommandsKey\Shell\06copypaths",
                        MenuLayout.ClassesRoot + "\\" + MenuLayout.DirectoryVerbStore + @"\shell\06copypaths",
                        exePath);
                }

                if (applicable.Count == 0)
                {
                    continue;
                }

                AddSubmenu(
                    entries,
                    root + @"\ExtendedSubCommandsKey\Shell\" + (isFiles ? "01copyto" : "03copyto"),
                    "Копировать в",
                    isFiles ? "FolderTools.FileTools.Copy" : StoreFor(target, TransferAction.Copy),
                    applicable,
                    TransferAction.Copy,
                    exePath,
                    target,
                    settings,
                    allowCategories: true,
                    baseDirectory);

                if (!isFiles)
                {
                    AddSubmenu(entries, MenuLayout.ClassesRoot + "\\" + MenuLayout.DirectoryVerbStore + @"\shell\03copyto",
                        "Копировать в", StoreFor(target, TransferAction.Copy), applicable, TransferAction.Copy,
                        exePath, target, settings, true, baseDirectory);
                }

                if (isFiles)
                {
                    AddSubmenu(entries, MenuLayout.ClassesRoot + @"\FolderTools.FileTools\shell\01copyto", "Копировать в", "FolderTools.FileTools.Copy", applicable, TransferAction.Copy, exePath, target, settings, true, baseDirectory);
                }

                AddSubmenu(
                    entries,
                    root + @"\ExtendedSubCommandsKey\Shell\" + (isFiles ? "02moveto" : "04moveto"),
                    "Переместить в",
                    isFiles ? "FolderTools.FileTools.Move" : StoreFor(target, TransferAction.Move),
                    applicable,
                    TransferAction.Move,
                    exePath,
                    target,
                    settings,
                    allowCategories: true,
                    baseDirectory);

                if (!isFiles)
                {
                    AddSubmenu(entries, MenuLayout.ClassesRoot + "\\" + MenuLayout.DirectoryVerbStore + @"\shell\04moveto",
                        "Переместить в", StoreFor(target, TransferAction.Move), applicable, TransferAction.Move,
                        exePath, target, settings, true, baseDirectory);
                }

                if (isFiles)
                {
                    AddSubmenu(entries, MenuLayout.ClassesRoot + @"\FolderTools.FileTools\shell\02moveto", "Переместить в", "FolderTools.FileTools.Move", applicable, TransferAction.Move, exePath, target, settings, true, baseDirectory);
                }

                List<Destination> remoteDestinations = applicable
                    .Where(d => d.Type == DestinationType.Sftp || d.Type == DestinationType.Cloud)
                    .ToList();
                if (remoteDestinations.Count > 0)
                {
                    string selectRoot = root + @"\ExtendedSubCommandsKey\Shell\05selectfolder";
                    string store = isFiles ? "FolderTools.SelectFolder.Files" : "FolderTools.SelectFolder.Folders";
                    AddSelectFolderSubmenu(entries, selectRoot, store, remoteDestinations, exePath, target, baseDirectory);
                    if (!isFiles)
                    {
                        AddSelectFolderSubmenu(entries,
                            MenuLayout.ClassesRoot + "\\" + MenuLayout.DirectoryVerbStore + @"\shell\05selectfolder",
                            store, remoteDestinations, exePath, target, baseDirectory);
                    }
                    if (isFiles)
                    {
                        AddSelectFolderSubmenu(entries, MenuLayout.ClassesRoot + @"\FolderTools.FileTools\shell\03selectfolder", store, remoteDestinations, exePath, target, baseDirectory);
                    }
                }
            }

            return entries;
        }

        private static void AddCopyPathsVerb(List<RegistryEntry> entries, string inlineVerb, string storeVerb, string exePath)
        {
            AddCopyPathsVerb(entries, inlineVerb, exePath);
            AddCopyPathsVerb(entries, storeVerb, exePath);
        }

        private static void AddCopyPathsVerb(List<RegistryEntry> entries, string verb, string exePath)
        {
            entries.Add(new RegistryEntry(verb, "MUIVerb", "Копировать путь"));
            // Explorer's displayed cascade on affected systems omitted command-only
            // verbs without Icon, while sibling submenu entries with Icon were shown.
            entries.Add(new RegistryEntry(verb, "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(verb, "MultiSelectModel", "Player"));
            entries.Add(new RegistryEntry(verb + @"\command", null, "\"" + exePath + "\" copy-paths \"%1\""));
        }

        /// <summary>
        /// True for a shared verb store this layout owns.
        ///
        /// Category submenus get their own store name built from the category index
        /// ("FolderTools.CopyTo.Files.c1"), so a fixed list cannot describe them: the
        /// installer instead scans for this prefix and drops whatever the current
        /// settings no longer use. The main menu's store is excluded because
        /// <see cref="MenuLayout"/> writes it.
        /// </summary>
        public static bool IsOwnedStore(string? subKeyName)
        {
            return !string.IsNullOrEmpty(subKeyName)
                && subKeyName!.StartsWith(StorePrefix, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(subKeyName, MenuLayout.VerbStore, StringComparison.OrdinalIgnoreCase);
        }

        private const string StorePrefix = "FolderTools.";

        private const string CopyFiles = "FolderTools.CopyTo.Files";
        private const string MoveFiles = "FolderTools.MoveTo.Files";
        private const string CopyFolders = "FolderTools.CopyTo.Folders";
        private const string MoveFolders = "FolderTools.MoveTo.Folders";

        private static void AddSelectFolderSubmenu(List<RegistryEntry> entries, string verbKey, string store, IReadOnlyList<Destination> destinations, string exePath, string target, string baseDirectory)
        {
            entries.Add(new RegistryEntry(verbKey, "MUIVerb", "Выбрать папку"));
            entries.Add(new RegistryEntry(verbKey, "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(verbKey, "ExtendedSubCommandsKey", store));
            if (target != "Directory")
            {
                string? appliesTo = BuildAppliesTo(destinations.SelectMany(d => d.Patterns));
                if (appliesTo != null) entries.Add(new RegistryEntry(verbKey, "AppliesTo", appliesTo));
            }
            AddSelectFolderChildren(entries, verbKey + @"\ExtendedSubCommandsKey\Shell", store, destinations, exePath, target, baseDirectory);
            AddSelectFolderChildren(entries, MenuLayout.ClassesRoot + "\\" + store + @"\shell", store, destinations, exePath, target, baseDirectory);
        }

        private static void AddSelectFolderChildren(List<RegistryEntry> entries, string shellPath, string store, IReadOnlyList<Destination> destinations, string exePath, string target, string baseDirectory)
        {
            AddSelectFolderAction(entries, shellPath + @"\01copy", "Копировать", store + ".Copy", destinations, exePath, target, TransferAction.Copy, baseDirectory);
            AddSelectFolderAction(entries, shellPath + @"\02move", "Переместить", store + ".Move", destinations, exePath, target, TransferAction.Move, baseDirectory);
        }

        private static void AddSelectFolderAction(List<RegistryEntry> entries, string verbKey, string label, string store,
            IReadOnlyList<Destination> destinations, string exePath, string target, TransferAction action, string baseDirectory)
        {
            entries.Add(new RegistryEntry(verbKey, "MUIVerb", label));
            entries.Add(new RegistryEntry(verbKey, "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(verbKey, "ExtendedSubCommandsKey", store));
            if (target != "Directory")
            {
                string? appliesTo = BuildAppliesTo(destinations.SelectMany(d => d.Patterns));
                if (appliesTo != null) entries.Add(new RegistryEntry(verbKey, "AppliesTo", appliesTo));
            }
            AddSelectFolderDestinations(entries, verbKey + @"\ExtendedSubCommandsKey\Shell", destinations, exePath, action, baseDirectory);
            AddSelectFolderDestinations(entries, MenuLayout.ClassesRoot + "\\" + store + @"\shell", destinations, exePath, action, baseDirectory);
        }

        private static void AddSelectFolderDestinations(List<RegistryEntry> entries, string shellPath,
            IReadOnlyList<Destination> destinations, string exePath, TransferAction action, string baseDirectory)
        {
            int index = 1;
            string command = action == TransferAction.Copy ? "selectfoldercopy" : "selectfoldermove";
            foreach (Destination destination in destinations)
            {
                string verb = shellPath + "\\" + (index++).ToString("00");
                entries.Add(new RegistryEntry(verb, "MUIVerb", destination.DisplayName));
                string? icon = ResolveIconValue(exePath, baseDirectory, destination.IconPath);
                if (icon != null) entries.Add(new RegistryEntry(verb, "Icon", icon));
                entries.Add(new RegistryEntry(verb, "MultiSelectModel", "Player"));
                entries.Add(new RegistryEntry(verb + @"\command", null, "\"" + exePath + "\" " + command + " \"" + destination.Id + "\" \"%1\""));
            }
        }

        private static string StoreFor(string target, TransferAction action)
        {
            bool folders = target == "Directory";
            if (action == TransferAction.Copy)
            {
                return folders ? CopyFolders : CopyFiles;
            }

            return folders ? MoveFolders : MoveFiles;
        }

        /// <summary>
        /// True when a destination can act on the given shell target. The "*" target
        /// serves files, so it needs at least one file pattern; the Directory target
        /// needs at least one folder pattern.
        /// </summary>
        public static bool AppliesToTarget(Destination destination, string target)
        {
            if (destination == null || !destination.IsEnabled)
            {
                return false;
            }

            bool hasFolder = destination.Patterns.Any(ExtensionPattern.IsFolderPattern);
            bool hasFile = destination.Patterns
                .Any(p => ExtensionPattern.Normalize(p).Length > 0 && !ExtensionPattern.IsFolderPattern(p));

            if (target == "Directory")
            {
                return hasFolder;
            }

            return hasFile;
        }

        /// <summary>
        /// AQS filter for the union of the given file patterns, or null when every file
        /// matches and no filter is needed. Folder tokens are ignored: they cannot be
        /// expressed as a file-name filter and are handled by the Directory target.
        /// </summary>
        public static string? BuildAppliesTo(IEnumerable<string> patterns)
        {
            var clauses = new List<string>();
            foreach (string pattern in patterns ?? Enumerable.Empty<string>())
            {
                if (ExtensionPattern.IsFolderPattern(pattern))
                {
                    continue;
                }

                string? wildcard = ExtensionPattern.ToShellWildcard(pattern);
                if (wildcard == null)
                {
                    // "*" already matches everything; no filter is more permissive.
                    return null;
                }

                // The filter describes an extension, but the pattern may also constrain
                // the name before it ("photo*.txt"), so anchor it to the end of the name.
                string suffix = wildcard.StartsWith("*", StringComparison.Ordinal)
                    ? wildcard
                    : "*" + wildcard;

                clauses.Add("System.FileName:~" + QuoteAqs(suffix));
            }

            if (clauses.Count == 0)
            {
                return null;
            }

            return clauses.Count == 1 ? clauses[0] : "(" + string.Join(" OR ", clauses) + ")";
        }

        /// <summary>
        /// Registry "Icon" value for a destination: its own icon when one is configured
        /// and still present, otherwise the tool's icon. A missing icon file must not
        /// leave the entry without any icon at all.
        /// </summary>
        public static string? ResolveIconValue(string exePath, string baseDirectory, string? storedIconPath)
        {
            if (!string.IsNullOrWhiteSpace(storedIconPath))
            {
                string resolved = AppPaths.ResolveIcon(baseDirectory, storedIconPath);
                if (File.Exists(resolved))
                {
                    return "\"" + resolved + "\"";
                }
            }

            return "\"" + exePath + "\",0";
        }

        private static string QuoteAqs(string value)
        {
            return "\"" + value.Replace("\"", string.Empty) + "\"";
        }

        /// <summary>
        /// Writes one cascading submenu: its label, the verb-store value, and the verbs
        /// themselves in both the inline and the shared-store location.
        /// </summary>
        private static void AddSubmenu(
            List<RegistryEntry> entries,
            string verbKey,
            string label,
            string storeId,
            IReadOnlyList<Destination> destinations,
            TransferAction action,
            string exePath,
            string target,
            FolderToolsSettings settings,
            bool allowCategories,
            string baseDirectory)
        {
            entries.Add(new RegistryEntry(verbKey, "MUIVerb", label));
            entries.Add(new RegistryEntry(verbKey, "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(verbKey, "ExtendedSubCommandsKey", storeId));

            // A selection that matches no destination would otherwise open an empty
            // submenu, so the root carries the union filter as well.
            if (target != "Directory")
            {
                string? appliesTo = BuildAppliesTo(destinations.SelectMany(d => d.Patterns));
                if (appliesTo != null)
                {
                    entries.Add(new RegistryEntry(verbKey, "AppliesTo", appliesTo));
                }
            }

            AddChildren(entries, verbKey + @"\ExtendedSubCommandsKey\Shell", storeId, destinations, action, exePath, target, settings, allowCategories, baseDirectory);
            AddChildren(entries, MenuLayout.ClassesRoot + "\\" + storeId + @"\shell", storeId, destinations, action, exePath, target, settings, allowCategories, baseDirectory);
        }

        private static void AddChildren(
            List<RegistryEntry> entries,
            string shellPath,
            string storeId,
            IReadOnlyList<Destination> destinations,
            TransferAction action,
            string exePath,
            string target,
            FolderToolsSettings settings,
            bool allowCategories,
            string baseDirectory)
        {
            List<Destination> topLevel = destinations
                .Where(d => !allowCategories || string.IsNullOrWhiteSpace(d.Category))
                .ToList();

            List<IGrouping<string, Destination>> byCategory = allowCategories
                ? destinations
                    .Where(d => !string.IsNullOrWhiteSpace(d.Category))
                    .GroupBy(d => d.Category!, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : new List<IGrouping<string, Destination>>();

            int index = 1;
            foreach (Destination destination in topLevel)
            {
                AddDestinationVerb(entries, shellPath + "\\" + index.ToString("00"), destination, action, exePath, target, baseDirectory);
                index++;
            }

            int categoryIndex = 1;
            foreach (IGrouping<string, Destination> group in byCategory)
            {
                string categoryVerb = shellPath + @"\cat" + categoryIndex.ToString("00");
                DestinationCategory? category = settings.Categories
                    .FirstOrDefault(c => string.Equals(c.Id, group.Key, StringComparison.OrdinalIgnoreCase)
                                      || string.Equals(c.Name, group.Key, StringComparison.OrdinalIgnoreCase));

                AddSubmenu(
                    entries,
                    categoryVerb,
                    category?.Name ?? group.Key,
                    storeId + ".c" + categoryIndex,
                    group.ToList(),
                    action,
                    exePath,
                    target,
                    settings,
                    allowCategories: false,
                    baseDirectory);

                categoryIndex++;
            }
        }

        private static void AddDestinationVerb(
            List<RegistryEntry> entries,
            string verb,
            Destination destination,
            TransferAction action,
            string exePath,
            string target,
            string baseDirectory)
        {
            entries.Add(new RegistryEntry(verb, "MUIVerb", destination.DisplayName));

            string? icon = ResolveIconValue(exePath, baseDirectory, destination.IconPath);
            if (icon != null)
            {
                entries.Add(new RegistryEntry(verb, "Icon", icon));
            }

            if (target != "Directory")
            {
                string? appliesTo = BuildAppliesTo(destination.Patterns);
                if (appliesTo != null)
                {
                    entries.Add(new RegistryEntry(verb, "AppliesTo", appliesTo));
                }
            }

            // Player lets the verb run for any number of selected items; the shell then
            // invokes it once per item, so %1 always names a single file.
            entries.Add(new RegistryEntry(verb, "MultiSelectModel", "Player"));

            string actionName = action == TransferAction.Copy ? "copyto" : "moveto";
            entries.Add(new RegistryEntry(
                verb + @"\command",
                null,
                MenuLayout.BuildFilesCommand(exePath, actionName, destination.Id)));
        }
    }
}
