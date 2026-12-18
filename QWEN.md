# QWEN.md — QuickLook personal fixes

Контекст проекта для AI-ассистента. Репозиторий: `AndreySMS/quicklook-apk-fix`.
Общение с пользователем — на русском. Комментарии в коде — на английском.

## Формат выдачи правок (обязательно)

- Любые изменения кода/конфигов выдавать ПОЛНЫМИ файлами для замены целиком
  (`.cs`, `.yml`, `QWEN.md` и т.д.), а не фрагментами, методами или диффами.
- Если меняется несколько файлов — выдать каждый полностью и перечислить, что заменить.
- Пользователь сам коммитит файлы в GitHub; ассистент не предлагает «вставить строку куда-то».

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
  N: `https://api.github.com/repos/QL-Win/QuickLook/compare/4.6.0...<fullSha>` → `ahead_by`.
- Доступ к GitHub из песочницы: `raw.githubusercontent.com` может быть недоступен;
  рабочий путь — `api.github.com` (contents → `sha`, затем `git/blobs/<sha>` с
  `Accept: application/vnd.github.raw`). Большие файлы качать по одному за вызов.

## Карта оверлеев: этот репозиторий → куда копируется в upstream

Перекрываем ТОЛЬКО `.cs`-файлы. НИКОГДА не копировать `.csproj` и `.xaml` — они обязаны
браться из upstream (пример: selectable metadata из PR #1722/#1282 живёт в upstream XAML
и `Controls/SelectableTextBlock.*`; мы его не трогаем и получаем автоматически).

| Здесь | Куда (внутри `QuickLook.Plugin/…`) |
|---|---|
| `fix/*.cs` (ApkParser, ApkIconReader, AabParser) | `QuickLook.Plugin.AppViewer/PackageParsers/Apk/` |
| `dmg-fix/*.cs` (DmgReader, DmgArchive, DmgFileSystem, UdifImage, ApfsContainer, HfsPlusVolume, LzfseDecoder, Bzip2Decoder, LzvnDecoder, UdifLzma) | `QuickLook.Plugin.AppViewer/PackageParsers/Dmg/` |
| `bundle-fix/BundleParser.cs`, `bundle-fix/ApiLevel.cs` | `QuickLook.Plugin.AppViewer/PackageParsers/Apk/` |
| `bundle-fix/Plugin.cs` | `QuickLook.Plugin.AppViewer/Plugin.cs` |
| `bundle-fix/ApkInfoPanel.xaml.cs` | `QuickLook.Plugin.AppViewer/InfoPanels/ApkInfoPanel.xaml.cs` |
| `archiveviewer-fix/ArchiveInfoPanel.xaml.cs` | `QuickLook.Plugin.ArchiveViewer/ArchiveFile/ArchiveInfoPanel.xaml.cs` |
| `imageviewer-fix/AmbiguousExtensionHelper.cs` | `QuickLook.Plugin.ImageViewer/Helpers/` |
| `apkreader-fix/*` | НЕ собирается workflow. Относится к внешней библиотеке ApkReader 2.1.0.0 (в upstream не менялась). Хранится для справки; не включать в сборку без явной просьбы. |

Новые файлы внутри `dmg-fix/` подхватываются wildcard `dmg-fix/*.cs` — workflow менять не нужно.

## Суть фиксов — поведение, которое НЕЛЬЗЯ потерять при слиянии с upstream

- `fix/`: иконка APK/AAB не роняет превью. `ApkIconReader.TryRead(zip, icons)` перебирает
  `.png/.webp/.jpg/.jpeg`, проверяет `entry == null`, никогда не бросает исключений;
  при отсутствии иконки метаданные всё равно показываются. В `ApkParser.Parse`:
  `TargetSdkVersion = ApiLevel.Create(baseInfo.TargetSdkVersion ?? baseInfo.MinSdkVersion)`.
- `bundle-fix/`: `.xapk / .apks / .apkm` показываются как APK. Расширения добавлены в `_extensions`
  и в switch-выражения `Prepare`/`View` в `Plugin.cs`; в `ApkInfoPanel.xaml.cs` ветка
  `".xapk" or ".apks" or ".apkm" => BundleParser.Parse(path)`. `ConfirmPath` срезает суффикс `.1`.
- `dmg-fix/`: managed-читалки вместо нативных dll.
  - `UdifImage`: чанки zero/raw/zlib/bzip2/LZFSE/LZMA (`0x80000008`, ULMO — через `UdifLzma`).
    Неподдержанным остаётся только ADC (`0x80000004`).
    **Zero-fill чанки (type 0/2) могут быть любой величины** (hdiutil пишет >100 MiB):
    лимит `MaxRunLength` (32 MiB) применяется ТОЛЬКО к чанкам, которые рас пакуются в буфер;
    zero-чанки отдаются нулями прямо в `ReadDisk` без аллокации и без кэша.
    `FindPartitions`: GPT, Apple partition map и «голый» том без разметки
    (один blkx `Whole_Disk` → раздел offset 0 на всю длину).
  - `UdifLzma`: UDIF LZMA-чанк = 5-байтный заголовок (1 байт properties + 4 байта LE размер
    словаря) + сырой LZMA1; размер результата известен из mish. Декодер —
    `PureSharpCompress.Compressors.LZMA.LzmaDecoder` (`SetDecoderProperties(5 байт)` +
    `Decode(in, out, outSize)`); PureSharpCompress уже зависимость AppViewer, нативных dll нет.
    Если API форка отличается — править только обёртку `UdifLzma`, формат чанка не меняется.
  - `DmgReader.Open`: сначала `TryOpenManaged(apfsOnly: true)` (APFS), затем DiscUtils
    (**`VirtualDisk.OpenDisk` внутри try** — он сам может бросить `DllNotFoundException`),
    затем при пустом `InfoPlistDict` — `TryOpenManaged(apfsOnly: false)` (HFS+).
    Ошибка DiscUtils логируется только если managed-фолбэк не помог.
    В `ExtractProperties` фолбэк `CFBundleName`, если нет `CFBundleDisplayName`.
  - `HfsPlusVolume`: читает **decmpfs-сжатые файлы** (иначе `Info.plist` в образах hdiutil
    не читается и карточка пустая). Флаг сжатия = `ownerFlags & 0x20` (record+41);
    data fork = record+88, resource fork = record+168.
    **Attributes fork в заголовке тома = offset 432** (352 — allocation bitmap, НЕ он!);
    catalog = 272, extents overflow = 192; attributes B-tree = CNID 5.
    Порядок поиска заголовка `cmpf`: **data fork → resource fork → xattr**
    (`com.apple.decmpfs` в attributes B-tree). Типы: 1 = inline после 16-байтного заголовка;
    2 = plain resource fork; 3 = zlib в resource fork (пропустить опциональные 16 байт `cmpf`
    и 2 байта zlib-заголовка); 4 = LZVN в data fork после 16 байт `cmpf`.
    Заголовок `cmpf`: magic `cmpf`, type LE32@4, uncompressed size LE64@8.
  - `LzvnDecoder`: managed raw LZVN по Apple lzfse (`lzvn_decode_base.c`):
    eos 0x06; nop 14/22; sml_l 0xE1–0xEF (L=op&0xF); lrg_l 0xE0 (L=next+16);
    med_d 0xA0–0xBF; lrg_d `(op&7)==7`; pre_d `(op&7)==6` (nibble 4,5,6,8,9,C);
    sml_d `(op&7)<=5`; исключены старшие nibble 7,A,B,D; двухбайтовые операнды — LE;
    match-копия побайтовая (distance может быть меньше длины).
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
- `!!OK_ComfortFiles v1.22.0.dmg` (GPT + APFS, LZFSE) → имя/версия/иконка читаются.
- `!!_BAD_ComfortFiles v1.23.0.dmg` (голый HFS+ том, LZFSE, большой zero-run, decmpfs) →
  имя/версия/иконка читаются, в логе НЕТ `DllNotFoundException: lzfse`.
- Образ с LZMA-чанками (ULMO) → читается, в логе НЕТ `NotImplementedException: Unrecognized run type 2147483656`.
- Обычный HFS+ DMG без сжатия → как раньше.
- RAR с «Encrypt file names» → надпись про пароль, БЕЗ записи в лог; RAR без шифрования имён → обычный список.
- `.cap` BIOS → не картинка; `.cap` Phase One RAW → картинка.
- Текст метаданных AppViewer выделяется мышью и копируется (upstream-фича, не сломать оверлеем).

Тестовые образцы в корне репозитория: `BAD_PowerShortcutsPro v1.5.5.apk`,
`SolidExplorer_manifest_and_arsc_only.apk`, `SwiftBackupPro_manifest_and_arsc_only.apk`
(упаковщики/обфускация), `!!OK_ComfortFiles v1.22.0.dmg`, `!!_BAD_ComfortFiles v1.23.0.dmg`.

## Диагностика DMG (если снова сломается)

- Трейлер `koly` = последние 512 байт файла; `xmlOffset` = BE64@216, `xmlLength` = BE64@224.
- XML-plist → `resource-fork` → `blkx` (массив dict, `Data` = base64 таблицы `mish`).
  Заголовок mish: firstSector BE64@8, dataStart BE64@24, count BE32@200; записи по 40 байт с 204:
  type BE32, comment BE32, sectorNumber BE64, sectorCount BE64, compOffset BE64, compLength BE64.
  Типы: 0/2 = zero, 1 = raw, 0x80000004 = ADC (не поддержан), 0x80000005 = zlib,
  0x80000006 = bzip2, 0x80000007 = LZFSE, 0x80000008 = LZMA (ULMO),
  0x7ffffffe = comment, 0xffffffff = end.
- Несколько blkx с GPT/Apple_APFS = разметка есть; один blkx `Whole_Disk` = разметки нет.
- ФС: APFS → `NXSB` @32 декомпрессированного начала; HFS+ → `H+`/`HX` @1024.
- decmpfs: заголовок `cmpf` + type LE32 + size LE64; типы и расположение — см. раздел фиксов.
- В песочнице: `pip install lzfse` (~5 с) + качать образ через `git/blobs` API; декомпрессировать
  только нужные чанки (лениво), а не весь диск — иначе таймаут вызова (~20 с).
- Пустая карточка + лог DiscUtils = managed-фолбэк не смог; ищи причину в managed-пути
  (Parse/том/decmpfs), а не в нативных dll.

## Процедура обновления upstream (типовая задача «обнови до v4.6.0-N-gXXXXXXX»)

1. Прочитать текущий `ref:` из трёх workflow — это базовый полный SHA для сравнения.
2. Получить полный SHA нового коммита через API (`commits/<short>` → `sha`).
3. Сравнить: `https://api.github.com/repos/QL-Win/QuickLook/compare/<base>...<new>` →
   отфильтровать `files[].filename` по `QuickLook.Plugin.AppViewer`,
   `QuickLook.Plugin.ArchiveViewer`, `QuickLook.Plugin.ImageViewer`.
4. Правила:
   - Менялись только `.csproj` / `.xaml` / `Translations.config` / новые upstream-файлы →
     наши `.cs` НЕ трогать; изменения попадут в сборку автоматически.
   - Менялся `.cs`-файл, который мы перекрываем (см. карту) → СНАЧАЛА перенести изменения
     upstream В НАШУ копию, сохранив поведение фиксов из раздела выше; показать пользователю
     полные обновлённые файлы; только потом обновлять `ref:`.
5. Обновить во ВСЕХ трёх workflow: `ref:` на новый полный SHA и комментарии версии
   (шапка + имя шага checkout) на `v4.6.0-N-g<shortsha>`. Больше нигде версия не хранится.
6. Закоммитить; запустить все три workflow (кнопка Run workflow или
   `POST /repos/AndreySMS/quicklook-apk-fix/actions/workflows/<file>/dispatches`, `ref: main`);
   сообщить результаты и имена артефактов; напомнить про установку и регрессию.

## Стиль и ограничения

- Минимальные диффы относительно upstream; стиль upstream (file-scoped namespaces,
  collection expressions `[]`, ранние return).
- Не добавлять нативные зависимости (LZFSE/LZVN/LZMA/bzip2 — только managed-код).
- Не отправлять PR автору; не менять лицензионные шапки.
- Не коммитить собранные DLL/артефакты в репозиторий.
- Историческая справка: фиксы проверялись на совместимость вплоть до v4.6.0-55-gfe5fe730
  (включая upstream selectable metadata); DMG-фиксы (zero-run, decmpfs, LZMA) добавлены позже.
  Текущий pin может быть новее — смотреть workflow.
