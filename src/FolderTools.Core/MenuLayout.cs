using System;
using System.Collections.Generic;

namespace FolderTools.Core
{
    /// <summary>One registry value to write: <c>KeyPath</c>, value name (null = default) and data.</summary>
    public sealed class RegistryEntry
    {
        public RegistryEntry(string keyPath, string? name, string value)
        {
            KeyPath = keyPath;
            Name = name;
            Value = value;
        }

        public string KeyPath { get; }

        /// <summary>Value name, or null for the key's default value.</summary>
        public string? Name { get; }

        public string Value { get; }
    }

    /// <summary>
    /// Describes the folder context-menu registration as plain data, so the layout
    /// can be tested without touching the registry.
    ///
    /// The cascading submenu is registered in both forms the shell accepts: an
    /// <c>ExtendedSubCommandsKey</c> value pointing at a shared verb store and an
    /// <c>ExtendedSubCommandsKey</c> subkey holding the verbs inline. Both resolve to
    /// the same commands.
    ///
    /// "Копировать путь" is owned here rather than by <c>DestinationMenuLayout</c>:
    /// it is a fixed command (no destination settings involved), and the file/folder
    /// targets alone left it missing from the folder background and from drive roots.
    /// </summary>
    public static class MenuLayout
    {
        public const string MenuKey = "FolderTools";
        public const string ClassesRoot = @"Software\Classes";
        public const string DirectoryVerbStore = "FolderTools.DirectoryTools";

        /// <summary>Shared verb store referenced by the <c>ExtendedSubCommandsKey</c> value.</summary>
        public const string VerbStore = "FolderTools.Menu";

        /// <summary>Shared verb store for verbs shown on files.</summary>
        public const string FileVerbStore = "FolderTools.FileTools";

        /// <summary>Shell objects the folder menu is attached to.</summary>
        public static readonly string[] Targets =
        {
            @"Directory\Background", // empty space inside a folder
            @"Directory",            // a folder icon
            @"Drive"                 // a drive root
        };

        /// <summary>
        /// Shell objects the copy/move verbs are attached to. "*" covers every file
        /// type, so a new verb does not have to be registered per extension.
        /// </summary>
        public static readonly string[] FileTargets =
        {
            @"*",
            @"Directory"
        };

        public const string CopyPathsVerbName = "copy-paths";
        public const string CopyPathsLabel = "Копировать путь";

        /// <summary>Verb key name per shell object; must match DestinationMenuLayout.</summary>
        private const string CopyPathsFileVerbKey = "04copypaths";
        private const string CopyPathsFolderVerbKey = "06copypaths";

        /// <summary>Inline cascade location and shared store for one shell object.</summary>
        private sealed class CopyPathPlacement
        {
            public CopyPathPlacement(string target, string verbKey, string store, string tokens)
            {
                Target = target;
                VerbKey = verbKey;
                Store = store;
                Tokens = tokens;
            }

            public string Target { get; }
            public string VerbKey { get; }
            public string Store { get; }
            public string Tokens { get; }
        }

        /// <summary>
        /// Folder-icon and file verbs take %1 (one object per shell invocation, the same
        /// contract the copy/move verbs already rely on); background and drive verbs take %V,
        /// because %1 is empty there.
        /// </summary>
        private static readonly CopyPathPlacement[] CopyPaths =
        {
            new CopyPathPlacement(@"Directory\Background", CopyPathsFolderVerbKey, VerbStore, "\"%V\""),
            new CopyPathPlacement(@"Drive", CopyPathsFolderVerbKey, VerbStore, "\"%V\""),
            new CopyPathPlacement(@"Directory", CopyPathsFolderVerbKey, DirectoryVerbStore, "\"%1\""),
            new CopyPathPlacement(@"*", CopyPathsFileVerbKey, FileVerbStore, "\"%1\"")
        };

        public static IReadOnlyList<RegistryEntry> Build(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                throw new ArgumentException("Executable path must not be empty.", nameof(exePath));
            }

            var entries = new List<RegistryEntry>();
            foreach (string target in Targets)
            {
                string parent = ClassesRoot + "\\" + target + @"\shell\" + MenuKey;
                entries.Add(new RegistryEntry(parent, "MUIVerb", "FolderTools"));
                entries.Add(new RegistryEntry(parent, "Icon", "\"" + exePath + "\",0"));
                string store = target == @"Directory" ? DirectoryVerbStore : VerbStore;
                entries.Add(new RegistryEntry(parent, "ExtendedSubCommandsKey", store));

                AddVerbs(entries, parent + @"\ExtendedSubCommandsKey\Shell", exePath);
                if (target == @"Directory")
                {
                    AddVerbs(entries, ClassesRoot + "\\" + DirectoryVerbStore + @"\shell", exePath);
                }
            }

            AddVerbs(entries, ClassesRoot + "\\" + VerbStore + @"\shell", exePath);
            AddFileRoot(entries, exePath);
            AddCopyPathVerbs(entries, exePath);
            return entries;
        }

        /// <summary>
        /// The files root must exist even when no copy/move destination is configured,
        /// otherwise "Копировать путь" has nowhere to hang. Values are byte-identical to
        /// the ones DestinationMenuLayout writes, so registering both is idempotent.
        /// </summary>
        private static void AddFileRoot(List<RegistryEntry> entries, string exePath)
        {
            string root = ClassesRoot + @"\*\shell\" + MenuKey;
            entries.Add(new RegistryEntry(root, "MUIVerb", "FolderTools"));
            entries.Add(new RegistryEntry(root, "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(root, "ExtendedSubCommandsKey", FileVerbStore));

            // The files-side "Настройки…" entry had no Icon in 1.32.0 while the folder
            // side did; Explorer's cascade was the only place the two disagreed.
            entries.Add(new RegistryEntry(root + @"\ExtendedSubCommandsKey\Shell\90settings", "MUIVerb", "Настройки…"));
            entries.Add(new RegistryEntry(root + @"\ExtendedSubCommandsKey\Shell\90settings", "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(
                root + @"\ExtendedSubCommandsKey\Shell\90settings\command", null, "\"" + exePath + "\" settings"));
            entries.Add(new RegistryEntry(ClassesRoot + "\\" + FileVerbStore + @"\shell\90settings", "MUIVerb", "Настройки…"));
            entries.Add(new RegistryEntry(ClassesRoot + "\\" + FileVerbStore + @"\shell\90settings", "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(
                ClassesRoot + "\\" + FileVerbStore + @"\shell\90settings\command", null, "\"" + exePath + "\" settings"));
        }

        private static void AddCopyPathVerbs(List<RegistryEntry> entries, string exePath)
        {
            var emittedTokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (CopyPathPlacement placement in CopyPaths)
            {
                string inlineVerb = ClassesRoot + "\\" + placement.Target + @"\shell\" + MenuKey
                    + @"\ExtendedSubCommandsKey\Shell\" + placement.VerbKey;
                string storeVerb = ClassesRoot + "\\" + placement.Store + @"\shell\" + placement.VerbKey;

                AddCopyPathVerb(entries, inlineVerb, exePath, placement.Tokens);

                // The folder background and the drive roots share the FolderTools.Menu store,
                // so a store verb is registered once. A second placement for the same key has
                // to carry the same token, otherwise the layout disagrees with itself.
                string previous;
                if (!emittedTokens.TryGetValue(storeVerb, out previous))
                {
                    emittedTokens[storeVerb] = placement.Tokens;
                    AddCopyPathVerb(entries, storeVerb, exePath, placement.Tokens);
                }
                else if (previous != placement.Tokens)
                {
                    throw new InvalidOperationException("Conflicting tokens for " + storeVerb);
                }
            }
        }

        private static void AddCopyPathVerb(List<RegistryEntry> entries, string verbKey, string exePath, string tokens)
        {
            entries.Add(new RegistryEntry(verbKey, "MUIVerb", CopyPathsLabel));
            entries.Add(new RegistryEntry(verbKey, "Icon", "\"" + exePath + "\",0"));
            // Player only matters where the shell reruns the verb per selected item;
            // a %V verb resolves to one folder no matter what is selected.
            if (tokens.Contains("%1"))
            {
                entries.Add(new RegistryEntry(verbKey, "MultiSelectModel", "Player"));
            }
            entries.Add(new RegistryEntry(
                verbKey + @"\command", null, "\"" + exePath + "\" " + CopyPathsVerbName + " " + tokens));
        }

        /// <summary>
        /// Registration for the "New" submenu entry.
        ///
        /// ShellNew lives on a file type, not on a folder, so the tool registers its own
        /// ProgID plus a matching extension. The extension is the one Explorer will use
        /// for the generated name; the entry then replaces that placeholder with a real
        /// .nomedia, because ShellNew cannot name a file exactly ".nomedia".
        /// </summary>
        public static IReadOnlyList<RegistryEntry> BuildShellNew(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                throw new ArgumentException("Executable path must not be empty.", nameof(exePath));
            }

            var entries = new List<RegistryEntry>();

            entries.Add(new RegistryEntry(ClassesRoot + "\\" + ShellNewExtension, null, ShellNewProgId));
            entries.Add(new RegistryEntry(ClassesRoot + "\\" + ShellNewExtension, "Content Type", "text/plain"));
            entries.Add(new RegistryEntry(ClassesRoot + "\\" + ShellNewExtension, "PerceivedType", "text"));

            string progId = ClassesRoot + "\\" + ShellNewProgId;
            entries.Add(new RegistryEntry(progId, null, "Файл .nomedia"));
            entries.Add(new RegistryEntry(progId, "FriendlyTypeName", "Файл .nomedia"));

            // Command rather than NullFile: the shell hands the generated placeholder to
            // the tool, which writes the real .nomedia and drops the placeholder.
            entries.Add(new RegistryEntry(
                progId + @"\ShellNew",
                "Command",
                "\"" + exePath + "\" shellnew \"%1\""));

            // Icon and label shown in the New submenu.
            entries.Add(new RegistryEntry(progId + @"\DefaultIcon", null, "\"" + exePath + "\",0"));

            return entries;
        }

        private const string ShellNewExtension = ".nomedia";
        private const string ShellNewProgId = "FolderTools.nomedia";

        /// <summary>
        /// %V is the folder for a folder icon and for the empty area inside it;
        /// %1 is empty for background clicks, so it cannot be used here.
        /// </summary>
        public static string BuildCommand(string exePath, string verb)
        {
            return "\"" + exePath + "\" " + verb + " \"%V\"";
        }

        /// <summary>
        /// Command for a verb invoked on a file. The shell runs a legacy verb once per
        /// selected item, so %1 always names one file and routing by extension stays
        /// exact even for a large mixed selection.
        /// </summary>
        public static string BuildFilesCommand(string exePath, string verb, string argument)
        {
            return "\"" + exePath + "\" " + verb + " \"" + argument + "\" \"%1\"";
        }

        private static void AddVerbs(List<RegistryEntry> entries, string shellPath, string exePath)
        {
            entries.Add(new RegistryEntry(shellPath + @"\01nomedia", "MUIVerb", "Создать .nomedia"));
            entries.Add(new RegistryEntry(shellPath + @"\01nomedia\command", null, BuildCommand(exePath, "nomedia")));
            entries.Add(new RegistryEntry(shellPath + @"\02deskedit", "MUIVerb", "desktop.ini (DeskEdit)"));
            entries.Add(new RegistryEntry(shellPath + @"\02deskedit\command", null, BuildCommand(exePath, "deskedit")));
            entries.Add(new RegistryEntry(shellPath + @"\90settings", "MUIVerb", "Настройки…"));
            entries.Add(new RegistryEntry(shellPath + @"\90settings", "Icon", "\"" + exePath + "\",0"));
            entries.Add(new RegistryEntry(shellPath + @"\90settings\command", null, "\"" + exePath + "\" settings"));
        }
    }
}
