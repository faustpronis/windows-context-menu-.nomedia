# AGENTS.md

## Репозиторий

- GitHub: `faustpronis/windows-context-menu-.nomedia` (public). Работа идёт в `main`,
  и `main` — ветка по умолчанию. Однажды дефолтной осталась ветка с работой после
  merge PR, из-за чего главная страница показывала старый README: при слиянии PR
  стоит проверять `default_branch` в API, а не только факт merge.
- CI: `.github/workflows/build.yml` на `windows-latest` — build + test + артефакт
  `FolderTools-<версия>.zip`, релиз на тег `v*`.
- Бинарники живут только в GitHub Releases (`FolderTools-<версия>.zip`); в репозитории
  их нет — устаревшая копия в git уже удалена. Версия задаётся тегом `vX.Y.Z` и
  подставляется в сборку через `-p:Version=`, шаг «Verify version stamp» падает,
  если версия не попала в exe.
- Проверить меню в проводнике в этой среде нельзя (нет Windows). Всё, что можно
  покрыть тестами — раскладка реестра (`MenuLayout`), формат, разбор аргументов —
  покрыто; остальное проверяется на живой Windows.

## CLI

- `-i`, `--install` — регистрация; `-r`, `-remove`, `--uninstall`, `-u` — удаление;
  `-v`, `--version`; `-h`, `--help`; `nomedia <папка>`; `deskedit <папка>`;
  `set-deskedit <путь>`. Разбор — `CommandLine.Parse`, алиасы покрыты тестами.
- exe собирается как WinExe, чтобы меню не мигало консолью. Установка/удаление меню
  доступны в GUI настроек и через `-i`/`-r`; batch-установщиков больше нет.

## Что это

`FolderTools` — утилита для Windows: добавляет в контекстное меню папки пункт с
подпунктами «Создать .nomedia» и «desktop.ini (DeskEdit)».

## Структура

- `src/FolderTools.Core` — netstandard2.0, вся тестируемая логика (без WinForms).
- `src/FolderTools.App` — net48, WinForms: точка входа и работа с реестром.
- `src/FolderTools.Tests` — net8.0, xUnit; ссылается только на Core.
- `assets/app.ico` — генерируется `tools/make_icon.py` (без сторонних библиотек).
- Установка и удаление пунктов Explorer выполняются из «Прочее» в SettingsForm;
  batch-скрипты в исходниках и ZIP не используются.
- При обычном запуске `ContextMenuInstaller.EnsureInstalled` сверяет `InstalledVersion`,
  `InstalledExe` и все ожидаемые записи основного меню, ShellNew и меню назначений в HKCU.
  При изменении версии, пути или неполной регистрации меню регистрируется заново; явное
  удаление записывает `MenuEnabled=0`, чтобы автоустановка не включала меню обратно.
- GitHub updater смотрит только latest published release и заменяет исполняемый файл,
  config, README и `FolderTools-wd\FolderTools_dlls`; пользовательские настройки, иконки
  и remote-каталоги сохраняются. Не менять этот allow-list без отдельной проверки.
- Пользователь просил иногда напоминать о будущем синке иконок/настроек с GitHub.
  Пока это только пункт TODO в README; не реализовывать без отдельного согласования.

## Сборка и тесты

```
dotnet build FolderTools.sln -c Release
dotnet test src/FolderTools.Tests/FolderTools.Tests.csproj
```

- Логику (Core/Tests) можно прогонять на Linux; `FolderTools.App` (net48) собирается
  только на Windows. CI — `windows-latest`.
- На Linux без ICU нужен `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`.

## Релизы

Правило владельца: после каждой удачной сборки сразу публиковать релиз, не спрашивая
подтверждения. Порядок:

1. Поднять `<Version>` в `Directory.Build.props` (minor: 0.2.0 → 0.3.0).
2. Поправить номер версии в `README.md` (раздел «Скачать» и пример тега).
3. Закоммитить, поставить тег `v<версия>` и запушить и ветку, и тег.
4. Дождаться зелёного CI: тег `v*` включает шаг `Publish release`, который сам
   создаёт релиз с архивом `FolderTools-<версия>.zip`.
5. Проверить через API, что релиз не draft и архив скачивается.

## Соглашения и подводные камни

- Формат строки `.nomedia` не должен зависеть от региональных настроек: дни недели
  жёстко заданы в `NomediaFormatter`, формат собирается через `InvariantCulture`.
- Источники хранятся в UTF-8 без BOM с кириллицей, поэтому в `Directory.Build.props`
  задано `<CodePage>65001</CodePage>`.
- Пункт меню регистрируется в `HKCU\Software\Classes` (без прав администратора) для
  `Directory\Background` (пустое место в папке), `Directory` (иконка папки) и `Drive`.
  Каскадное подменю описано в `MenuLayout` и пишется в двух формах, которые понимает
  проводник: значение `ExtendedSubCommandsKey` на общий набор команд
  (`FolderTools.Menu`) и одноимённый подраздел с командами внутри.
- В командах меню используется `%V` (папка). `%1` для клика по пустому месту пустой,
  поэтому не подходит.
- DeskEdit не встраивается в поставку; путь задаётся `set-deskedit` или ищется рядом
  с exe / в `C:\Tools\DeskEdit`.

## Копировать в / Переместить в

- Пункты статичные, без COM-расширения оболочки: фильтрация по расширению сделана
  через `AppliesTo` с синтаксисом AQS (`System.FileName:~"*.txt"`), где `*` — любая
  последовательность, `?` — ровно один символ. Пользовательский `!` транслируется
  в `?` функцией `ExtensionPattern.ToShellWildcard`.
- Подменю назначений строится через `ExtendedSubCommandsKey`, а не через `SubCommands`:
  последний ищет команды в общем хранилище под `HKLM`, что требует прав
  администратора. Ключи пишутся в двух формах (значение + одноимённый подраздел),
  как и в основном меню.
- Вложенные категории не должны группироваться повторно: флаг `allowCategories`
  пробрасывается вниз, иначе получается бесконечная рекурсия (переполнение стека).
- Установщик не хранит список хранилищ: имена категорийных содержат индекс
  (`FolderTools.CopyTo.Files.c1`), поэтому `IsOwnedStore` отбирает их по префиксу.
- `AppliesTo` требует «быстрых» свойств оболочки — `System.FileName` из них, но
  фильтр не гарантирован для пунктов внутри подменю, поэтому приложение повторно
  проверяет шаблоны (`TransferRequestValidator`) перед копированием.
- `AppliesTo` не умеет отличать папку от файла, поэтому назначения для папок
  (`[папка]`) регистрируются отдельно — под `Directory`, а не под `*`.
- Команда пункта: `copyto <id> "%1"`. Оболочка вызывает статичный глагол по разу на
  каждый выделенный объект, поэтому `%1` — всегда один путь и маршрутизация по
  расширению точная. `MultiSelectModel=Player` снимает лимит в 15 объектов.
- Шаблоны, начинающиеся с `*` или `.`, сравниваются с расширением (`*.txt` ловит и
  `archive.tar.txt`); остальные (`фото!.jpg`) — с полным именем. Это должно совпадать
  с тем, что показывает `AppliesTo`, иначе пункт виден, но ничего не делает.
- Файлы никогда не перезаписываются: при совпадении имени добавляется ` (2)`.
  Перемещение останавливается на первой ошибке, чтобы не потерять данные молча.
- Настройки — `FolderTools.settings.json` рядом с exe, пишутся атомарно через
  `File.Replace`. Меню перестраивается при каждом сохранении (`RefreshMenu`).
  Там же лежат `deskEditPath` и `showSuccess`; реестр — только регистрация меню
  плюс чтение значений старых сборок (миграция в `AppConfig`).
- Portable SFTP credentials: ciphertext живёт в синхронизируемом JSON, master
  password туда не записывается. Поддерживать authenticated `ft1` envelope и
  не логировать/сохранять plaintext вне локального Windows Credential Manager.
  Старое DPAPI-хранилище должно оставаться читаемым для миграции; «забыть» очищает
  только локальный кэш, не отзывает другие устройства или офлайн-копии. Настройки
  не объединяют конфликтующие sync-версии JSON.
- Remote engine хранится в settings, а rclone и bclone имеют раздельные конфиги.
  Backend discovery и remote test выполняются выбранным бинарником; тест сейчас
  проверяет доступность/listing, не запись. Не заявлять поддержку передачи файлов
  через облачные remote-ы или GUI их настройки, пока эти функции не реализованы.
- SFTP folder picker, start path и bookmarks scoped per destination. Закладки могут
  содержать optional file/directory chmod и UID/GID. Server-reported attributes are
  informational; chmod/chown failures must retain local Move sources. Directory copy
  is a recursive merge and must not delete remote-only objects. Conflict rename format
  is `name-conflict-yyyy-MM-dd_HH-mm-ss.ext` with numeric suffix on collision.
- SFTP transfer policy is explicit per operation (replace, skip, preserve existing),
  and skips/errors must be reported separately. The SFTP picker is not a cloud picker;
  do not imply that rclone/bclone transfer or remote browsing is implemented.
- Иконки пунктов: `IconStore.Import` копирует `.ico` в `FolderTools-wd\icons\` и возвращает путь
  через `AppPaths.ToStored`, то есть относительный. В реестр абсолютный путь
  подставляет `DestinationMenuLayout.ResolveIconValue`; отсутствующий файл не
  роняет пункт — тот просто остаётся без своей иконки.
- Пути собираются через `PathUtil` (`Combine`, `GetLeafName`, `ToNative`), а не через
  `Path.Combine`: тесты идут на Linux, где `\` — обычный символ имени файла.
- Рабочие каталоги `icons`, `remote-tools`, `remote-config` и `FolderTools_dlls`
  находятся под `FolderTools-wd`. Startup мигрирует старые корневые каталоги и
  сохраняет конфликтующие копии в `FolderTools-wd\_migration-backup`; legacy icon
  paths остаются читаемыми. CLR probing и bootstrap resolver сначала используют
  `FolderTools-wd\FolderTools_dlls`, с fallback на прежний `FolderTools_dlls`.

## Меню «Создать» (ShellNew)

- `ShellNew` регистрируется на типе файла, а не на папке: нужен ProgID
  (`FolderTools.nomedia`) и расширение (`.nomedia`), которое задаёт имя заглушки.
- Точное имя `.nomedia` через `NullFile`/`FileName` получить нельзя — оболочка
  генерирует имя сама. Поэтому используется `Command`: утилита получает заглушку,
  пишет настоящий `.nomedia` и удаляет заглушку (`ShellNewService`).
- Удаление заглушки пропускается, если её имя уже `.nomedia`, иначе оболочка,
  сгенерировавшая точное имя, уничтожила бы только что записанный файл.
- Пункт доступен только в проводнике: в диалогах открытия/сохранения меню «Создать»
  строится иначе.
