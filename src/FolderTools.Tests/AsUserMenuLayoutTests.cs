using System;
using System.Collections.Generic;
using System.Linq;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    /// <summary>
    /// Pins the shape of the "as another user" registration: which shell objects each verb is
    /// visible on, that every account is addressed by SID, and that the prompt rule is decided in
    /// core rather than in the UI.
    /// </summary>
    public class AsUserMenuLayoutTests
    {
        private const string Exe = @"C:\Tools\FolderTools\FolderTools.exe";

        private static readonly UserAccount Current =
            new UserAccount("user", "user", "S-1-5-21-1000-1001-1002-1001", UserAccountKind.Current, true);
        private static readonly UserAccount Ti =
            new UserAccount("TrustedInstaller", "TrustedInstaller", "S-1-5-80-3679282961-1", UserAccountKind.TrustedInstaller, false);
        private static readonly UserAccount System =
            new UserAccount("SYSTEM", "Local System", "S-1-5-18", UserAccountKind.System, false);
        private static readonly UserAccount Alice =
            new UserAccount("alice", "alice", "S-1-5-21-1000-1001-1002-1003", UserAccountKind.Regular, true);
        private static readonly UserAccount Guest =
            new UserAccount("guest", "guest", "S-1-5-21-1000-1001-1002-1004", UserAccountKind.Regular, false);

        private static IReadOnlyList<RegistryEntry> Build()
        {
            var apps = new List<AssociatedApp>
            {
                new AssociatedApp("Блокнот", @"C:\Windows\System32\notepad.exe"),
                new AssociatedApp("7-Zip", @"C:\Program Files\7-Zip\7zFM.exe")
            };
            return AsUserMenuLayout.Build(Exe, new[] { Alice, System, Current, Ti, Guest }, apps);
        }

        [Fact]
        public void RunAsIsRegisteredOnEveryConfiguredExtension()
        {
            IReadOnlyList<RegistryEntry> entries = Build();

            Assert.Contains(entries, e => e.KeyPath == @"Software\Classes\SystemFileAssociations\.exe\shell\FolderTools.RunAs"
                                          && e.Name == "MUIVerb" && e.Value == AsUserMenuLayout.RunAsLabel);
            Assert.Contains(entries, e => e.KeyPath == @"Software\Classes\SystemFileAssociations\.ps1\shell\FolderTools.RunAs"
                                          && e.Name == "ExtendedSubCommandsKey" && e.Value == AsUserMenuLayout.RunAsVerbStore);
            Assert.DoesNotContain(entries, e => e.KeyPath.Contains(@"SystemFileAssociations\.txt"));
        }

        [Fact]
        public void OpenAsVerbsLiveInTheFilesStore()
        {
            IReadOnlyList<RegistryEntry> entries = Build();

            Assert.Contains(entries, e => e.KeyPath == @"Software\Classes\*\shell\FolderTools\ExtendedSubCommandsKey\Shell\07openas"
                                          && e.Name == "ExtendedSubCommandsKey" && e.Value == AsUserMenuLayout.OpenAsVerbStore);
            Assert.Contains(entries, e => e.KeyPath == @"Software\Classes\*\shell\FolderTools\ExtendedSubCommandsKey\Shell\08openaswith"
                                          && e.Name == "ExtendedSubCommandsKey" && e.Value == AsUserMenuLayout.OpenAsWithVerbStore);
            Assert.DoesNotContain(entries, e => e.KeyPath.EndsWith(@"Shell\07runas"));
        }

        [Theory]
        [InlineData(AsUserMenuLayout.RunAsVerbStore, AsUserMenuLayout.RunAsCommand)]
        [InlineData(AsUserMenuLayout.OpenAsVerbStore, AsUserMenuLayout.OpenAsCommand)]
        public void EveryAccountGetsItsOwnCommandCarryingTheSid(string store, string command)
        {
            IReadOnlyList<RegistryEntry> entries = Build();
            string shell = @"Software\Classes\" + store + @"\shell";

            List<RegistryEntry> verbs = entries
                .Where(e => e.Name == null
                            && e.KeyPath.StartsWith(shell, StringComparison.Ordinal)
                            && e.KeyPath.EndsWith(@"\command"))
                .ToList();

            Assert.Equal(5, verbs.Count);
            Assert.All(verbs, e => Assert.StartsWith("\"" + Exe + "\" " + command + " \"S-1-5-", e.Value));
            Assert.All(verbs, e => Assert.EndsWith("\"%1\"", e.Value));
            Assert.Contains(verbs, e => e.Value.Contains(Alice.Sid));
            Assert.Contains(verbs, e => e.Value.Contains(Ti.Sid));
            Assert.Contains(verbs, e => e.Value.Contains(System.Sid));
            Assert.Contains(verbs, e => e.Value.Contains(Guest.Sid));
        }

        [Fact]
        public void AccountsAreOrderedCurrentFirstThenTrustedInstaller()
        {
            IReadOnlyList<RegistryEntry> entries = Build();
            string shell = @"Software\Classes\" + AsUserMenuLayout.OpenAsVerbStore + @"\shell";

            Assert.Contains(entries, e => e.KeyPath == shell + @"\01USER" && e.Name == "MUIVerb" && e.Value == "user");
            Assert.Contains(entries, e => e.KeyPath == shell + @"\02TRUSTEDINSTALLER" && e.Name == "MUIVerb");
            Assert.Contains(entries, e => e.KeyPath == shell + @"\04ALICE" && e.Name == "MUIVerb");
        }

        [Fact]
        public void OpenAsWithNestsProgramsUnderEveryAccount()
        {
            IReadOnlyList<RegistryEntry> entries = Build();
            string accountKey = @"Software\Classes\FolderTools.OpenAsWith\shell\01USER";

            Assert.Contains(entries, e => e.KeyPath == accountKey && e.Name == "ExtendedSubCommandsKey"
                                          && e.Value == AsUserMenuLayout.OpenAsWithAppsStore);
            Assert.DoesNotContain(entries, e => e.KeyPath == accountKey + @"\command");

            List<RegistryEntry> apps = entries
                .Where(e => e.Name == null
                            && e.KeyPath.StartsWith(accountKey + @"\ExtendedSubCommandsKey\Shell", StringComparison.Ordinal))
                .ToList();

            Assert.Equal(2, apps.Count);
            Assert.Contains(apps, e => e.Value.Contains("asuser-open-with \"" + Current.Sid + "\" \"NOTEPAD\""));
            Assert.Contains(apps, e => e.Value.Contains("asuser-open-with \"" + Current.Sid + "\" \"7ZFM\""));
        }

        [Fact]
        public void SharedAppsStoreKeysAreScopedByAccount()
        {
            IReadOnlyList<RegistryEntry> entries = Build();
            string shell = @"Software\Classes\FolderTools.OpenAsWith.Apps\shell";

            List<string> keys = entries
                .Where(e => e.KeyPath.StartsWith(shell, StringComparison.Ordinal))
                .Select(e => e.KeyPath.Substring(shell.Length + 1).Split('\\')[0])
                .Distinct()
                .ToList();

            Assert.Equal(10, keys.Count);
            Assert.Contains("01USER_NOTEPAD", keys);
            Assert.Contains("02TRUSTEDINSTALLER_7ZFM", keys);
            Assert.Equal(10, entries.Count(e => e.Name == null && e.KeyPath.StartsWith(shell, StringComparison.Ordinal)));
        }

        [Fact]
        public void BuildWithoutAccountsProducesNothing()
        {
            Assert.Empty(AsUserMenuLayout.Build(Exe, Enumerable.Empty<UserAccount>()));
        }

        [Fact]
        public void CredentialPromptIsNeededOnlyForPasswordProtectedAccounts()
        {
            Assert.False(Current.NeedsCredentialPrompt);
            Assert.False(System.NeedsCredentialPrompt);
            Assert.False(Ti.NeedsCredentialPrompt);
            Assert.False(Guest.NeedsCredentialPrompt);
            Assert.True(Alice.NeedsCredentialPrompt);
        }

        [Theory]
        [InlineData("S-1-5-18", UserAccountKind.System)]
        [InlineData("S-1-5-19", UserAccountKind.Service)]
        [InlineData("S-1-5-20", UserAccountKind.Service)]
        [InlineData("S-1-5-80-123", UserAccountKind.TrustedInstaller)]
        [InlineData("S-1-5-21-1-2-3-1005", UserAccountKind.Regular)]
        public void SidClassificationUsesWellKnownAuthorities(string sid, UserAccountKind expected)
        {
            Assert.Equal(expected, UserAccount.ClassifySid(sid, Current.Sid, null));
        }

        [Fact]
        public void CurrentSidWinsOverEveryOtherClassification()
        {
            Assert.Equal(UserAccountKind.Current, UserAccount.ClassifySid("S-1-5-18", "S-1-5-18", null));
        }

        [Fact]
        public void AppIdComesFromTheExecutableName()
        {
            Assert.Equal("NOTEPAD", AssociatedApp.IdFromPath(@"C:\Windows\System32\notepad.exe"));
            Assert.Equal("7ZFM", AssociatedApp.IdFromPath(@"C:\Program Files\7-Zip\7zFM.exe"));
            Assert.Equal("APP", AssociatedApp.IdFromPath(@"C:\tools\!@#.exe"));
        }

        [Fact]
        public void BuildWithoutExecutableThrows()
        {
            Assert.Throws<ArgumentException>(() => AsUserMenuLayout.Build("  ", new[] { Current }));
        }
    }
}
