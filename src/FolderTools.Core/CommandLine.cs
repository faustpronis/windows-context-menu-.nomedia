using System;
using System.Collections.Generic;
using System.Linq;

namespace FolderTools.Core
{
    public enum CommandKind
    {
        Nomedia,
        Deskedit,
        Install,
        Uninstall,
        SetDeskEdit,
        Settings,
        ShellNew,
        CopyTo,
        MoveTo,
        SelectFolderCopy,
        SelectFolderMove,
        CopyPaths,
        AsUser,
        AsUserExecute,
        AsUserBroker,
        AsUserApps,
        Version,
        Help,
        Unknown
    }

    /// <summary>Result of parsing the command line: a command plus its target folder.</summary>
    public sealed class ParsedCommand
    {
        public ParsedCommand(CommandKind kind, string? folder, string? value, IReadOnlyList<string>? items = null)
        {
            Kind = kind;
            Folder = folder;
            Value = value;
            Items = items ?? Array.Empty<string>();
        }

        public CommandKind Kind { get; }

        /// <summary>Target folder for Nomedia / Deskedit, or the destination id for CopyTo / MoveTo.</summary>
        public string? Folder { get; }

        /// <summary>Extra payload, e.g. the editor path for SetDeskEdit.</summary>
        public string? Value { get; }

        /// <summary>Selected items for CopyTo / MoveTo.</summary>
        public IReadOnlyList<string> Items { get; }
    }

    /// <summary>
    /// Parses the tool's command line. Verbs are case-insensitive and may be
    /// followed by a folder path in quotes.
    /// </summary>
    public static class CommandLine
    {
        public static ParsedCommand Parse(IReadOnlyList<string> args)
        {
            // A double-click on the exe is the usual way to configure the tool, so the
            // bare launch opens the settings window. Help is still one flag away.
            if (args == null || args.Count == 0)
            {
                return new ParsedCommand(CommandKind.Settings, null, null);
            }

            string verb = (args[0] ?? string.Empty).Trim();
            string? first = args.Count > 1 ? args[1] : null;

            switch (verb.ToLowerInvariant())
            {
                case "nomedia":
                    return new ParsedCommand(CommandKind.Nomedia, first, null);
                case "shellnew":
                    // Registered as "shellnew %1": the shell passes the placeholder file
                    // it created for the New menu entry.
                    return new ParsedCommand(CommandKind.ShellNew, first, null);
                case "deskedit":
                    return new ParsedCommand(CommandKind.Deskedit, first, null);
                case "copyto":
                case "moveto":
                    // Registered as "copyto <destination-id> %1": the shell runs the verb
                    // once per selected item, but accepting the rest of the arguments
                    // keeps a manual "copyto <id> a.txt b.txt" invocation working too.
                    IReadOnlyList<string> items = args.Count > 2
                        ? args.Skip(2).ToList()
                        : Array.Empty<string>();
                    return new ParsedCommand(
                        verb.Equals("copyto", StringComparison.OrdinalIgnoreCase) ? CommandKind.CopyTo : CommandKind.MoveTo,
                        first,
                        null,
                        items);
                case "selectfolder":
                case "selectfoldercopy":
                case "selectfoldermove":
                    CommandKind selectKind = verb.Equals("selectfoldermove", StringComparison.OrdinalIgnoreCase)
                        ? CommandKind.SelectFolderMove
                        : CommandKind.SelectFolderCopy;
                    return new ParsedCommand(selectKind, first, null,
                        args.Count > 2 ? args.Skip(2).ToList() : Array.Empty<string>());
                case "asuser-run":
                case "asuser-open":
                case "asuser-open-with":
                    // Registered as "asuser-<action> <sid> <target> [<app-id>]": the files-side
                    // verbs receive %1, so exactly one object is handed over per invocation.
                    return new ParsedCommand(CommandKind.AsUser,
                        args.Count > 1 ? args[1] : null,
                        verb,
                        args.Count > 2 ? args.Skip(2).ToList() : Array.Empty<string>());
                case "asuser-broker":
                    // The task action itself is "asuser-broker run"; install / remove / status
                    // come from the console.
                    return new ParsedCommand(CommandKind.AsUserBroker, null, first,
                        args.Count > 2 ? args.Skip(2).ToList() : Array.Empty<string>());
                case "asuser-execute":
                    // Internal: the elevated helper reads a one-shot request file written by
                    // the non-elevated instance, so quoting never crosses a command line.
                    return new ParsedCommand(CommandKind.AsUserExecute, null, null,
                        args.Count > 1 ? args.Skip(1).ToList() : Array.Empty<string>());
                case "asuser-apps":
                    return new ParsedCommand(CommandKind.AsUserApps, null, first,
                        args.Count > 2 ? args.Skip(2).ToList() : Array.Empty<string>());
                case "copy-paths":
                    return new ParsedCommand(CommandKind.CopyPaths, null, null,
                        args.Count > 1 ? args.Skip(1).ToList() : Array.Empty<string>());
                case "settings":
                case "config":
                    return new ParsedCommand(CommandKind.Settings, null, null);
                case "install":
                case "-i":
                case "/i":
                case "--install":
                    return new ParsedCommand(CommandKind.Install, null, null);
                case "uninstall":
                case "remove":
                case "-r":
                case "/r":
                case "-u":
                case "/u":
                case "-remove":
                case "--remove":
                case "--uninstall":
                    return new ParsedCommand(CommandKind.Uninstall, null, null);
                case "set-deskedit":
                    return new ParsedCommand(CommandKind.SetDeskEdit, null, first);
                case "-v":
                case "/v":
                case "--version":
                case "version":
                    return new ParsedCommand(CommandKind.Version, null, null);
                case "/?":
                case "-?":
                case "/h":
                case "-h":
                case "--help":
                case "help":
                    return new ParsedCommand(CommandKind.Help, null, null);
                default:
                    // A bare path is treated as a request to create .nomedia there.
                    if (verb.Length > 0 && (verb.Contains("\\") || verb.Contains(":")))
                    {
                        return new ParsedCommand(CommandKind.Nomedia, verb, null);
                    }

                    return new ParsedCommand(CommandKind.Unknown, null, verb);
            }
        }

        public static string HelpText =>
            "FolderTools — инструменты для текущей папки.\n" +
            "\n" +
            "Запуск без аргументов открывает окно настроек.\n" +
            "\n" +
            "Использование:\n" +
            "  FolderTools.exe settings                  Открыть настройки\n" +
            "  FolderTools.exe -i, --install            Добавить пункт в контекстное меню папки\n" +
            "  FolderTools.exe -r, -remove, --uninstall Удалить пункт из контекстного меню\n" +
            "  FolderTools.exe nomedia \"<папка>\"        Создать или обновить .nomedia\n" +
            "  FolderTools.exe shellnew \"<файл>\"         Обработать файл из меню «Создать»\n" +
            "  FolderTools.exe deskedit \"<папка>\"        Открыть desktop.ini в DeskEdit\n" +
                "  FolderTools.exe selectfoldercopy|selectfoldermove <id> \"<путь>\" Выбрать папку и передать объект\n" +
            "  FolderTools.exe copy-paths \"<путь>\"... Копировать выбранные пути в буфер обмена\n" +
            "  FolderTools.exe asuser-run|asuser-open \"<SID>\" \"<файл>\"      Запустить или открыть файл от другого пользователя\n" +
            "  FolderTools.exe asuser-open-with \"<SID>\" \"<файл>\" \"<id>\"   Открыть файл указанной программой от другого пользователя\n" +
            "  FolderTools.exe asuser-broker install|remove|status        Брокер для включённого UAC\n" +
            "  FolderTools.exe asuser-apps list|add \"<путь>\" [метка]|remove <id>   Каталог программ\n" +
            "  FolderTools.exe set-deskedit \"<путь>\"     Запомнить путь к DeskEdit.exe\n" +
            "  FolderTools.exe -v, --version            Показать версию\n";
    }
}
