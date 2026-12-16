# QWEN.md — QuickLook personal fixes

Контекст проекта для AI-ассистента. Репозиторий: `AndreySMS/quicklook-apk-fix`.
Общение с пользователем — на русском. Комментарии в коде — на английском.

## Что это за проект

Личные (некоммерческие) исправления для QuickLook (https://github.com/QL-Win/QuickLook, GPL-3.0).
Это НЕ форк и НЕ PR автору: workflow в GitHub Actions берут закреплённый коммит upstream,
накладывают исправленные `.cs`-файлы из этого репозитория, собирают ОДИН плагин и выкладывают
артефакт. Пользователь вручную заменяет папку плагина в установленном QuickLook.

## Источник истины о версии upstream

- Закреплённая версия живёт ТОЛЬКО в поле `ref:` трёх workflow
  (`.github/workflows/build-appviewer-fix.yml`, `build-archiveviewer-fix.yml`,
  `build-imageviewer-fix.yml`). В этом файле версия НЕ дублируется и НЕ устаревает.
- Базу для сравнения при обновлении брать из текущего `ref:` workflow, а не из памяти/документов.
- `actions/checkout` требует ПОЛНЫЙ 40-символьный SHA. Короткий хеш падает с
  "A branch or tag with the name ... could not be found".
  Полный SHA: `https://api.github.com/repos/QL-Win/QuickLook/commits/<short>` → поле `sha`,
  либо страница коммита → Copy full SHA.
- НЕ использовать тег `4.6.0`: он СТАРШЕ установленной nightly-сборки пользователя.
- Формат версии `v4.6.0-N-g<shortsha>` = git describe (N коммитов после тега 4.6.0).
  N можно получить: `https://api.github.com/repos/QL-Win/QuickLook/compare/4.6.0...<fullSha>` → `ahead_by`.

## Карта оверлеев: этот репозиторий → куда копируется в upstream

Перекрываем ТОЛЬКО `.cs`-файлы. НИКОГДА не копировать `.csproj` и `.xaml` — они обязаны
браться из upstream (пример: selectable metadata из PR #1722/#1282 живёт в upstream XAML
и `Controls/SelectableTextBlock.*`; мы его не трогаем и получаем автоматически).

| Здесь | Куда (внутри `QuickLook.Plugin/…`) |
|---|---|
| `fix/*.cs` (ApkParser, ApkIconReader, AabParser) | `QuickLook.Plugin.AppViewer/PackageParsers/Apk/` |
| `dmg-fix/*.cs` (DmgReader, DmgArchive, DmgFileSystem, UdifImage, ApfsContainer, HfsPlusVolume, LzfseDecoder, Bzip2Decoder) | `QuickLook.Plugin.AppViewer/PackageParsers/Dmg/` |
| `bundle-fix/BundleParser.cs`, `bundle-fix/ApiLevel.cs` | `QuickLook.Plugin.AppViewer/PackageParsers/Apk/` |
| `bundle-fix/Plugin.cs` | `QuickLook.Plugin.AppViewer/Plugin.cs` |
| `bundle-fix/ApkInfoPanel.xaml.cs` | `QuickLook.Plugin.AppViewer/InfoPanels/ApkInfoPanel.xaml.cs` |
| `archiveviewer-fix/ArchiveInfoPanel.xaml.cs` | `QuickLook.Plugin.ArchiveViewer/ArchiveFile/ArchiveInfoPanel.xaml.cs` |
| `imageviewer-fix/AmbiguousExtensionHelper.cs` | `QuickLook.Plugin.ImageViewer/Helpers/` |
| `apkreader-fix/*` | НЕ собирается workflow. Относится к внешней библиотеке ApkReader 2.1.0.0 (в upstream не менялась). Хранится для справки; не включать в сборку без явной просьбы. |

## Суть фиксов — поведение, которое НЕЛЬЗЯ потерять при слиянии с upstream

- `fix/`: иконка APK/AAB не роняет превью. `ApkIconReader.TryRead(zip, icons)` перебирает
  `.png/.webp/.jpg/.jpeg`, проверяет `entry == null`, никогда не бросает исключений;
  при отсутствии иконки метаданные всё равно показываются. В `ApkParser.Parse`:
  `TargetSdkVersion = ApiLevel.Create(baseInfo.TargetSdkVersion ?? baseInfo.MinSdkVersion)`.
- `bundle-fix/`: `.xapk / .apks / .apkm` показываются как APK. Расширения добавлены в `_extensions`
  и в switch-выражения `Prepare`/`View` в `Plugin.cs`; в `ApkInfoPanel.xaml.cs` ветка
  `".xapk" or ".apks" or ".apkm" => BundleParser.Parse(path)`. `ConfirmPath` срезает суффикс `.1`.
- `dmg-fix/`: managed-фолбэк, когда DiscUtils не читает образ. В `DmgReader.Open`:
  сначала `TryOpenManaged(path, apfsOnly: true)` (APFS), затем DiscUtils; если `InfoPlistDict` пуст —
  `TryOpenManaged(path, apfsOnly: false)` (HFS+). Поддержка LZFSE/bzip2 без нативных dll.
  В `ExtractProperties` фолбэк `CFBundleName`, если нет `CFBundleDisplayName`.
- `archiveviewer-fix/`: RAR/7z с «Encrypt file names». В `BeginLoadArchive` ОТДЕЛЬНЫЙ
  `catch (CryptographicException e) when (e.Message.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)`
  ДО общего `catch (Exception)`. Это штатная ситуация: в лог (`ProcessHelper.WriteLog`) НЕ писать,
  только `Debug.WriteLine(e)`; показать `lblLoading.Content = "Password-protected archive (file names are encrypted)"`
  и вернуться ДО установки `LoadPercent = 100` (иначе сетка загрузки скроется).
- `imageviewer-fix/`: маршрутизация `.cap`. В `AmbiguousExtensions` добавлен `.cap`;
  `GetRoute` для `.cap` возвращает `IsPhaseOneRaw(path) ? Route.Image : Route.Unknown`
  (прошивки BIOS/капсулы не должны открываться как битая картинка). `IsPhaseOneRaw`: TIFF-магия
  `II*\0`/`MM\0*` или маркеры `IIII`/`MMMM` в первых 32 байтах. `.mdc` — как в upstream.

## Workflow и сборка

Три файла: `build-appviewer-fix.yml`, `build-archiveviewer-fix.yml`, `build-imageviewer-fix.yml`.
Триггер: `workflow_dispatch`. Шаблон шагов:
1. `actions/checkout@v4`: `repository: QL-Win/QuickLook`, `ref: <ПОЛНЫЙ SHA>`,
   `submodules: recursive`, `fetch-depth: 0`.
2. `actions/checkout@v4` этого репозитория в `path: fix-repo`.
3. `Copy-Item` оверлеев по карте выше (`-Force`); листинг для проверки.
4. `microsoft/setup-msbuild@v3`.
5. Сборка ТОЛЬКО csproj плагина (решение в этих версиях — `QuickLook.slnx`, не собирать целиком):
   `$root = (Get-Location).Path + "\"; msbuild QuickLook.Plugin\<Plugin>\<Plugin>.csproj /restore /m /p:Configuration=Release "/p:SolutionDir=$root"`
6. Листинг `Build/Release/QuickLook.Plugin/<Plugin>/`.
7. `actions/upload-artifact@v4`: имя `QuickLook.Plugin.<Plugin>-fixed`,
   path `Build/Release/QuickLook.Plugin/<Plugin>/`, `if-no-files-found: error`.

Предупреждение раннера «Node.js 20 is deprecated …» — информационное, на сборку не влияет.

## Установка и регрессионная проверка

Установка: заменить `%LOCALAPPDATA%\QuickLook\Plugins\<Plugin>\` содержимым артефакта,
полностью выйти из QuickLook (трей) и запустить снова.
Проверять после каждой пересборки:
- APK с не-png иконкой (webp/xml/отсутствует) → карточка с метаданными, не пустая и не «Preview failed».
- `.xapk / .apks / .apkm` → отображаются как APK.
- DMG с APFS / LZFSE / bzip2 → имя, версия, иконка читаются.
- RAR с «Encrypt file names» → надпись про
