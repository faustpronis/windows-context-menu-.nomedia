using System;
using System.IO;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    public class AppPathsTests
    {
        [Fact]
        public void ToStored_MakesPathInsideInstallationRelative()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "ft-apppaths");

            string stored = AppPaths.ToStored(baseDir, Path.Combine(baseDir, "icons", "a.ico"));

            Assert.Equal(Path.Combine("icons", "a.ico"), stored);
        }

        [Fact]
        public void ToStored_KeepsAbsolutePathOutsideInstallation()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "ft-apppaths");
            string outside = Path.Combine(Path.GetTempPath(), "elsewhere", "a.ico");

            string stored = AppPaths.ToStored(baseDir, outside);

            Assert.True(Path.IsPathRooted(stored));
        }

        [Fact]
        public void Resolve_RebuildsPathFromRelativeValue()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "ft-apppaths");

            string full = AppPaths.Resolve(baseDir, Path.Combine("docs", "a.txt"));

            Assert.Equal(Path.GetFullPath(Path.Combine(baseDir, "docs", "a.txt")), Path.GetFullPath(full));
        }

        [Fact]
        public void ResolveIcon_MapsLegacyIconPathIntoWorkDirectory()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "ft-apppaths");

            string full = AppPaths.ResolveIcon(baseDir, Path.Combine("icons", "a.ico"));

            Assert.Equal(Path.GetFullPath(Path.Combine(baseDir, AppPaths.WorkDirectoryName, "icons", "a.ico")), Path.GetFullPath(full));
        }

        [Fact]
        public void Resolve_KeepsAbsoluteValue()
        {
            string absolute = Path.Combine(Path.GetTempPath(), "abs", "a.ico");

            Assert.Equal(absolute, AppPaths.Resolve(@"C:\install", absolute));
        }

        [Fact]
        public void Resolve_EmptyForBlankInput()
        {
            Assert.Equal(string.Empty, AppPaths.Resolve(@"C:\install", null));
            Assert.Equal(string.Empty, AppPaths.Resolve(@"C:\install", "  "));
        }

        [Fact]
        public void IsInside_TrueOnlyForRelativeValues()
        {
            Assert.True(AppPaths.IsInside(@"C:\install", @"icons\a.ico"));
            Assert.False(AppPaths.IsInside(@"C:\install", @"C:\other\a.ico"));
            Assert.False(AppPaths.IsInside(@"C:\install", null));
        }

        [Fact]
        public void IconsDirectory_SitsUnderBase()
        {
            Assert.Equal(
                Path.Combine(@"C:\install", AppPaths.WorkDirectoryName, "icons"),
                AppPaths.IconsDirectory(@"C:\install"));
        }

        [Fact]
        public void ToStored_MakesNewIconPathRelativeToExecutableDirectory()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "ft-apppaths");
            string iconPath = Path.Combine(AppPaths.IconsDirectory(baseDir), "d1.ico");

            string stored = AppPaths.ToStored(baseDir, iconPath);

            Assert.Equal(Path.Combine(AppPaths.WorkDirectoryName, "icons", "d1.ico"), stored);
        }

        [Fact]
        public void SettingsPath_SitsNextToExe()
        {
            Assert.Equal(
                Path.Combine(@"C:\install", SettingsStore.FileName),
                AppPaths.SettingsPath(@"C:\install"));
        }

        [Fact]
        public void MigrateLegacyDirectories_MovesFoldersAndPreservesConflicts()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "foldertools-workdir-" + Guid.NewGuid().ToString("N"));
            string workDir = AppPaths.WorkDirectory(baseDir);
            try
            {
                foreach (string name in new[] { "remote-tools", "remote-config", "FolderTools_dlls", "icons" })
                {
                    Directory.CreateDirectory(Path.Combine(baseDir, name));
                    File.WriteAllText(Path.Combine(baseDir, name, "old.txt"), "old-" + name);
                }

                string newDllDirectory = Path.Combine(workDir, "FolderTools_dlls");
                Directory.CreateDirectory(newDllDirectory);
                File.WriteAllText(Path.Combine(newDllDirectory, "same.dll"), "current");
                File.WriteAllText(Path.Combine(baseDir, "FolderTools_dlls", "same.dll"), "legacy");

                WorkDirectoryMigration.MigrateLegacyDirectories(baseDir);

                foreach (string name in new[] { "remote-tools", "remote-config", "FolderTools_dlls", "icons" })
                {
                    Assert.False(Directory.Exists(Path.Combine(baseDir, name)));
                    Assert.Equal("old-" + name, File.ReadAllText(Path.Combine(workDir, name, "old.txt")));
                }
                Assert.Equal("current", File.ReadAllText(Path.Combine(newDllDirectory, "same.dll")));
                Assert.Equal("legacy", File.ReadAllText(Path.Combine(workDir, "_migration-backup", "FolderTools_dlls", "same.dll")));
                Assert.Equal(Path.Combine(workDir, "icons", "old.txt"), AppPaths.ResolveIcon(baseDir, Path.Combine("icons", "old.txt")));
            }
            finally
            {
                if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
            }
        }
    }
}
