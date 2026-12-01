using System;
using System.Collections.Generic;
using System.Globalization;

namespace FolderTools.Core
{
    public sealed class RemoteProviderExampleDefinition
    {
        public RemoteProviderExampleDefinition(string value, string help)
        {
            Value = value;
            Help = help;
        }

        public string Value { get; }
        public string Help { get; }
    }

    public sealed class RemoteProviderOptionDefinition
    {
        public RemoteProviderOptionDefinition(string name, string help, string type, string defaultValue,
            bool required, bool isPassword, bool advanced, bool exclusive,
            IReadOnlyList<RemoteProviderExampleDefinition> examples)
        {
            Name = name;
            Help = help;
            Type = type;
            DefaultValue = defaultValue;
            Required = required;
            IsPassword = isPassword;
            Advanced = advanced;
            Exclusive = exclusive;
            Examples = examples;
        }

        public string Name { get; }
        public string Help { get; }
        public string Type { get; }
        public string DefaultValue { get; }
        public bool Required { get; }
        public bool IsPassword { get; }
        public bool Advanced { get; }
        public bool Exclusive { get; }
        public IReadOnlyList<RemoteProviderExampleDefinition> Examples { get; }
    }

    public sealed class RemoteProviderDefinition
    {
        public RemoteProviderDefinition(string name, string description)
            : this(name, description, Array.Empty<RemoteProviderOptionDefinition>())
        {
        }

        public RemoteProviderDefinition(string name, string description,
            IReadOnlyList<RemoteProviderOptionDefinition> options)
        {
            Name = name;
            Description = description;
            Options = options;
        }

        public string Name { get; }
        public string Description { get; }
        public IReadOnlyList<RemoteProviderOptionDefinition> Options { get; }
    }

    /// <summary>Parses the provider registry emitted by rclone-compatible engines.</summary>
    public static class RemoteProviderCatalog
    {
        public static IReadOnlyList<RemoteProviderDefinition> Parse(string json)
        {
            var providers = new List<RemoteProviderDefinition>();
            JsonNode root = JsonNode.Parse(json);
            if (root is JsonArray directArray)
            {
                AddProviders(providers, directArray);
            }
            else if (root is JsonObject rootObject)
            {
                JsonArray? wrapped = GetArray(rootObject, "Providers");
                if (wrapped != null)
                {
                    AddProviders(providers, wrapped);
                }
                else
                {
                    // Retain support for wrappers that key provider objects by name.
                    foreach (KeyValuePair<string, JsonNode> entry in rootObject.Members)
                    {
                        JsonObject? provider = entry.Value as JsonObject;
                        if (provider == null) continue;
                        AddProvider(providers, provider, entry.Key);
                    }
                }
            }
            else
            {
                throw new JsonException("Provider catalogue root must be a JSON array or object.");
            }

            if (providers.Count == 0)
            {
                throw new JsonException("Provider catalogue contains no recognizable backends.");
            }
            return providers;
        }

        private static void AddProviders(List<RemoteProviderDefinition> providers, JsonArray array)
        {
            foreach (JsonNode item in array.Items)
            {
                JsonObject? provider = item as JsonObject;
                if (provider != null) AddProvider(providers, provider, null);
            }
        }

        private static JsonArray? GetArray(JsonObject value, string name)
        {
            foreach (KeyValuePair<string, JsonNode> member in value.Members)
            {
                if (string.Equals(member.Key, name, StringComparison.OrdinalIgnoreCase))
                    return member.Value as JsonArray;
            }
            return null;
        }

        private static string? GetString(JsonObject value, string name)
        {
            foreach (KeyValuePair<string, JsonNode> member in value.Members)
            {
                if (string.Equals(member.Key, name, StringComparison.OrdinalIgnoreCase))
                    return (member.Value as JsonString)?.Value;
            }
            return null;
        }

        private static string GetScalarString(JsonObject value, string name)
        {
            foreach (KeyValuePair<string, JsonNode> member in value.Members)
            {
                if (!string.Equals(member.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (member.Value is JsonString text) return text.Value;
                if (member.Value is JsonBoolean flag) return flag.Value ? "true" : "false";
                if (member.Value is JsonNumber number) return number.Value.ToString(CultureInfo.InvariantCulture);
                return string.Empty;
            }
            return string.Empty;
        }

        private static bool GetBool(JsonObject value, string name)
        {
            foreach (KeyValuePair<string, JsonNode> member in value.Members)
            {
                if (string.Equals(member.Key, name, StringComparison.OrdinalIgnoreCase) && member.Value is JsonBoolean flag)
                    return flag.Value;
            }
            return false;
        }

        private static IReadOnlyList<RemoteProviderOptionDefinition> ReadOptions(JsonObject provider)
        {
            JsonArray? array = GetArray(provider, "Options");
            if (array == null) return Array.Empty<RemoteProviderOptionDefinition>();
            var options = new List<RemoteProviderOptionDefinition>();
            foreach (JsonNode node in array.Items)
            {
                if (!(node is JsonObject option)) continue;
                string name = GetString(option, "Name") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var examples = new List<RemoteProviderExampleDefinition>();
                JsonArray? examplesArray = GetArray(option, "Examples");
                if (examplesArray != null)
                {
                    foreach (JsonNode exampleNode in examplesArray.Items)
                    {
                        if (!(exampleNode is JsonObject example)) continue;
                        examples.Add(new RemoteProviderExampleDefinition(
                            GetScalarString(example, "Value"), GetString(example, "Help") ?? string.Empty));
                    }
                }
                options.Add(new RemoteProviderOptionDefinition(name, GetString(option, "Help") ?? string.Empty,
                    GetString(option, "Type") ?? "string", GetScalarString(option, "Default"),
                    GetBool(option, "Required"), GetBool(option, "IsPassword"), GetBool(option, "Advanced"),
                    GetBool(option, "Exclusive"), examples));
            }
            return options;
        }

        private static void AddProvider(List<RemoteProviderDefinition> providers, JsonObject provider, string? fallbackName)
        {
            string name = GetString(provider, "Name") ?? fallbackName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name)) return;
            string description = GetString(provider, "Description") ?? string.Empty;
            providers.Add(new RemoteProviderDefinition(name, description, ReadOptions(provider)));
        }
    }
}
