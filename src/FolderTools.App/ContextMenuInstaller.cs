using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using FolderTools.Core;
using Microsoft.Win32;

namespace FolderTools.App
{
    /// <summary>
    /// Registers the folder context-menu entry (a cascading menu with the tool's
    /// commands) under HKEY_CURRENT_USER, so no administrator rights are needed.
    /// Layout follows the documented ExtendedSubCommandsKey form:
    /// shell\FolderTools\ExtendedSubCommandsKey\Shell\&lt;verb&gt;\command.
    /// </summary>
    internal static class ContextMenuInstaller
    {
        private const int ShcneAssocChanged = 0x08000000;
        private const int ShcnfIdList = 0x0000;
        private const string ConfigKey = @"Software\FolderTools";
        private const string InstalledExeValue = "InstalledExe";
        private const string InstalledVersionValue = "InstalledVersion";
        private const string MenuEnabledValue = "MenuEnabled";

        private static string ExecutablePath
        {
            get { return ProductInfo.ExecutablePath; }
        }

        /// <summary>Settings file next to the exe, so it travels with the program.</summary>
        public static string SettingsPath
        {
            get { return SettingsStore.DefaultPath(AppDomain.CurrentDomain.BaseDirectory); }
        }

        public static FolderToolsSettings LoadSettings()
        {
            return SettingsStore.Load(SettingsPath);
        }

        public static void SaveSettings(FolderToolsSettings settings)
        {
            SettingsStore.Save(SettingsPath, settings);
            RefreshMenu();
        }

        public static void Install()
        {
            CleanupLegacyRootDlls();
            string exe = ExecutablePath;

            foreach (RegistryEntry entry in MenuLayout.Build(exe))
            {
                Write(entry);
            }

            foreach (RegistryEntry entry in MenuLayout.BuildShellNew(exe))
            {
                Write(entry);
            }

            foreach (RegistryEntry entry in AsUserSettings.Entries(exe))
            {
                Write(entry);
            }

            RefreshMenu();
            AsUserSettings.SaveFingerprint(exe);
            using (RegistryKey config = Registry.CurrentUser.CreateSubKey(ConfigKey))
            {
                config.SetValue(InstalledExeValue, exe);
                config.SetValue(InstalledVersionValue, ProductInfo.Version);
                config.SetValue(MenuEnabledValue, 1, RegistryValueKind.DWord);
            }
        }

        /// <summary>Re-registers Explorer verbs when the app version or installation path changed.</summary>
        public static void EnsureInstalled()
        {
            using (RegistryKey? config = Registry.CurrentUser.OpenSubKey(ConfigKey))
            {
                if (config != null)
                {
                    object? enabled = config.GetValue(MenuEnabledValue);
                    if (enabled is int flag && flag == 0) return;

                    string? installedPath = config.GetValue(InstalledExeValue) as string;
                    string? installedVersion = config.GetValue(InstalledVersionValue) as string;
                    if (PathsEqual(installedPath, ExecutablePath)
                        && string.Equals(installedVersion, ProductInfo.Version, StringComparison.OrdinalIgnoreCase)
                        && IsMenuRegistered()
                        && AsUserSettings.FingerprintMatches(ExecutablePath))
                        return;
                }
            }

            Install();
        }

        private static bool PathsEqual(string? left, string? right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool IsMenuRegistered()
        {
            var expected = new List<RegistryEntry>();
            expected.AddRange(MenuLayout.Build(ExecutablePath));
            expected.AddRange(MenuLayout.BuildShellNew(ExecutablePath));
            expected.AddRange(DestinationMenuLayout.Build(
                ExecutablePath,
                LoadSettings(),
                AppDomain.CurrentDomain.BaseDirectory));
            expected.AddRange(AsUserSettings.Entries(ExecutablePath));

            foreach (RegistryEntry entry in expected)
            {
                using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(entry.KeyPath))
                {
                    if (key == null) return false;
                    object? value = key.GetValue(entry.Name ?? string.Empty);
                    if (!string.Equals(Convert.ToString(value), entry.Value, StringComparison.Ordinal))
                        return false;
                }
            }

            return true;
        }

        internal static string[] CleanupLegacyRootDlls()
        {
            var undeleted = new System.Collections.Generic.List<string>();
            foreach (string file in Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "*.dll", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    undeleted.Add(Path.GetFileName(file));
                }
                catch (UnauthorizedAccessException)
                {
                    undeleted.Add(Path.GetFileName(file));
                }
            }
            return undeleted.ToArray();
        }

        /// <summary>
        /// Rewrites the destination verbs from the current settings. Called after every
        /// settings change so the menu never disagrees with what the GUI shows.
        /// </summary>
        public static void RefreshMenu()
        {
            string exe = ExecutablePath;
            foreach (string target in MenuLayout.FileTargets)
            {
                string shell = MenuLayout.ClassesRoot + "\\" + target + @"\shell";
                if (target == "*")
                {
                    Registry.CurrentUser.DeleteSubKeyTree(shell + "\\" + DestinationMenuLayout.FileRoot, false);
                }
                if (target == "Directory")
                {
                    string folderActions = shell + "\\" + DestinationMenuLayout.FileRoot + @"\ExtendedSubCommandsKey\Shell";
                    Registry.CurrentUser.DeleteSubKeyTree(folderActions + @"\03copyto", false);
                    Registry.CurrentUser.DeleteSubKeyTree(folderActions + @"\04moveto", false);
                    Registry.CurrentUser.DeleteSubKeyTree(folderActions + @"\05selectfolder", false);
                }
            }

            ClearLegacyStandaloneRoots();
            ClearStores();
            ClearAsUserTrees();
            foreach (RegistryEntry entry in MenuLayout.Build(exe))
            {
                Write(entry);
            }
            foreach (RegistryEntry entry in DestinationMenuLayout.Build(
                exe,
                LoadSettings(),
                AppDomain.CurrentDomain.BaseDirectory))
            {
                Write(entry);
            }

            foreach (RegistryEntry entry in AsUserSettings.Entries(exe))
            {
                Write(entry);
            }

            NotifyShellAssociationsChanged();
        }

        public static void Uninstall()
        {
            foreach (string target in MenuLayout.Targets)
            {
                Registry.CurrentUser.DeleteSubKeyTree(
                    MenuLayout.ClassesRoot + "\\" + target + @"\shell\" + MenuLayout.MenuKey, false);
            }

            foreach (RegistryEntry entry in MenuLayout.BuildShellNew(ExecutablePath))
            {
                Registry.CurrentUser.DeleteSubKeyTree(entry.KeyPath, false);
            }

            foreach (string target in MenuLayout.FileTargets)
            {
                string shell = MenuLayout.ClassesRoot + "\\" + target + @"\shell";
                if (target == "*")
                {
                    Registry.CurrentUser.DeleteSubKeyTree(shell + "\\" + DestinationMenuLayout.FileRoot, false);
                }
            }

            ClearLegacyStandaloneRoots();
            Registry.CurrentUser.DeleteSubKeyTree(
                MenuLayout.ClassesRoot + "\\" + MenuLayout.VerbStore, false);

            ClearStores();
            ClearAsUserTrees();

            using (RegistryKey config = Registry.CurrentUser.CreateSubKey(ConfigKey))
            {
                config.SetValue(MenuEnabledValue, 0, RegistryValueKind.DWord);
            }

            NotifyShellAssociationsChanged();
        }

        private static void NotifyShellAssociationsChanged()
        {
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

        /// <summary>
        /// Drops every shared verb store this tool owns. They live outside the per-target
        /// shell keys, so a renamed or removed destination would otherwise linger.
        /// </summary>
        private static void ClearStores()
        {
            using (RegistryKey classes = Registry.CurrentUser.OpenSubKey(MenuLayout.ClassesRoot))
            {
                if (classes == null)
                {
                    return;
                }

                foreach (string name in classes.GetSubKeyNames())
                {
                    if (DestinationMenuLayout.IsOwnedStore(name))
                    {
                        Registry.CurrentUser.DeleteSubKeyTree(
                            MenuLayout.ClassesRoot + "\\" + name, false);
                    }
                }
            }
        }

        private static void ClearLegacyStandaloneRoots()
        {
            string[] targets = { "*", "Directory", @"Directory\Background", "Drive" };
            string[] oldRootNames =
            {
                DestinationMenuLayout.CopyRoot,
                DestinationMenuLayout.MoveRoot,
                "03copyto",
                "04moveto"
            };
            foreach (string target in targets)
            {
                string shell = MenuLayout.ClassesRoot + "\\" + target + @"\shell";
                foreach (string rootName in oldRootNames)
                {
                    Registry.CurrentUser.DeleteSubKeyTree(shell + "\\" + rootName, false);
                }
            }
        }

        /// <summary>
        /// As-user trees live outside the per-target shell keys: the stores, the extension roots
        /// under SystemFileAssociations and the two inline cascades. All of them are rebuilt from
        /// the current account list, so a stale account must not linger in the menu.
        /// </summary>
        private static void ClearAsUserTrees()
        {
            string[] stores =
            {
                AsUserMenuLayout.RunAsVerbStore,
                AsUserMenuLayout.OpenAsVerbStore,
                AsUserMenuLayout.OpenAsWithVerbStore,
                AsUserMenuLayout.OpenAsWithAppsStore
            };
            foreach (string store in stores)
            {
                Registry.CurrentUser.DeleteSubKeyTree(MenuLayout.ClassesRoot + "\\" + store, false);
            }

            string inlineShell = MenuLayout.ClassesRoot + @"\*\shell\FolderTools\ExtendedSubCommandsKey\Shell";
            Registry.CurrentUser.DeleteSubKeyTree(inlineShell + "\\" + AsUserMenuLayout.OpenAsVerbKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(inlineShell + "\\" + AsUserMenuLayout.OpenAsWithVerbKey, false);

            using (RegistryKey? associations = Registry.CurrentUser.OpenSubKey(MenuLayout.ClassesRoot + @"\SystemFileAssociations"))
            {
                if (associations == null)
                {
                    return;
                }

                foreach (string extension in associations.GetSubKeyNames())
                {
                    Registry.CurrentUser.DeleteSubKeyTree(
                        MenuLayout.ClassesRoot + @"\SystemFileAssociations\" + extension + @"\shell\" + AsUserMenuLayout.RunAsRootKey, false);
                }
            }
        }

        private static void Write(RegistryEntry entry)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(entry.KeyPath))
            {
                key.SetValue(entry.Name ?? string.Empty, entry.Value);
            }
        }

        public static void SetDeskEditPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Не указан путь к DeskEdit.exe.");
            }

            if (!File.Exists(path))
            {
                throw new FileNotFoundException("Файл не найден: " + path);
            }

            // The settings file is the single source of truth now; the registry copy
            // only existed for older builds.
            AppConfig.SetDeskEditPath(path);
        }
    }
}
