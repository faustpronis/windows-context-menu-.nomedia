using System.Collections.Generic;
using System.Linq;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    public class MenuLayoutTests
    {
        private const string Exe = @"C:\Tools\FolderTools\FolderTools.exe";

        [Theory]
        [InlineData(@"Software\Classes\Directory\Background\shell\FolderTools")]
        [InlineData(@"Software\Classes\Directory\shell\FolderTools")]
        [InlineData(@"Software\Classes\Drive\shell\FolderTools")]
        public void Build_RegistersMenuForEveryTarget(string parent)
        {
            var entries = MenuLayout.Build(Exe);

            Assert.Contains(entries, e => e.KeyPath == parent && e.Name == "MUIVerb" && e.Value == "FolderTools");
            Assert.Contains(entries, e => e.KeyPath == parent && e.Name == "Icon" && e.Value.Contains("FolderTools.exe"));
            string expectedStore = parent == @"Software\Classes\Directory\shell\FolderTools"
                ? MenuLayout.DirectoryVerbStore : MenuLayout.VerbStore;
            Assert.Contains(entries, e => e.KeyPath == parent && e.Name == "ExtendedSubCommandsKey" && e.Value == expectedStore);
        }

        [Theory]
        [InlineData(@"Software\Classes\Directory\Background\shell\FolderTools")]
        [InlineData(@"Software\Classes\Directory\shell\FolderTools")]
        [InlineData(@"Software\Classes\Drive\shell\FolderTools")]
        public void Build_UsesDocumentedExtendedSubCommandsKeySubkey(string parent)
        {
            var entries = MenuLayout.Build(Exe);
            string verbs = parent + @"\ExtendedSubCommandsKey\Shell";

            Assert.Contains(entries, e => e.KeyPath == verbs + @"\01nomedia\command");
            Assert.Contains(entries, e => e.KeyPath == verbs + @"\02deskedit\command");
            Assert.Contains(entries, e => e.KeyPath == verbs + @"\01nomedia" && e.Name == "MUIVerb" && e.Value == "Создать .nomedia");
            Assert.Contains(entries, e => e.KeyPath == verbs + @"\02deskedit" && e.Name == "MUIVerb");
        }

        [Fact]
        public void Build_PopulatesSharedVerbStore()
        {
            var entries = MenuLayout.Build(Exe);
            string verbs = MenuLayout.ClassesRoot + "\\" + MenuLayout.VerbStore + @"\shell";

            Assert.Contains(entries, e => e.KeyPath == verbs + @"\01nomedia\command");
            Assert.Contains(entries, e => e.KeyPath == verbs + @"\02deskedit\command");
        }

        [Fact]
        public void Build_PopulatesFolderRootVerbStoreWithBuiltInActions()
        {
            var entries = MenuLayout.Build(Exe);
            string verbs = MenuLayout.ClassesRoot + "\\" + MenuLayout.DirectoryVerbStore + @"\shell";

            Assert.Contains(entries, e => e.KeyPath == verbs + @"\01nomedia\command");
            Assert.Contains(entries, e => e.KeyPath == verbs + @"\02deskedit\command");
            Assert.Contains(entries, e => e.KeyPath == verbs + @"\90settings\command");
        }

        [Fact]
        public void Build_SettingsVerbHasApplicationIconInEveryRegistration()
        {
            var entries = MenuLayout.Build(Exe);
            var settingsVerbs = entries
                .Where(e => e.KeyPath.EndsWith(@"\90settings", System.StringComparison.Ordinal)
                            && e.Name == "MUIVerb")
                .ToList();

            Assert.NotEmpty(settingsVerbs);
            foreach (RegistryEntry verb in settingsVerbs)
            {
                Assert.Contains(entries, e => e.KeyPath == verb.KeyPath
                                              && e.Name == "Icon"
                                              && e.Value == "\"" + Exe + "\",0");
            }
        }

        [Fact]
        public void Build_CommandsQuoteExeAndPassFolderViaPercentV()
        {
            var entries = MenuLayout.Build(Exe);
            var commands = entries
                .Where(e => e.Name == null && e.KeyPath.EndsWith(@"\command"))
                .Select(e => e.Value)
                .ToList();

            // The settings verb opens a window and takes no folder argument.
            var folderCommands = commands.Where(c => !c.EndsWith(" settings")).ToList();

            // nomedia, deskedit and settings on three folder targets plus both folder
            // stores, settings twice on the files side, and copy-paths inline and in a
            // store for each of the four shell objects, the shared folder store once.
            Assert.Equal(24, commands.Count);
            Assert.All(commands, c => Assert.StartsWith("\"" + Exe + "\"", c));
            Assert.All(folderCommands, c => Assert.True(c.EndsWith("\"%V\"") || c.EndsWith("\"%1\""), c));
            Assert.Equal(7, commands.Count - folderCommands.Count);
            Assert.Contains(commands, c => c.Contains(" nomedia "));
            Assert.Contains(commands, c => c.Contains(" deskedit "));
        }

        [Fact]
        public void BuildCommand_ProducesQuotedInvocation()
        {
            Assert.Equal(
                "\"C:\\Tools\\FolderTools.exe\" nomedia \"%V\"",
                MenuLayout.BuildCommand(@"C:\Tools\FolderTools.exe", "nomedia"));
        }

        [Fact]
        public void Build_WithoutExecutable_Throws()
        {
            Assert.Throws<System.ArgumentException>(() => MenuLayout.Build("  "));
        }
    }
}
