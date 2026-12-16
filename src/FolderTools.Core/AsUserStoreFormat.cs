using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FolderTools.Core
{
    /// <summary>
    /// Text form of the two lists the as-user menu is built from: the extensions that let
    /// "Run as..." appear, and the "label|path" lines of the programme catalogue. Both live under
    /// HKCU\Software\FolderTools and are read twice - once to register the menu, once to answer the
    /// click - so the normalization belongs here rather than in each caller.
    /// </summary>
    public static class AsUserStoreFormat
    {
        public const char ExtensionSeparator = ';';
        public const char AppSeparator = '|';

        public static string Normalize(string? extension)
        {
            string value = (extension ?? string.Empty).Trim();
            if (value.StartsWith("."))
            {
                value = value.Substring(1);
            }

            value = value.Trim();
            return value.Length == 0 ? string.Empty : "." + value.ToLowerInvariant();
        }

        public static IReadOnlyList<string> NormalizeList(string? stored)
        {
            if (string.IsNullOrWhiteSpace(stored))
            {
                return Array.Empty<string>();
            }

            return stored!
                .Split(new[] { ExtensionSeparator }, StringSplitOptions.RemoveEmptyEntries)
                .Select(Normalize)
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static string Join(IEnumerable<string> extensions)
        {
            return string.Join(ExtensionSeparator.ToString(), extensions
                .Select(Normalize)
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        public static string FormatApp(string label, string path)
        {
            string cleanLabel = (label ?? string.Empty).Replace(AppSeparator, ' ').Trim();
            string cleanPath = (path ?? string.Empty).Trim();
            if (cleanLabel.Length == 0)
            {
                cleanLabel = Path.GetFileNameWithoutExtension(cleanPath);
            }

            return cleanLabel + AppSeparator + cleanPath;
        }

        public static bool TryParseApp(string? line, out string label, out string path)
        {
            label = string.Empty;
            path = (line ?? string.Empty).Trim();

            int separator = path.IndexOf(AppSeparator);
            if (separator > 0)
            {
                label = path.Substring(0, separator).Trim();
                path = path.Substring(separator + 1).Trim();
            }

            // A separator left in the path means the line was not "label|path" at all: '|' cannot
            // appear in a Windows file name, so such a line is discarded instead of launched.
            if (path.IndexOf(AppSeparator) >= 0)
            {
                path = string.Empty;
            }

            if (label.Length == 0)
            {
                label = Path.GetFileNameWithoutExtension(path);
            }

            return path.Length > 0;
        }
    }
}
