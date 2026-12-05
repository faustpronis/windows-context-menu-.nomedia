using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FolderTools.Core
{
    /// <summary>
    /// Reads and writes <see cref="FolderToolsSettings"/> as JSON.
    ///
    /// The file sits next to the executable, which keeps settings portable with the
    /// program and avoids the registry for anything larger than a single value. The
    /// exe path is registered in HKCU, so moving the folder breaks the menu anyway;
    /// keeping settings beside the exe means one move, not two.
    /// </summary>
    public static class SettingsStore
    {
        public const string FileName = "FolderTools.settings.json";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string DefaultPath(string baseDirectory)
        {
            return Path.Combine(baseDirectory, FileName);
        }

        /// <summary>Loads settings, returning empty settings when the file is absent.</summary>
        public static FolderToolsSettings Load(string path)
        {
            if (!File.Exists(path))
            {
                return new FolderToolsSettings();
            }

            string text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new FolderToolsSettings();
            }

            try
            {
                return FromJson(JsonNode.Parse(text) as JsonObject);
            }
            catch (JsonException)
            {
                // A hand-edited or truncated file must not make the whole tool unusable:
                // the menu then falls back to its built-in entries.
                return new FolderToolsSettings();
            }
        }

        /// <summary>
        /// Writes settings, creating the directory if needed.
        ///
        /// The new content is written to a temporary file and then swapped in with
        /// File.Replace, so an interrupted save leaves either the old file or the new
        /// one, never a truncated file and never no file at all.
        /// </summary>
        public static void Save(string path, FolderToolsSettings settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = path + ".tmp";
            File.WriteAllText(temp, ToJson(settings).ToJson(), Utf8NoBom);

            if (File.Exists(path))
            {
                string backup = path + ".bak";
                File.Replace(temp, path, backup, true);
                TryDelete(backup);
            }
            else
            {
                File.Move(temp, path);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
        }

        public static JsonObject ToJson(FolderToolsSettings settings)
        {
            var categories = new JsonArray();
            foreach (DestinationCategory category in settings.Categories)
            {
                categories.Add(new JsonObject()
                    .Add("id", category.Id)
                    .Add("name", category.Name));
            }

            var destinations = new JsonArray();
            foreach (Destination destination in settings.Destinations)
            {
                var entry = new JsonObject()
                    .Add("id", destination.Id)
                    .Add("name", destination.Name)
                    .Add("path", destination.Path)
                    .Add("patterns", destination.Patterns);

                if (!string.IsNullOrWhiteSpace(destination.Category))
                {
                    entry.Add("category", destination.Category);
                }

                if (!string.IsNullOrWhiteSpace(destination.IconPath))
                {
                    entry.Add("icon", destination.IconPath);
                }

                if (destination.Type == DestinationType.Sftp)
                {
                    entry.Add("type", "sftp")
                        .Add("sftpHost", destination.SftpHost ?? string.Empty)
                        .Add("sftpPort", destination.SftpPort)
                        .Add("sftpRemotePath", destination.SftpRemotePath ?? string.Empty);
                    if (!string.IsNullOrWhiteSpace(destination.SftpHostKeyFingerprint))
                    {
                        entry.Add("sftpHostKeyFingerprint", destination.SftpHostKeyFingerprint);
                    }

                    var fallbacks = new JsonArray();
                    foreach (SftpEndpoint endpoint in destination.SftpFallbacks ?? new List<SftpEndpoint>())
                    {
                        var backup = new JsonObject()
                            .Add("host", endpoint.Host ?? string.Empty)
                            .Add("port", endpoint.Port);
                        if (!string.IsNullOrWhiteSpace(endpoint.HostKeyFingerprint))
                        {
                            backup.Add("hostKeyFingerprint", endpoint.HostKeyFingerprint);
                        }
                        if (!string.IsNullOrWhiteSpace(endpoint.RemotePath)) backup.Add("remotePath", endpoint.RemotePath);
                        if (!string.IsNullOrWhiteSpace(endpoint.Username)) backup.Add("username", endpoint.Username);
                        if (!string.IsNullOrWhiteSpace(endpoint.PasswordEncrypted)) backup.Add("passwordEncrypted", endpoint.PasswordEncrypted);

                        fallbacks.Add(backup);
                    }

                    entry.Add("sftpFallbacks", fallbacks)
                        .Add("sftpChmodExtensions", destination.SftpChmodExtensions ?? new List<string>())
                        .Add("sftpChmodMode", string.IsNullOrWhiteSpace(destination.SftpChmodMode) ? "0644" : destination.SftpChmodMode);
                    if (!string.IsNullOrWhiteSpace(destination.SftpStartPath))
                    {
                        entry.Add("sftpStartPath", destination.SftpStartPath);
                    }
                    var bookmarks = new JsonArray();
                    foreach (SftpBookmark bookmark in destination.SftpBookmarks ?? new List<SftpBookmark>())
                    {
                        var item = new JsonObject()
                            .Add("id", bookmark.Id)
                            .Add("name", bookmark.Name)
                            .Add("path", bookmark.Path)
                            .Add("category", bookmark.Category ?? string.Empty);
                        if (!string.IsNullOrWhiteSpace(bookmark.FileMode)) item.Add("fileMode", bookmark.FileMode);
                        if (!string.IsNullOrWhiteSpace(bookmark.DirectoryMode)) item.Add("directoryMode", bookmark.DirectoryMode);
                        if (bookmark.UserId.HasValue) item.Add("userId", bookmark.UserId.Value);
                        if (bookmark.GroupId.HasValue) item.Add("groupId", bookmark.GroupId.Value);
                        bookmarks.Add(item);
                    }
                    entry.Add("sftpBookmarks", bookmarks);
                    if (!string.IsNullOrWhiteSpace(destination.SftpUsername))
                    {
                        entry.Add("sftpUsername", destination.SftpUsername);
                    }
                    if (!string.IsNullOrWhiteSpace(destination.SftpPasswordEncrypted))
                    {
                        entry.Add("sftpPasswordEncrypted", destination.SftpPasswordEncrypted);
                    }
                }
                else if (destination.Type == DestinationType.Cloud)
                {
                    entry.Add("type", "cloud")
                        .Add("cloudEngine", string.Equals(destination.CloudEngine, "bclone", StringComparison.OrdinalIgnoreCase) ? "bclone" : "rclone")
                        .Add("cloudRemote", destination.CloudRemoteName ?? string.Empty)
                        .Add("cloudPath", destination.CloudPath ?? string.Empty);
                }

                destinations.Add(entry);
            }

            var root = new JsonObject()
                .Add("schemaVersion", settings.SchemaVersion)
                .Add("categories", categories)
                .Add("destinations", destinations)
                .Add("remoteEngine", string.Equals(settings.RemoteEngine, "bclone", StringComparison.OrdinalIgnoreCase) ? "bclone" : "rclone");

            if (!string.IsNullOrWhiteSpace(settings.DeskEditPath))
            {
                root.Add("deskEditPath", settings.DeskEditPath);
            }

            if (settings.ShowSuccess)
            {
                root.Add("showSuccess", true);
            }
            if (settings.LogErrors)
            {
                root.Add("logErrors", true);
            }
            if (!string.IsNullOrWhiteSpace(settings.MasterPasswordHint))
            {
                root.Add("masterPasswordHint", settings.MasterPasswordHint);
            }

            return root;
        }

        /// <summary>
        /// Rebuilds settings from JSON, tolerating missing fields. Unknown members are
        /// ignored so a newer file can still be read by an older build.
        /// </summary>
        public static FolderToolsSettings FromJson(JsonObject? root)
        {
            var settings = new FolderToolsSettings();
            if (root == null)
            {
                return settings;
            }

            settings.SchemaVersion = root.GetInt("schemaVersion", 1);
            settings.DeskEditPath = root.GetString("deskEditPath");
            settings.ShowSuccess = root.GetBool("showSuccess", false);
            settings.LogErrors = root.GetBool("logErrors", false);
            settings.RemoteEngine = string.Equals(root.GetString("remoteEngine"), "bclone", StringComparison.OrdinalIgnoreCase) ? "bclone" : "rclone";
            settings.MasterPasswordHint = root.GetString("masterPasswordHint");

            JsonArray? categories = root.GetArray("categories");
            if (categories != null)
            {
                foreach (JsonNode item in categories.Items)
                {
                    if (item is JsonObject category)
                    {
                        settings.Categories.Add(new DestinationCategory(
                            category.GetString("id") ?? Guid.NewGuid().ToString("N"),
                            category.GetString("name") ?? string.Empty));
                    }
                }
            }

            JsonArray? destinations = root.GetArray("destinations");
            if (destinations != null)
            {
                foreach (JsonNode item in destinations.Items)
                {
                    if (!(item is JsonObject entry))
                    {
                        continue;
                    }

                    var patterns = new List<string>();
                    JsonArray? patternArray = entry.GetArray("patterns");
                    if (patternArray != null)
                    {
                        foreach (JsonNode pattern in patternArray.Items)
                        {
                            if (pattern is JsonString text && !string.IsNullOrWhiteSpace(text.Value))
                            {
                                patterns.Add(text.Value);
                            }
                        }
                    }

                    var destination = new Destination(
                        entry.GetString("id") ?? Guid.NewGuid().ToString("N"),
                        entry.GetString("name") ?? string.Empty,
                        entry.GetString("path") ?? string.Empty,
                        patterns)
                    {
                        Category = entry.GetString("category"),
                        IconPath = entry.GetString("icon"),
                        Type = string.Equals(entry.GetString("type"), "sftp", StringComparison.OrdinalIgnoreCase)
                            ? DestinationType.Sftp
                            : string.Equals(entry.GetString("type"), "cloud", StringComparison.OrdinalIgnoreCase)
                                ? DestinationType.Cloud
                                : DestinationType.Local,
                        SftpHost = entry.GetString("sftpHost"),
                        SftpPort = entry.GetInt("sftpPort", 22),
                        SftpRemotePath = entry.GetString("sftpRemotePath"),
                        SftpStartPath = entry.GetString("sftpStartPath"),
                        SftpHostKeyFingerprint = entry.GetString("sftpHostKeyFingerprint"),
                        SftpFallbacks = ReadSftpFallbacks(entry),
                        SftpBookmarks = ReadSftpBookmarks(entry),
                        SftpChmodExtensions = ReadStringArray(entry.GetArray("sftpChmodExtensions")),
                        SftpChmodMode = entry.GetString("sftpChmodMode") ?? "0644",
                        SftpUsername = entry.GetString("sftpUsername"),
                        SftpPasswordEncrypted = entry.GetString("sftpPasswordEncrypted"),
                        CloudEngine = entry.GetString("cloudEngine"),
                        CloudRemoteName = entry.GetString("cloudRemote"),
                        CloudPath = entry.GetString("cloudPath")
                    };
                    settings.Destinations.Add(destination);
                }
            }

            return settings;
        }

        private static List<SftpBookmark> ReadSftpBookmarks(JsonObject entry)
        {
            var result = new List<SftpBookmark>();
            JsonArray? array = entry.GetArray("sftpBookmarks");
            if (array == null) return result;
            foreach (JsonNode node in array.Items)
            {
                if (!(node is JsonObject item)) continue;
                string path = item.GetString("path") ?? string.Empty;
                string name = item.GetString("name") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(name)) continue;
                int? userId = ReadOptionalNonNegativeInt(item, "userId");
                int? groupId = ReadOptionalNonNegativeInt(item, "groupId");
                result.Add(new SftpBookmark
                {
                    Id = item.GetString("id") ?? Guid.NewGuid().ToString("N"),
                    Name = name,
                    Path = path,
                    Category = item.GetString("category") ?? string.Empty,
                    FileMode = item.GetString("fileMode"),
                    DirectoryMode = item.GetString("directoryMode"),
                    UserId = userId,
                    GroupId = groupId
                });
            }
            return result;
        }

        private static int? ReadOptionalNonNegativeInt(JsonObject item, string key)
        {
            int value = item.GetInt(key, -1);
            return value >= 0 ? (int?)value : null;
        }

        private static List<SftpEndpoint> ReadSftpFallbacks(JsonObject entry)
        {
            var result = new List<SftpEndpoint>();
            JsonArray? array = entry.GetArray("sftpFallbacks");
            if (array == null)
            {
                return result;
            }

            foreach (JsonNode item in array.Items)
            {
                if (item is JsonObject endpoint)
                {
                    string host = endpoint.GetString("host") ?? string.Empty;
                    int port = endpoint.GetInt("port", 22);
                    if (!string.IsNullOrWhiteSpace(host) && port >= 1 && port <= 65535)
                    {
                        result.Add(new SftpEndpoint
                        {
                            Host = host,
                            Port = port,
                            HostKeyFingerprint = endpoint.GetString("hostKeyFingerprint"),
                            RemotePath = endpoint.GetString("remotePath"),
                            Username = endpoint.GetString("username"),
                            PasswordEncrypted = endpoint.GetString("passwordEncrypted")
                        });
                    }
                }
            }

            return result;
        }

        private static List<string> ReadStringArray(JsonArray? array)
        {
            var result = new List<string>();
            if (array == null)
            {
                return result;
            }

            foreach (JsonNode item in array.Items)
            {
                if (item is JsonString text && !string.IsNullOrWhiteSpace(text.Value))
                {
                    result.Add(text.Value);
                }
            }

            return result;
        }
    }
}
