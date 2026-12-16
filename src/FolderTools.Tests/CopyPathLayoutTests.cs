using System.Collections.Generic;
using System.Linq;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    /// <summary>
    /// "Копировать путь" is registered from MenuLayout, so the shell objects it must cover are
    /// pinned here: files, folder icons, the folder background and drive roots. Both fixed
    /// tokens are pinned too, because %1 is empty on a background click and %V is empty for a
    /// drive selection.
    /// </summary>
    public class CopyPathLayoutTests
    {
        private const string Exe = @"C:\Tools\FolderTools\FolderTools.exe";

        private static readonly List<RegistryEntry> Built = MenuLayout.Build(Exe).ToList();

        private static IEnumerable<RegistryEntry> CopyPathCommands =>
            Built.Where(e => e.Name == null && e.Value != null && e.Value.Contains("copy-paths"));

        [Theory]
        [InlineData(@"Software\Classes\Directory\Background\shell\FolderTools\ExtendedSubCommandsKey\Shell\06copypaths\command", "%V")]
        [InlineData(@"Software\Classes\Drive\shell\FolderTools\ExtendedSubCommandsKey\Shell\06copypaths\command", "%V")]
        [InlineData(@"Software\Classes\FolderTools.Menu\shell\06copypaths\command", "%V")]
        [InlineData(@"Software\Classes\*\shell\FolderTools\ExtendedSubCommandsKey\Shell\04copypaths\command", "%1")]
        [InlineData(@"Software\Classes\FolderTools.FileTools\shell\04copypaths\command", "%1")]
        [InlineData(@"Software\Classes\Directory\shell\FolderTools\ExtendedSubCommandsKey\Shell\06copypaths\command", "%1")]
        [InlineData(@"Software\Classes\FolderTools.DirectoryTools\shell\06copypaths\command", "%1")]
        public void CopyPathIsRegisteredForEveryShellObject(string keyPath, string token)
        {
            RegistryEntry entry = Built.SingleOrDefault(
                e => string.Equals(e.KeyPath, keyPath, System.StringComparison.OrdinalIgnoreCase));

            Assert.True(entry != null, "missing copy-paths command: " + keyPath);
            Assert.Contains("\"" + Exe + "\"", entry!.Value);
            Assert.Contains("\"" + token + "\"", entry.Value);
        }

        [Fact]
        public void TokenNeverMixesPercentVAndPercentOne()
        {
            foreach (RegistryEntry entry in CopyPathCommands)
            {
                bool hasV = entry.Value.Contains("\"%V\"");
                bool hasOne = entry.Value.Contains("\"%1\"");
                Assert.True(hasV ^ hasOne, "exactly one token expected: " + entry.Value);
            }
        }

        [Fact]
        public void EveryCopyPathVerbCarriesLabelAndIcon()
        {
            List<string> verbs = CopyPathCommands
                .Select(e => e.KeyPath.Substring(0, e.KeyPath.LastIndexOf('\\')))
                .Distinct()
                .ToList();

            Assert.NotEmpty(verbs);
            foreach (string verb in verbs)
            {
                Assert.Contains(Built, e => e.KeyPath == verb && e.Name == "MUIVerb" && e.Value == "Копировать путь");
                Assert.Contains(Built, e => e.KeyPath == verb && e.Name == "Icon" && e.Value == "\"" + Exe + "\",0");
            }
        }

        [Fact]
        public void SelectionModelMatchesTheCommandToken()
        {
            // A %1 verb is rerun by the shell once per selected item, so it needs
            // Player; a %V verb names one folder whatever the selection, so it must
            // not advertise a multi-selection model.
            foreach (RegistryEntry entry in CopyPathCommands)
            {
                string verb = entry.KeyPath.Substring(0, entry.KeyPath.LastIndexOf('\\'));
                bool perItem = entry.Value.Contains("\"%1\"");
                bool hasModel = Built.Any(e => e.KeyPath == verb && e.Name == "MultiSelectModel");
                Assert.Equal(perItem, hasModel);
            }
        }
    }
}
