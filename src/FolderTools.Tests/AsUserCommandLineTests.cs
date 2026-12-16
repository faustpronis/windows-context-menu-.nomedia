using System;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    /// <summary>
    /// The as-user verbs arrive from the registry as "asuser-&lt;action> &lt;sid> &lt;target> [app]", so the
    /// parse order is the contract between the registered command line and the launcher.
    /// </summary>
    public class AsUserCommandLineTests
    {
        private const string Sid = "S-1-5-21-1000-1001-1002-1001";

        [Theory]
        [InlineData("asuser-run", AsUserMenuLayout.RunAsCommand)]
        [InlineData("asuser-open", AsUserMenuLayout.OpenAsCommand)]
        public void ActionVerbsKeepSidTargetAndVerbName(string verb, string expectedAction)
        {
            ParsedCommand command = CommandLine.Parse(new[] { verb, Sid, @"C:\Data\report.pdf" });

            Assert.Equal(CommandKind.AsUser, command.Kind);
            Assert.Equal(Sid, command.Folder);
            Assert.Equal(expectedAction, command.Value);
            Assert.Equal(@"C:\Data\report.pdf", Assert.Single(command.Items));
        }

        [Fact]
        public void OpenWithKeepsTheAppIdAfterTheTarget()
        {
            ParsedCommand command = CommandLine.Parse(
                new[] { "asuser-open-with", Sid, @"C:\Data\a.txt", "NOTEPAD" });

            Assert.Equal(CommandKind.AsUser, command.Kind);
            Assert.Equal(AsUserMenuLayout.OpenAsWithCommand, command.Value);
            Assert.Equal(2, command.Items.Count);
            Assert.Equal(@"C:\Data\a.txt", command.Items[0]);
            Assert.Equal("NOTEPAD", command.Items[1]);
        }

        [Fact]
        public void ExecuteCarriesTheOneShotRequestFile()
        {
            ParsedCommand command = CommandLine.Parse(new[] { "asuser-execute", @"C:\Temp\FolderTools\asuser-1.request" });

            Assert.Equal(CommandKind.AsUserExecute, command.Kind);
            Assert.Equal(@"C:\Temp\FolderTools\asuser-1.request", Assert.Single(command.Items));
        }

        [Fact]
        public void CatalogCommandsKeepTheirArgumentList()
        {
            ParsedCommand command = CommandLine.Parse(
                new[] { "asuser-apps", "add", @"C:\Tools\7-Zip\7zFM.exe", "Архив" });

            Assert.Equal(CommandKind.AsUserApps, command.Kind);
            Assert.Equal("add", command.Value);
            Assert.Equal(@"C:\Tools\7-Zip\7zFM.exe", command.Items[0]);
            Assert.Equal("Архив", command.Items[1]);
        }

        [Fact]
        public void CopyPathsStillWinsOverTheAsUserVerbs()
        {
            Assert.Equal(CommandKind.CopyPaths, CommandLine.Parse(new[] { "copy-paths", @"C:\Data\a.txt" }).Kind);
        }
    }
}
