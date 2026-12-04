using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using FolderTools.Core;

namespace FolderTools.App
{
    internal enum RemoteEngine
    {
        Rclone,
        Bclone
    }

    internal sealed class RemoteProviderInfo
    {
        public RemoteProviderInfo(string name, string description,
            IReadOnlyList<RemoteConfigOption> options)
        {
            Name = name;
            Description = description;
            Options = options;
        }

        public string Name { get; }
        public string Description { get; }
        public IReadOnlyList<RemoteConfigOption> Options { get; }
        public override string ToString() => string.IsNullOrWhiteSpace(Description) ? Name : Name + " — " + Description;
    }

    internal sealed class RemoteTestResult
    {
        public RemoteTestResult(string remote, bool success, string message)
        {
            Remote = remote;
            Success = success;
            Message = message;
        }

        public string Remote { get; }
        public bool Success { get; }
        public string Message { get; }
    }

    internal sealed class RemoteConfigExample
    {
        public RemoteConfigExample(string value, string help)
        {
            Value = value;
            Help = help;
        }
        public string Value { get; }
        public string Help { get; }
    }

    internal sealed class RemoteConfigOption
    {
        public RemoteConfigOption(string name, string help, string type, string defaultValue,
            bool required, bool isPassword, bool exclusive, IReadOnlyList<RemoteConfigExample> examples,
            bool advanced = false)
        {
            Name = name;
            Help = help;
            Type = type;
            DefaultValue = defaultValue;
            Required = required;
            IsPassword = isPassword;
            Exclusive = exclusive;
            Examples = examples;
            Advanced = advanced;
        }
        public string Name { get; }
        public string Help { get; }
        public string Type { get; }
        public string DefaultValue { get; }
        public bool Required { get; }
        public bool IsPassword { get; }
        public bool Exclusive { get; }
        public IReadOnlyList<RemoteConfigExample> Examples { get; }
        public bool Advanced { get; }
    }

    internal sealed class RemoteConfigStep
    {
        public RemoteConfigStep(string state, RemoteConfigOption? option, string error)
        {
            State = state;
            Option = option;
            Error = error;
        }
        public string State { get; }
        public RemoteConfigOption? Option { get; }
        public string Error { get; }
        public bool IsComplete => State.Length == 0;
    }

    /// <summary>Manages the optional external rclone/bclone executable and its private config.</summary>
    internal static class RcloneBackendManager
    {
        // Provider catalogues can be large, especially in forks with additional
        // backends. Keep captured process output bounded without corrupting JSON silently.
        private const int MaxCaptureBytes = 32 * 1024 * 1024;

        public static string RuntimeDirectory => Path.Combine(AppPaths.WorkDirectory(AppDomain.CurrentDomain.BaseDirectory), "remote-tools");
        public static string ConfigDirectory => Path.Combine(AppPaths.WorkDirectory(AppDomain.CurrentDomain.BaseDirectory), "remote-config");

        public static string ExecutablePath(RemoteEngine engine)
        {
            return Path.Combine(RuntimeDirectory, engine == RemoteEngine.Rclone ? "rclone.exe" : "bclone.exe");
        }

        public static string ConfigPath(RemoteEngine engine)
        {
            return Path.Combine(ConfigDirectory, engine == RemoteEngine.Rclone ? "rclone.conf" : "bclone.conf");
        }

        public static string GetVersion(RemoteEngine engine)
        {
            string exe = ExecutablePath(engine);
            if (!File.Exists(exe))
            {
                return "не установлен";
            }

            ProcessResult result = Run(engine, new[] { "version" }, null, false);
            if (result.ExitCode != 0)
            {
                return "ошибка запуска: " + FirstLine(result.Error);
            }
            return FirstLine(result.Output);
        }

        public static void InstallOrUpdate(RemoteEngine engine)
        {
            string repo = engine == RemoteEngine.Rclone ? "rclone/rclone" : "BenjiThatFoxGuy/bclone";
            string exeName = engine == RemoteEngine.Rclone ? "rclone.exe" : "bclone.exe";
            string assetPrefix = engine == RemoteEngine.Rclone ? "rclone-" : "bclone-";
            string apiUrl = "https://api.github.com/repos/" + repo + "/releases/latest";
            string downloadUrl;
            string expectedDigest;
            using (var client = new WebClient())
            {
                client.Headers[HttpRequestHeader.UserAgent] = "FolderTools";
                string json = client.DownloadString(apiUrl);
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxCaptureBytes };
                var release = serializer.DeserializeObject(json) as IDictionary<string, object>;
                var assets = release != null && release.TryGetValue("assets", out object? assetsValue)
                    ? assetsValue as object[]
                    : null;
                IDictionary<string, object>? asset = assets?
                    .OfType<IDictionary<string, object>>()
                    .FirstOrDefault(item =>
                        item.TryGetValue("name", out object? name) &&
                        Convert.ToString(name, System.Globalization.CultureInfo.InvariantCulture) != null &&
                        Convert.ToString(name, System.Globalization.CultureInfo.InvariantCulture)!.StartsWith(assetPrefix, StringComparison.OrdinalIgnoreCase) &&
                        Convert.ToString(name, System.Globalization.CultureInfo.InvariantCulture)!.IndexOf("windows-amd64.zip", StringComparison.OrdinalIgnoreCase) >= 0);
                if (asset == null || !asset.TryGetValue("browser_download_url", out object? urlValue))
                {
                    throw new InvalidOperationException("В последнем GitHub-релизе " + repo + " не найден Windows x64 ZIP-архив.");
                }
                downloadUrl = Convert.ToString(urlValue, System.Globalization.CultureInfo.InvariantCulture) ??
                              throw new InvalidOperationException("GitHub не вернул ссылку на архив.");
                if (!asset.TryGetValue("digest", out object? digestValue) ||
                    !(Convert.ToString(digestValue, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)
                    .StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("GitHub Releases API не предоставил SHA-256 для архива. Загрузка отменена.");
                }
                expectedDigest = Convert.ToString(digestValue, System.Globalization.CultureInfo.InvariantCulture)!.Substring("sha256:".Length);
            }

            Directory.CreateDirectory(RuntimeDirectory);
            string tempZip = Path.Combine(RuntimeDirectory, Guid.NewGuid().ToString("N") + ".zip");
            string tempExe = Path.Combine(RuntimeDirectory, exeName + ".new");
            try
            {
                using (var client = new WebClient())
                {
                    client.Headers[HttpRequestHeader.UserAgent] = "FolderTools";
                    client.DownloadFile(downloadUrl, tempZip);
                }

                using (var sha256 = System.Security.Cryptography.SHA256.Create())
                using (var archiveStream = File.OpenRead(tempZip))
                {
                    string actualDigest = BitConverter.ToString(sha256.ComputeHash(archiveStream)).Replace("-", string.Empty);
                    if (!string.Equals(actualDigest, expectedDigest, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("SHA-256 загруженного архива не совпадает с GitHub Releases API. Архив не установлен.");
                    }
                }

                bool extracted = false;
                using (ZipArchive archive = ZipFile.OpenRead(tempZip))
                {
                    ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(item =>
                        string.Equals(Path.GetFileName(item.FullName), exeName, StringComparison.OrdinalIgnoreCase));
                    if (entry == null)
                    {
                        throw new InvalidDataException("В загруженном архиве не найден " + exeName + ".");
                    }
                    using (Stream input = entry.Open())
                    using (var output = new FileStream(tempExe, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                        output.Flush(true);
                    }
                    extracted = true;
                }

                if (!extracted || new FileInfo(tempExe).Length < 1024 * 1024)
                {
                    throw new InvalidDataException("Загруженный исполняемый файл неожиданно мал или повреждён.");
                }

                string finalExe = ExecutablePath(engine);
                if (File.Exists(finalExe))
                {
                    string backup = finalExe + ".old";
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Replace(tempExe, finalExe, backup, true);
                    try { File.Delete(backup); } catch (IOException) { }
                }
                else
                {
                    File.Move(tempExe, finalExe);
                }

                string version = GetVersion(engine);
                if (version.StartsWith("ошибка", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Файл установлен, но проверка версии не прошла: " + version);
                }
            }
            finally
            {
                TryDelete(tempZip);
                TryDelete(tempExe);
            }
        }

        public static IReadOnlyList<RemoteProviderInfo> GetProviders(RemoteEngine engine, string? configPassword = null)
        {
            ProcessResult result = Run(engine, new[] { "config", "providers" }, configPassword, true);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
            }

            if (result.Output.IndexOf("[вывод ограничен]", StringComparison.Ordinal) >= 0)
            {
                throw new InvalidDataException("Список backend-ов от rclone/bclone превышает лимит захвата вывода (32 МиБ); JSON был усечён.");
            }

            IReadOnlyList<RemoteProviderDefinition> providers;
            try
            {
                providers = RemoteProviderCatalog.Parse(result.Output);
            }
            catch (JsonException)
            {
                string preview = string.Join(" ", result.Output.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));
                if (preview.Length > 240) preview = preview.Substring(0, 240) + "…";
                throw new InvalidDataException("Backend-ы не распознаны: формат JSON rclone/bclone неизвестен. Начало вывода: " + preview);
            }

            return providers
                .Select(provider => new RemoteProviderInfo(provider.Name, provider.Description,
                    provider.Options.Select(option => new RemoteConfigOption(option.Name, option.Help,
                        option.Type, option.DefaultValue, option.Required, option.IsPassword, option.Exclusive,
                        option.Examples.Select(example => new RemoteConfigExample(example.Value, example.Help)).ToArray(),
                        option.Advanced)).ToArray()))
                .OrderBy(provider => provider.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public static IReadOnlyList<string> GetConfiguredRemoteNames(RemoteEngine engine, string? configPassword = null)
        {
            ProcessResult result = Run(engine, new[] { "listremotes" }, configPassword, true);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
            return result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(remote => remote.Trim().TrimEnd(':'))
                .Where(remote => remote.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(remote => remote, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public sealed class RemoteEntry
        {
            public RemoteEntry(string name, bool isDirectory) { Name = name; IsDirectory = isDirectory; }
            public string Name { get; }
            public bool IsDirectory { get; }
            public override string ToString() => IsDirectory ? Name + "/" : Name;
        }

        public static IReadOnlyList<RemoteEntry> ListEntries(RemoteEngine engine, string remoteName, string path,
            string? configPassword = null)
        {
            string normalizedPath = (path ?? string.Empty).Trim().Trim('/');
            string target = remoteName + ":" + (normalizedPath.Length == 0 ? string.Empty : "/" + normalizedPath);
            ProcessResult result = Run(engine, new[] { "lsjson", target }, configPassword, true);
            if (result.ExitCode != 0) throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxCaptureBytes };
                if (!(serializer.DeserializeObject(result.Output) is object[] items)) throw new InvalidDataException("Движок вернул неожиданный список элементов.");
                return items.OfType<IDictionary<string, object>>()
                    .Select(item => new RemoteEntry(ReadJsonString(item, "Name"), ReadJsonBool(item, "IsDir")))
                    .Where(item => !string.IsNullOrWhiteSpace(item.Name) && item.Name != "." && item.Name != "..")
                    .OrderByDescending(item => item.IsDirectory).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex) { throw new InvalidDataException("Не удалось разобрать список элементов remote: " + ex.Message, ex); }
        }

        public static void CreateRemoteDirectory(RemoteEngine engine, string remoteName, string path, string name, string? configPassword = null)
        {
            ValidateLeafName(name);
            string target = JoinRemoteTarget(remoteName, path, name);
            ProcessResult result = Run(engine, new[] { "mkdir", target }, configPassword, true);
            if (result.ExitCode != 0) throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
        }

        public static void DeleteRemoteEntry(RemoteEngine engine, string remoteName, string path, RemoteEntry entry, string? configPassword = null)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            ValidateLeafName(entry.Name);
            string target = JoinRemoteTarget(remoteName, path, entry.Name);
            // rmdir is deliberately non-recursive: remote-only content is never erased implicitly.
            string verb = entry.IsDirectory ? "rmdir" : "deletefile";
            ProcessResult result = Run(engine, new[] { verb, target }, configPassword, true);
            if (result.ExitCode != 0) throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
        }

        private static string JoinRemoteTarget(string remoteName, string path, string name)
        {
            string normalizedPath = (path ?? string.Empty).Trim().Trim('/');
            return remoteName + ":" + (normalizedPath.Length == 0 ? string.Empty : "/" + normalizedPath) + "/" + name;
        }

        private static void ValidateLeafName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || name.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new ArgumentException("Введите только имя новой папки, без пути.", nameof(name));
        }

        public static IReadOnlyList<string> ListDirectories(RemoteEngine engine, string remoteName, string path,
            string? configPassword = null)
        {
            string normalizedPath = (path ?? string.Empty).Trim().Trim('/');
            string target = remoteName + ":" + (normalizedPath.Length == 0 ? string.Empty : "/" + normalizedPath);
            ProcessResult result = Run(engine, new[] { "lsjson", "--dirs-only", target }, configPassword, true);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxCaptureBytes };
                object? parsed = serializer.DeserializeObject(result.Output);
                if (!(parsed is object[] items))
                    throw new InvalidDataException("Движок вернул неожиданный список каталогов.");
                return items.OfType<IDictionary<string, object>>()
                    .Where(item => ReadJsonBool(item, "IsDir"))
                    .Select(item => ReadJsonString(item, "Name"))
                    .Where(name => !string.IsNullOrWhiteSpace(name) && name != "." && name != "..")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidDataException("Не удалось разобрать список каталогов remote: " + ex.Message, ex);
            }
        }

        public static RemoteConfigStep BeginCreateRemote(RemoteEngine engine, string name, string provider,
            string? configPassword = null, string? configPathOverride = null)
        {
            return RunConfigStep(engine,
                new[] { "config", "create", name, provider, "--all", "--non-interactive" }, configPassword, configPathOverride);
        }

        public static RemoteConfigStep BeginUpdateRemote(RemoteEngine engine, string name,
            string? configPassword = null, string? configPathOverride = null)
        {
            return RunConfigStep(engine,
                new[] { "config", "update", name, "--all", "--non-interactive" }, configPassword, configPathOverride);
        }

        public static RemoteConfigStep ContinueRemoteConfig(RemoteEngine engine, string name, string state,
            string result, string? configPassword = null, string? configPathOverride = null)
        {
            return RunConfigStep(engine,
                new[] { "config", "update", name, "--continue", "--state", state, "--result", result,
                    "--non-interactive" }, configPassword, configPathOverride);
        }

        public static IReadOnlyDictionary<string, string> ReadRemoteConfigValues(RemoteEngine engine, string name,
            string? configPassword)
        {
            string temporaryConfig = CreateTemporaryConfig(engine);
            try
            {
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                RemoteConfigStep step = BeginUpdateRemote(engine, name, configPassword, temporaryConfig);
                for (int count = 0; !step.IsComplete && count < 512; count++)
                {
                    if (!string.IsNullOrWhiteSpace(step.Error)) throw new InvalidOperationException(step.Error);
                    RemoteConfigOption option = step.Option ?? throw new InvalidDataException("Нет описания параметра при чтении настроек remote.");
                    values[option.Name] = option.DefaultValue;
                    step = ContinueRemoteConfig(engine, name, step.State, option.DefaultValue, configPassword, temporaryConfig);
                }
                if (!step.IsComplete) throw new InvalidDataException("Слишком много параметров backend-а.");
                if (!string.IsNullOrWhiteSpace(step.Error)) throw new InvalidOperationException(step.Error);
                return values;
            }
            finally { CleanupTemporaryConfig(temporaryConfig); }
        }

        public static void ApplyRemoteConfigValues(RemoteEngine engine, string name, string provider,
            bool isNew, IReadOnlyDictionary<string, string> values, string? configPassword,
            string? configPathOverride = null)
        {
            RemoteConfigStep step = isNew
                ? BeginCreateRemote(engine, name, provider, configPassword, configPathOverride)
                : BeginUpdateRemote(engine, name, configPassword, configPathOverride);
            for (int count = 0; !step.IsComplete && count < 512; count++)
            {
                if (!string.IsNullOrWhiteSpace(step.Error)) throw new InvalidOperationException(step.Error);
                RemoteConfigOption option = step.Option ?? throw new InvalidDataException("Нет описания параметра backend-а.");
                string value = values.TryGetValue(option.Name, out string? supplied) ? supplied : option.DefaultValue;
                if (option.Required && string.IsNullOrWhiteSpace(value))
                    throw new InvalidOperationException("Не заполнен обязательный параметр «" + option.Name + "».");
                if (option.IsPassword && !string.IsNullOrEmpty(value) && !LooksObscuredPassword(value))
                    value = ObscurePassword(engine, value, configPassword, configPathOverride);
                step = ContinueRemoteConfig(engine, name, step.State, value, configPassword, configPathOverride);
            }
            if (!step.IsComplete) throw new InvalidDataException("Слишком много параметров backend-а.");
            if (!string.IsNullOrWhiteSpace(step.Error)) throw new InvalidOperationException(step.Error);
        }

        public static void DeleteRemote(RemoteEngine engine, string name, string? configPassword = null)
        {
            ProcessResult result = Run(engine, new[] { "config", "delete", name }, configPassword, true);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
        }

        public static RemoteTestResult TestRemote(RemoteEngine engine, string name, string? configPassword = null)
        {
            return TestRemoteOnConfig(engine, name, configPassword, null);
        }

        public static RemoteTestResult TestRemoteOnConfig(RemoteEngine engine, string name, string? configPassword,
            string? configPathOverride)
        {
            try
            {
                ProcessResult result = Run(engine, new[] { "lsd", name + ":", "--max-depth", "1" }, configPassword, true, configPathOverride);
                return new RemoteTestResult(name, result.ExitCode == 0,
                    result.ExitCode == 0 ? "Подключение и чтение корневого каталога прошли."
                        : DescribeConnectionError(result.Error.Length == 0 ? result.Output : result.Error));
            }
            catch (Exception ex)
            {
                return new RemoteTestResult(name, false, DescribeConnectionError(ex.Message));
            }
        }

        public static string ReadRemoteProviderType(RemoteEngine engine, string name, string? configPassword)
        {
            ProcessResult result = Run(engine, new[] { "config", "show", name }, configPassword, true);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
            bool inSection = false;
            foreach (string line in result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
                {
                    inSection = string.Equals(trimmed.Substring(1, trimmed.Length - 2), name, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inSection) continue;
                int separator = trimmed.IndexOf('=');
                if (separator > 0 && string.Equals(trimmed.Substring(0, separator).Trim(), "type", StringComparison.OrdinalIgnoreCase))
                    return trimmed.Substring(separator + 1).Trim();
            }
            throw new InvalidDataException("В конфигурации не удалось определить backend remote «" + name + "».");
        }

        public static string CreateTemporaryConfig(RemoteEngine engine)
        {
            Directory.CreateDirectory(ConfigDirectory);
            string temporary = Path.Combine(ConfigDirectory, "editor-test-" + Guid.NewGuid().ToString("N") + ".conf");
            string current = ConfigPath(engine);
            if (File.Exists(current)) File.Copy(current, temporary, false);
            else File.WriteAllText(temporary, string.Empty, new UTF8Encoding(false));
            return temporary;
        }

        public static void CleanupTemporaryConfig(string path)
        {
            TryDelete(path);
            TryDelete(path + ".lock");
            TryDelete(path + ".old");
        }

        public static byte[]? CaptureConfig(RemoteEngine engine)
        {
            string path = ConfigPath(engine);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        public static void RestoreConfig(RemoteEngine engine, byte[]? contents)
        {
            string path = ConfigPath(engine);
            if (contents == null)
            {
                TryDelete(path);
                return;
            }
            Directory.CreateDirectory(ConfigDirectory);
            File.WriteAllBytes(path, contents);
        }

        private static RemoteConfigStep RunConfigStep(RemoteEngine engine, IEnumerable<string> arguments,
            string? configPassword, string? configPathOverride = null)
        {
            ProcessResult result = Run(engine, arguments, configPassword, true, configPathOverride);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(FirstLine(result.Error.Length == 0 ? result.Output : result.Error));
            if (string.IsNullOrWhiteSpace(result.Output))
                return new RemoteConfigStep(string.Empty, null, string.Empty);

            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxCaptureBytes };
                var data = serializer.DeserializeObject(result.Output) as IDictionary<string, object>;
                if (data == null)
                    throw new InvalidDataException("Движок вернул неожиданный ответ настройки remote.");
                string state = ReadJsonString(data, "State");
                string error = ReadJsonString(data, "Error");
                object? optionValue;
                if (!data.TryGetValue("Option", out optionValue) || !(optionValue is IDictionary<string, object> option))
                {
                    if (state.Length != 0)
                        throw new InvalidDataException("Движок вернул состояние настройки без описания следующего вопроса.");
                    if (!string.IsNullOrWhiteSpace(error)) throw new InvalidOperationException(error);
                    return new RemoteConfigStep(string.Empty, null, error);
                }

                string name = ReadJsonString(option, "Name");
                string help = ReadJsonString(option, "Help");
                string type = ReadJsonString(option, "Type");
                string defaultValue = string.Empty;
                object? defaultObject;
                if (option.TryGetValue("Default", out defaultObject) && defaultObject != null)
                    defaultValue = Convert.ToString(defaultObject, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                var examples = new List<RemoteConfigExample>();
                object? examplesObject;
                if (option.TryGetValue("Examples", out examplesObject) && examplesObject is IEnumerable exampleItems)
                {
                    foreach (object? exampleItem in exampleItems)
                    {
                        if (!(exampleItem is IDictionary<string, object> example)) continue;
                        examples.Add(new RemoteConfigExample(ReadJsonString(example, "Value"), ReadJsonString(example, "Help")));
                    }
                }

                var configOption = new RemoteConfigOption(name, help, type, defaultValue,
                    ReadJsonBool(option, "Required"), ReadJsonBool(option, "IsPassword"),
                    ReadJsonBool(option, "Exclusive"), examples, ReadJsonBool(option, "Advanced"));
                return new RemoteConfigStep(state, configOption, error);
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidDataException("Не удалось разобрать вопрос настройки remote: " + ex.Message, ex);
            }
        }

        private static string ReadJsonString(IDictionary<string, object> value, string key)
        {
            object? item;
            return value.TryGetValue(key, out item) && item != null
                ? Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
                : string.Empty;
        }

        private static bool ReadJsonBool(IDictionary<string, object> value, string key)
        {
            object? item;
            return value.TryGetValue(key, out item) && item != null && Convert.ToBoolean(item, System.Globalization.CultureInfo.InvariantCulture);
        }

        public static IReadOnlyList<RemoteTestResult> TestConfiguredRemotes(RemoteEngine engine, string? configPassword = null)
        {
            ProcessResult list = Run(engine, new[] { "listremotes" }, configPassword, true);
            if (list.ExitCode != 0)
            {
                throw new InvalidOperationException(DescribeConnectionError(list.Error.Length == 0 ? list.Output : list.Error));
            }

            string[] remotes = list.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(remote => remote.Trim().TrimEnd(':'))
                .Where(remote => remote.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (remotes.Length == 0)
            {
                return Array.Empty<RemoteTestResult>();
            }

            return remotes.Select(remote => TestRemote(engine, remote, configPassword)).ToArray();
        }

        internal static TransferProcessResult RunTransferCommand(RemoteEngine engine, IEnumerable<string> arguments,
            string? configPassword, Action<string>? outputLine, CancellationToken cancellationToken)
        {
            string executable = ExecutablePath(engine);
            if (!File.Exists(executable)) throw new FileNotFoundException("Не установлен выбранный движок: " + executable, executable);
            Directory.CreateDirectory(ConfigDirectory);
            var args = new List<string> { "--config", Quote(ConfigPath(engine)), "--ask-password=false" };
            args.AddRange(arguments.Select(Quote));
            var start = new ProcessStartInfo
            {
                FileName = executable, Arguments = string.Join(" ", args), UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = RuntimeDirectory
            };
            if (!string.IsNullOrEmpty(configPassword)) start.EnvironmentVariables["RCLONE_CONFIG_PASS"] = configPassword;
            using (var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить " + executable))
            {
                var stdout = new StringBuilder();
                var stderr = new StringBuilder();
                process.OutputDataReceived += (s, e) => { if (e.Data != null) AppendLine(stdout, e.Data, outputLine); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) AppendLine(stderr, e.Data, outputLine); };
                process.BeginOutputReadLine(); process.BeginErrorReadLine();
                bool cancelled = false;
                while (!process.WaitForExit(150))
                {
                    if (!cancellationToken.IsCancellationRequested) continue;
                    cancelled = true;
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    try { process.WaitForExit(5000); } catch (InvalidOperationException) { }
                    break;
                }
                process.WaitForExit();
                return new TransferProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString(), cancelled);
            }
        }

        private static void AppendLine(StringBuilder buffer, string line, Action<string>? callback)
        {
            lock (buffer) { if (buffer.Length < MaxCaptureBytes) buffer.AppendLine(line.Length > 4096 ? line.Substring(0, 4096) : line); }
            try { callback?.Invoke(line); } catch { }
        }

        internal sealed class TransferProcessResult
        {
            public TransferProcessResult(int exitCode, string output, string error, bool cancelled)
            { ExitCode = exitCode; Output = output; Error = error; Cancelled = cancelled; }
            public int ExitCode { get; }
            public string Output { get; }
            public string Error { get; }
            public bool Cancelled { get; }
        }

        private static ProcessResult Run(RemoteEngine engine, IEnumerable<string> arguments, string? configPassword,
            bool useConfig, string? configPathOverride = null, string? standardInput = null)
        {
            string executable = ExecutablePath(engine);
            if (!File.Exists(executable))
            {
                throw new FileNotFoundException("Не установлен выбранный движок: " + executable, executable);
            }

            Directory.CreateDirectory(ConfigDirectory);
            var args = new List<string> { "--config", Quote(configPathOverride ?? ConfigPath(engine)), "--ask-password=false" };
            args.AddRange(arguments.Select(Quote));
            var start = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = string.Join(" ", args),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = standardInput != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = RuntimeDirectory
            };
            if (!string.IsNullOrEmpty(configPassword))
            {
                start.EnvironmentVariables["RCLONE_CONFIG_PASS"] = configPassword;
            }

            using (Process process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить " + executable))
            {
                Task<string> outputTask = ReadBoundedAsync(process.StandardOutput);
                Task<string> errorTask = ReadBoundedAsync(process.StandardError);
                if (standardInput != null)
                {
                    byte[] input = new UTF8Encoding(false).GetBytes(standardInput + "\n");
                    process.StandardInput.BaseStream.Write(input, 0, input.Length);
                    process.StandardInput.Close();
                }
                if (!process.WaitForExit(120000))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    try { process.WaitForExit(5000); } catch (InvalidOperationException) { }
                    throw new TimeoutException("Команда " + Path.GetFileName(executable) + " не завершилась за 120 секунд.");
                }
                Task.WaitAll(outputTask, errorTask);
                string output = outputTask.Result;
                string error = errorTask.Result;
                return new ProcessResult(process.ExitCode, output, error);
            }
        }

        private static async Task<string> ReadBoundedAsync(StreamReader reader)
        {
            var output = new StringBuilder(Math.Min(MaxCaptureBytes, 8192));
            char[] buffer = new char[8192];
            int captured = 0;
            int count;
            bool truncated = false;
            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                int keep = Math.Min(count, MaxCaptureBytes - captured);
                if (keep > 0)
                {
                    output.Append(buffer, 0, keep);
                    captured += keep;
                }
                if (keep < count) truncated = true;
            }
            if (truncated) output.Append("\r\n[вывод ограничен]");
            return output.ToString();
        }

        private static string Quote(string value)
        {
            string input = value ?? string.Empty;
            var output = new StringBuilder(input.Length + 2);
            output.Append('"');
            int slashes = 0;
            foreach (char character in input)
            {
                if (character == '\\')
                {
                    slashes++;
                    continue;
                }

                if (character == '"')
                {
                    output.Append('\\', slashes * 2 + 1);
                    output.Append('"');
                    slashes = 0;
                    continue;
                }

                output.Append('\\', slashes);
                output.Append(character);
                slashes = 0;
            }
            output.Append('\\', slashes * 2);
            output.Append('"');
            return output.ToString();
        }

        private static string FirstLine(string value)
        {
            string line = (value ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "неизвестная ошибка";
            return line.Length > 500 ? line.Substring(0, 500) : line;
        }

        private static string DescribeConnectionError(string value)
        {
            string technical = FirstLine(value);
            string lower = technical.ToLowerInvariant();
            string explanation;
            if (lower.Contains("couldn't decrypt password") || lower.Contains("base64 decode failed"))
                explanation = "Пароль Mega в конфиге имеет неподходящий формат. Введите пароль от аккаунта Mega ещё раз и сохраните подключение: FolderTools преобразует его в формат rclone автоматически.";
            else if (lower.Contains("timeout") || lower.Contains("timed out") || lower.Contains("deadline exceeded"))
                explanation = "Сервис не ответил вовремя. Проверьте интернет-соединение и доступность облачного сервиса.";
            else if (lower.Contains("no such host") || lower.Contains("name resolution") || lower.Contains("lookup "))
                explanation = "Не удалось найти адрес сервиса. Проверьте настройки адреса и DNS.";
            else if (lower.Contains("connection refused") || lower.Contains("actively refused"))
                explanation = "Сервер отклонил сетевое соединение. Проверьте доступность сервиса и сетевые ограничения.";
            else if (lower.Contains("unauthorized") || lower.Contains("invalid_grant") || lower.Contains("401") || lower.Contains("authentication failed"))
                explanation = "Сервис отклонил авторизацию. Проверьте логин, пароль или обновите токен доступа.";
            else if (lower.Contains("forbidden") || lower.Contains("permission denied") || lower.Contains("403"))
                explanation = "Доступ запрещён. Проверьте права учётной записи и разрешения приложения в облачном сервисе.";
            else if (lower.Contains("404") || lower.Contains("not found") || lower.Contains("doesn't exist") || lower.Contains("does not exist"))
                explanation = "Удалённый ресурс или корневой каталог не найден. Проверьте имя подключения и настройки backend-а.";
            else if (lower.Contains("certificate") || lower.Contains("x509") || lower.Contains("tls"))
                explanation = "Не удалось установить защищённое соединение. Проверьте сертификат, дату и настройки TLS.";
            else if (lower.Contains("rate limit") || lower.Contains("too many requests") || lower.Contains("429") || lower.Contains("quota"))
                explanation = "Облачный сервис ограничил запросы или квота исчерпана. Попробуйте позже и проверьте лимиты аккаунта.";
            else if (lower.Contains("config file") || lower.Contains("config section") || lower.Contains("didn't find section"))
                explanation = "Не удалось прочитать профиль подключения. Проверьте конфиг и пароль его шифрования.";
            else
                explanation = "Не удалось подключиться или прочитать корневой каталог. Проверьте настройки профиля и состояние сервиса.";
            return explanation + "\r\nТехническая причина: " + technical;
        }

        private static string ObscurePassword(RemoteEngine engine, string value, string? configPassword,
            string? configPathOverride)
        {
            if (value.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new InvalidOperationException("Пароль не может содержать перевод строки.");
            ProcessResult result = Run(engine, new[] { "obscure", "-" }, configPassword, true,
                configPathOverride, value);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
                throw new InvalidOperationException("Не удалось преобразовать пароль в формат rclone: " + FirstLine(result.Error));
            return result.Output.Trim();
        }

        private static bool LooksObscuredPassword(string value)
        {
            // rclone uses unpadded base64url over an AES block (16 bytes) plus payload.
            // This preserves existing password values instead of obscuring them twice.
            if (value.Length < 22 || value.Any(character =>
                    !(character >= 'A' && character <= 'Z') &&
                    !(character >= 'a' && character <= 'z') &&
                    !(character >= '0' && character <= '9') && character != '-' && character != '_'))
                return false;
            try
            {
                string base64 = value.Replace('-', '+').Replace('_', '/');
                base64 += new string('=', (4 - base64.Length % 4) % 4);
                return Convert.FromBase64String(base64).Length >= 16;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
        }

        private sealed class ProcessResult
        {
            public ProcessResult(int exitCode, string output, string error)
            {
                ExitCode = exitCode;
                Output = output;
                Error = error;
            }
            public int ExitCode { get; }
            public string Output { get; }
            public string Error { get; }
        }
    }
}
