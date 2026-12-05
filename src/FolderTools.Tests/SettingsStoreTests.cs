using System.Collections.Generic;
using System.IO;
using FolderTools.Core;
using Xunit;

namespace FolderTools.Tests
{
    public class SettingsStoreTests
    {
        [Fact]
        public void RoundTrip_KeepsDestinationsAndCategories()
        {
            var settings = new FolderToolsSettings();
            var category = new DestinationCategory("cat1", "Фото");
            settings.Categories.Add(category);
            settings.Destinations.Add(new Destination("d1", "Снимки", @"D:\Photos", new[] { "*.jpg", "*.jp!" })
            {
                Category = "cat1"
            });
            settings.Destinations.Add(new Destination("d2", "Прочее", @"D:\Other", new[] { "*" }));

            string json = SettingsStore.ToJson(settings).ToJson();
            FolderToolsSettings restored = SettingsStore.FromJson(JsonNode.Parse(json) as JsonObject);

            Assert.Equal(2, restored.Destinations.Count);
            Assert.Equal("Снимки", restored.Destinations[0].Name);
            Assert.Equal(@"D:\Photos", restored.Destinations[0].Path);
            Assert.Equal(new[] { "*.jpg", "*.jp!" }, restored.Destinations[0].Patterns);
            Assert.Equal("cat1", restored.Destinations[0].Category);
            Assert.Null(restored.Destinations[1].Category);
            Assert.Single(restored.Categories);
            Assert.Equal("Фото", restored.Categories[0].Name);
        }

        [Fact]
        public void RoundTrip_KeepsSftpDestinationButNeverContainsCredentials()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("remote-1", "Backup", string.Empty, new[] { "*.zip" })
            {
                Type = DestinationType.Sftp,
                SftpHost = "sftp.example.test",
                SftpPort = 2222,
                SftpRemotePath = "/uploads/backups",
                SftpHostKeyFingerprint = "SHA256:known-host-key",
                SftpFallbacks = new List<SftpEndpoint>
                {
                    new SftpEndpoint
                    {
                        Host = "10.0.0.8", Port = 22, HostKeyFingerprint = "SHA256:backup-key",
                        RemotePath = "/mnt/backups", Username = "backup-user",
                        PasswordEncrypted = "ft1$600000$backup-payload"
                    }
                },
                SftpChmodExtensions = new List<string> { ".sh", ".py" },
                SftpChmodMode = "0755",
                SftpUsername = "backup-user",
                SftpPasswordEncrypted = "ft1$600000$encrypted-test-payload"
            });
            settings.MasterPasswordHint = "пароль из менеджера паролей";

            string json = SettingsStore.ToJson(settings).ToJson();
            FolderToolsSettings restored = SettingsStore.FromJson(JsonNode.Parse(json) as JsonObject);
            Destination destination = Assert.Single(restored.Destinations);

            Assert.Equal(DestinationType.Sftp, destination.Type);
            Assert.Equal("sftp.example.test", destination.SftpHost);
            Assert.Equal(2222, destination.SftpPort);
            Assert.Equal("/uploads/backups", destination.EffectivePath);
            Assert.Equal("SHA256:known-host-key", destination.SftpHostKeyFingerprint);
            Assert.Equal("10.0.0.8", Assert.Single(destination.SftpFallbacks).Host);
            Assert.Equal("SHA256:backup-key", destination.SftpFallbacks[0].HostKeyFingerprint);
            Assert.Equal("/mnt/backups", destination.SftpFallbacks[0].RemotePath);
            Assert.Equal("backup-user", destination.SftpFallbacks[0].Username);
            Assert.Equal("ft1$600000$backup-payload", destination.SftpFallbacks[0].PasswordEncrypted);
            Assert.Equal(new[] { ".sh", ".py" }, destination.SftpChmodExtensions);
            Assert.Equal("0755", destination.SftpChmodMode);
            Assert.Equal("backup-user", destination.SftpUsername);
            Assert.Equal("ft1$600000$encrypted-test-payload", destination.SftpPasswordEncrypted);
            Assert.Equal("пароль из менеджера паролей", restored.MasterPasswordHint);
            Assert.DoesNotContain("cleartext-password", json, System.StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void RoundTrip_KeepsCloudDestinationEngineRemoteAndNestedPath()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("cloud-1", "Mega архив", string.Empty, new[] { "*.zip" })
            {
                Type = DestinationType.Cloud,
                CloudEngine = "rclone",
                CloudRemoteName = "mega",
                CloudPath = "Backups/2026"
            });

            string json = SettingsStore.ToJson(settings).ToJson();
            Destination destination = Assert.Single(SettingsStore.FromJson(JsonNode.Parse(json) as JsonObject).Destinations);

            Assert.Equal(DestinationType.Cloud, destination.Type);
            Assert.Equal("rclone", destination.CloudEngine);
            Assert.Equal("mega", destination.CloudRemoteName);
            Assert.Equal("Backups/2026", destination.CloudPath);
            Assert.Equal("Backups/2026", destination.EffectivePath);
            Assert.DoesNotContain("C:\\", json);
        }

        [Fact]
        public void CloudDestinationAtRemoteRoot_RoundTripsWithEmptyRelativePath()
        {
            var destination = new Destination("cloud-root", "Mega", string.Empty, new[] { "*.zip" })
            {
                Type = DestinationType.Cloud,
                CloudEngine = "rclone",
                CloudRemoteName = "mega",
                CloudPath = string.Empty
            };

            Destination restored = Assert.Single(SettingsStore.FromJson(SettingsStore.ToJson(new FolderToolsSettings
            {
                Destinations = new List<Destination> { destination }
            })).Destinations);

            Assert.Equal("mega", restored.CloudRemoteName);
            Assert.Equal(string.Empty, restored.EffectivePath);
        }

        [Fact]
        public void RoundTrip_KeepsSftpStartPathAndBookmarkMetadataPresets()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("r", "Remote", string.Empty, new[] { "[папка]" })
            {
                Type = DestinationType.Sftp,
                SftpStartPath = "/home/user",
                SftpBookmarks = new List<SftpBookmark>
                {
                    new SftpBookmark
                    {
                        Id = "b1", Name = "Scripts", Path = "/opt/scripts", Category = "Deploy",
                        FileMode = "0755", DirectoryMode = "0750", UserId = 1000, GroupId = 100
                    },
                    new SftpBookmark { Id = "b2", Name = "Archive", Path = "/archive", Category = "" }
                }
            });

            FolderToolsSettings restored = SettingsStore.FromJson(SettingsStore.ToJson(settings));
            Destination destination = Assert.Single(restored.Destinations);
            Assert.Equal("/home/user", destination.SftpStartPath);
            Assert.Equal(2, destination.SftpBookmarks.Count);
            SftpBookmark bookmark = destination.SftpBookmarks[0];
            Assert.Equal("Deploy", bookmark.Category);
            Assert.Equal("0755", bookmark.FileMode);
            Assert.Equal("0750", bookmark.DirectoryMode);
            Assert.Equal(1000, bookmark.UserId);
            Assert.Equal(100, bookmark.GroupId);
            Assert.Null(destination.SftpBookmarks[1].FileMode);
            Assert.Null(destination.SftpBookmarks[1].UserId);
        }

        [Fact]
        public void LegacySftpJson_WithoutStartPathOrBookmarksUsesEmptyDefaults()
        {
            var root = JsonNode.Parse("{\"destinations\":[{\"type\":\"sftp\",\"sftpHost\":\"host\"}]}") as JsonObject;
            Destination destination = Assert.Single(SettingsStore.FromJson(root).Destinations);
            Assert.Null(destination.SftpStartPath);
            Assert.Empty(destination.SftpBookmarks);
        }

        [Fact]
        public void Clone_DeepCopiesSftpBookmarksAndStartPath()
        {
            var original = new Destination("r", "Remote", string.Empty, new string[0])
            {
                SftpStartPath = "/initial",
                SftpBookmarks = new List<SftpBookmark> { new SftpBookmark { Name = "One", Path = "/one", UserId = 42 } }
            };
            Destination clone = original.Clone();
            clone.SftpBookmarks[0].Path = "/changed";
            clone.SftpBookmarks.Add(new SftpBookmark { Name = "Two", Path = "/two" });
            Assert.Equal("/one", original.SftpBookmarks[0].Path);
            Assert.Single(original.SftpBookmarks);
            Assert.Equal("/initial", clone.SftpStartPath);
        }

        [Fact]
        public void Json_EscapesWindowsPaths()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("d1", "A", @"C:\Temp\a", new[] { "*.txt" }));

            string json = SettingsStore.ToJson(settings).ToJson();

            Assert.Contains(@"C:\\Temp\\a", json);
            Assert.DoesNotContain("\t", json);
        }

        [Fact]
        public void Load_MissingFile_ReturnsEmptySettings()
        {
            FolderToolsSettings settings = SettingsStore.Load(Path.Combine(Path.GetTempPath(), "no-such-file.json"));

            Assert.Empty(settings.Destinations);
            Assert.Empty(settings.Categories);
        }

        [Fact]
        public void FromJson_ToleratesMissingFields()
        {
            var root = JsonNode.Parse("{\"destinations\":[{\"path\":\"D:\\\\X\"}]}") as JsonObject;

            FolderToolsSettings settings = SettingsStore.FromJson(root);

            Assert.Single(settings.Destinations);
            Assert.Equal(@"D:\X", settings.Destinations[0].Path);
            Assert.Empty(settings.Destinations[0].Patterns);
            Assert.NotNull(settings.Destinations[0].Id);
        }

        [Fact]
        public void FromJson_LegacySftpDefaultsToNoFallbackAndNoChmod()
        {
            var root = JsonNode.Parse("{\"destinations\":[{\"type\":\"sftp\",\"sftpHost\":\"old.example\"}]}") as JsonObject;

            Destination destination = Assert.Single(SettingsStore.FromJson(root).Destinations);

            Assert.Empty(destination.SftpFallbacks);
            Assert.Empty(destination.SftpChmodExtensions);
            Assert.Equal("0644", destination.SftpChmodMode);
        }

        [Fact]
        public void ReadSftpFallbacks_LegacyAddressWithoutOverridesRemainsValid()
        {
            const string legacy = "{\"destinations\":[{\"id\":\"r1\",\"name\":\"Remote\",\"type\":\"sftp\",\"sftpHost\":\"main.example\",\"sftpPort\":22,\"sftpRemotePath\":\"/data\",\"sftpFallbacks\":[{\"host\":\"backup.example\",\"port\":2222,\"hostKeyFingerprint\":\"SHA256:backup\"}]}]}";
            Destination restored = Assert.Single(SettingsStore.FromJson(JsonNode.Parse(legacy) as JsonObject).Destinations);
            SftpEndpoint fallback = Assert.Single(restored.SftpFallbacks);

            Assert.Equal("backup.example", fallback.Host);
            Assert.Equal(2222, fallback.Port);
            Assert.Equal("SHA256:backup", fallback.HostKeyFingerprint);
            Assert.Null(fallback.Username);
            Assert.Null(fallback.PasswordEncrypted);
            Assert.Null(fallback.RemotePath);
        }

        [Fact]
        public void Clone_CopiesSftpFallbacksAndChmodCollectionsIndependently()
        {
            var original = new Destination("remote-1", "Backup", string.Empty, new[] { "*.zip" })
            {
                Type = DestinationType.Sftp,
                SftpFallbacks = new List<SftpEndpoint>
                {
                    new SftpEndpoint
                    {
                        Host = "backup.example", Port = 2222, HostKeyFingerprint = "SHA256:backup",
                        RemotePath = "/data", Username = "backup-user", PasswordEncrypted = "ciphertext"
                    }
                },
                SftpChmodExtensions = new List<string> { ".sh" },
                SftpChmodMode = "0755",
                SftpUsername = "portable-user",
                SftpPasswordEncrypted = "encrypted-value"
            };

            Destination clone = original.Clone();
            clone.SftpFallbacks[0].Host = "changed.example";
            clone.SftpChmodExtensions.Add(".py");

            Assert.Equal("backup.example", original.SftpFallbacks[0].Host);
            clone.SftpFallbacks[0].PasswordEncrypted = "changed";
            Assert.Equal("ciphertext", original.SftpFallbacks[0].PasswordEncrypted);
            Assert.Equal(new[] { ".sh" }, original.SftpChmodExtensions);
            Assert.Equal("SHA256:backup", clone.SftpFallbacks[0].HostKeyFingerprint);
            Assert.Equal("/data", clone.SftpFallbacks[0].RemotePath);
            Assert.Equal("backup-user", clone.SftpFallbacks[0].Username);
            Assert.Equal("0755", clone.SftpChmodMode);
            Assert.Equal("portable-user", clone.SftpUsername);
            Assert.Equal("encrypted-value", clone.SftpPasswordEncrypted);
        }

        [Fact]
        public void FromJson_Null_ReturnsEmptySettings()
        {
            Assert.Empty(SettingsStore.FromJson(null).Destinations);
        }

        [Fact]
        public void Save_And_Load_OnDisk()
        {
            string path = Path.Combine(Path.GetTempPath(), "foldertools-test-settings.json");
            try
            {
                var settings = new FolderToolsSettings();
                settings.Destinations.Add(new Destination("d1", "A", @"D:\A", new[] { "*.txt" }));

                SettingsStore.Save(path, settings);
                FolderToolsSettings loaded = SettingsStore.Load(path);

                Assert.Single(loaded.Destinations);
                Assert.Equal(@"D:\A", loaded.Destinations[0].Path);
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }

        [Fact]
        public void Load_CorruptedFile_ReturnsEmptySettingsInsteadOfThrowing()
        {
            string path = Path.Combine(Path.GetTempPath(), "foldertools-broken.json");
            try
            {
                File.WriteAllText(path, "{ \"destinations\": [ {\"path\": }");

                FolderToolsSettings settings = SettingsStore.Load(path);

                Assert.Empty(settings.Destinations);
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }

        [Fact]
        public void Save_OverwritesExistingFileWithoutBackupLeftBehind()
        {
            string path = Path.Combine(Path.GetTempPath(), "foldertools-overwrite.json");
            try
            {
                var first = new FolderToolsSettings();
                first.Destinations.Add(new Destination("d1", "A", @"D:\A", new[] { "*.txt" }));
                SettingsStore.Save(path, first);

                var second = new FolderToolsSettings();
                second.Destinations.Add(new Destination("d2", "B", @"D:\B", new[] { "*.jpg" }));
                SettingsStore.Save(path, second);

                FolderToolsSettings loaded = SettingsStore.Load(path);
                Assert.Single(loaded.Destinations);
                Assert.Equal(@"D:\B", loaded.Destinations[0].Path);
                Assert.False(File.Exists(path + ".bak"));
                Assert.False(File.Exists(path + ".tmp"));
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }

        [Fact]
        public void Save_DoesNotLeaveTemporaryFile()
        {
            string path = Path.Combine(Path.GetTempPath(), "foldertools-tmp-check.json");
            try
            {
                SettingsStore.Save(path, new FolderToolsSettings());
                Assert.False(File.Exists(path + ".tmp"));
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    public class DestinationTests
    {
        [Fact]
        public void DisplayName_FallsBackToFolderName()
        {
            var destination = new Destination("d", string.Empty, @"D:\Share\Photos\", new List<string>());

            Assert.Equal("Photos", destination.DisplayName);
        }

        [Fact]
        public void DisplayName_PrefersConfiguredName()
        {
            var destination = new Destination("d", "  Мои фото  ", @"D:\Share\Photos", new List<string>());

            Assert.Equal("Мои фото", destination.DisplayName);
        }

        [Fact]
        public void IsEnabled_RequiresAtLeastOnePattern()
        {
            Assert.False(new Destination("d", "A", @"D:\A", new string[0]).IsEnabled);
            Assert.False(new Destination("d", "A", @"D:\A", new[] { "  " }).IsEnabled);
            Assert.True(new Destination("d", "A", @"D:\A", new[] { "*.txt" }).IsEnabled);
        }

        [Fact]
        public void EnabledDestinations_SkipsDisabledAndEmptyPaths()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("d1", "A", @"D:\A", new[] { "*.txt" }));
            settings.Destinations.Add(new Destination("d2", "B", @"D:\B", new string[0]));
            settings.Destinations.Add(new Destination("d3", "C", "  ", new[] { "*.txt" }));

            Assert.Single(settings.EnabledDestinations());
        }

        [Fact]
        public void EnabledDestinations_IncludesConfiguredCloudTransferTarget()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("cloud", "Mega", string.Empty, new[] { "*.zip" })
            {
                Type = DestinationType.Cloud,
                CloudEngine = "rclone",
                CloudRemoteName = "mega",
                CloudPath = "archive"
            });

            var enabled = Assert.Single(settings.EnabledDestinations());
            Assert.Equal(DestinationType.Cloud, enabled.Type);
        }

        [Fact]
        public void MiscOptions_RoundTripThroughJson()
        {
            var settings = new FolderToolsSettings
            {
                DeskEditPath = @"tools\DeskEdit.exe",
                ShowSuccess = true,
                LogErrors = true
            };

            var restored = SettingsStore.FromJson(SettingsStore.ToJson(settings));

            Assert.Equal(@"tools\DeskEdit.exe", restored.DeskEditPath);
            Assert.True(restored.ShowSuccess);
            Assert.True(restored.LogErrors);
        }

        [Fact]
        public void MiscOptions_DefaultToOffWhenAbsent()
        {
            var restored = SettingsStore.FromJson(SettingsStore.ToJson(new FolderToolsSettings()));

            Assert.Null(restored.DeskEditPath);
            Assert.False(restored.ShowSuccess);
            Assert.False(restored.LogErrors);
        }

        [Fact]
        public void Clone_CopiesMiscOptions()
        {
            var settings = new FolderToolsSettings { DeskEditPath = "d.exe", ShowSuccess = true, LogErrors = true, RemoteEngine = "bclone", MasterPasswordHint = "hint" };

            var clone = settings.Clone();

            Assert.Equal("d.exe", clone.DeskEditPath);
            Assert.True(clone.ShowSuccess);
            Assert.True(clone.LogErrors);
            Assert.Equal("bclone", clone.RemoteEngine);
            Assert.Equal("hint", clone.MasterPasswordHint);
        }

        [Fact]
        public void RemoteEngine_RoundTripsAndLegacyDefaultsToRclone()
        {
            var settings = new FolderToolsSettings { RemoteEngine = "bclone" };
            var restored = SettingsStore.FromJson(SettingsStore.ToJson(settings));
            var legacy = SettingsStore.FromJson(JsonNode.Parse("{}") as JsonObject);

            Assert.Equal("bclone", restored.RemoteEngine);
            Assert.Equal("rclone", legacy.RemoteEngine);
        }

        [Fact]
        public void IconPath_RoundTripsThroughJson()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("d1", "Text", @"D:\Text", new[] { "*.txt" })
            {
                IconPath = Path.Combine("icons", "d1.ico")
            });

            var restored = SettingsStore.FromJson(SettingsStore.ToJson(settings));

            Assert.Equal(Path.Combine("icons", "d1.ico"), restored.Destinations[0].IconPath);
        }

        [Fact]
        public void IconPath_OmittedWhenNotSet()
        {
            var settings = new FolderToolsSettings();
            settings.Destinations.Add(new Destination("d1", "Text", @"D:\Text", new[] { "*.txt" }));

            string json = SettingsStore.ToJson(settings).ToJson();

            Assert.DoesNotContain("\"icon\"", json);
        }
    }
}
