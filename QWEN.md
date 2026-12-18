# QWEN.md — QuickLook personal fixes

Контекст проекта для AI-ассистента. Репозиторий: `AndreySMS/quicklook-apk-fix`.
Общение с пользователем — на русском. Комментарии в коде — на английском.

## Формат выдачи правок (ОБЯЗАТЕЛЬНО)

- Любые изменения кода/конфигов выдавать ПОЛНЫМИ файлами для замены целиком
  (`.cs`, `.yml`, `QWEN.md` и т.д.), а не фрагментами, методами или диффами.
- Если меняется несколько файлов — выдать каждый полностью и перечислить, что заменить.
- Не предлагать «вставить строку куда-то»; пользователь сам коммитит готовые файлы.
- Не гадать вслепую: если причина неочевидна, запросить маленькую диагностику
  (hex/mish-дамп, вывод 7-zip по содержимому), а не итератить правки наугад.
- В финальных файлах НЕ оставлять отладочный `ProcessHelper.WriteLog`-спам: лог пишется
  только для реальных ошибок. Для диагностики — временная версия, потом чистая.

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

## Доступ к GitHub из песочницы

- `raw.githubusercontent.com` может быть недоступен; рабочий путь — `api.github.com`
  (contents → `sha`, затем `git/blobs/<sha>` с `Accept: application/vnd.github.raw`).
- Большие файлы качать по одному за вызов; декомпрессировать только нужные чанки (лениво),
  иначе таймаут вызова (~20 с). `pip install lzfse` ~5 с.
- Если образ слишком большой для загрузки — просить вывод 7-zip по содержимому тома и
  hex/mish-дамп (см. «Диагностика DMG»).

## Карта оверлеев: этот репозиторий → куда копируется в upstream

Перекрываем ТОЛЬКО `.cs`-файлы. НИКОГДА не копировать `.csproj` и `.xaml` — они обязаны
браться из upstream (пример: selectable metadata из PR #1722/#1282 живёт в upstream XAML
и `Controls/SelectableTextBlock.*`; мы его не трогаем и получаем автоматически).

| Здесь | Куда (внутри `QuickLook.Plugin/…`) |
|---|---|
| `fix/*.cs` (ApkParser, ApkIconReader, AabParser) | `QuickLook.Plugin.AppViewer/PackageParsers/Apk/` |
| `dmg-fix/*.cs` (DmgReader, DmgArchive, DmgFileSystem, UdifImage, ApfsContainer, HfsPlusVolume, LzfseDecoder, Bzip2Decoder, LzvnDecoder, UdifLzma, LzmaRawDecoder) | `QuickLook.Plugin.AppViewer/PackageParsers/Dmg/` |
| `bundle-fix/BundleParser.cs`, `bundle-fix/ApiLevel.cs` | `QuickLook.Plugin.AppViewer/PackageParsers/Apk/` |
| `bundle-fix/Plugin.cs` | `QuickLook.Plugin.AppViewer/Plugin.cs` |
| `bundle-fix/ApkInfoPanel.xaml.cs` | `QuickLook.Plugin.AppViewer/InfoPanels/ApkInfoPanel.xaml.cs` |
| `archiveviewer-fix/ArchiveInfoPanel.xaml.cs` | `QuickLook.Plugin.ArchiveViewer/ArchiveFile/ArchiveInfoPanel.xaml.cs` |
| `imageviewer-fix/AmbiguousExtensionHelper.cs` | `QuickLook.Plugin.ImageViewer/Helpers/` |
| `apkreader-fix/*` | НЕ собирается workflow. Относится к внешней библиотеке ApkReader 2.1.0.0 (в upstream не менялась). Хранится для справки; не включать в сборку без явной просьбы. |

Новые файлы внутри `dmg-fix/` подхватываются wildcard `dmg-fix/*.cs` — workflow менять не нужно.
`DmgParser.cs` и `DmgInfoPanel.xaml.cs` (InfoPanels) НЕ перекрываем: они уже показывают
общую карточку (имя файла, размер, дату) независимо от Info.plist.

## Суть фиксов — поведение, которое НЕЛЬЗЯ потерять при слиянии с upstream

- `fix/`: иконка APK/AAB не роняет превью. `ApkIconReader.TryRead(zip, icons)` перебирает
  `.png/.webp/.jpg/.jpeg`, проверяет `entry == null`, никогда не бросает исключений;
  при отсутствии иконки метаданные всё равно показываются. В `ApkParser.Parse`:
  `TargetSdkVersion = ApiLevel.Create(baseInfo.TargetSdkVersion ?? baseInfo.MinSdkVersion)`.
- `bundle-fix/`: `.xapk / .apks / .apkm` показываются как APK. Расширения добавлены в `_extensions`
  и в switch-выражения `Prepare`/`View` в `Plugin.cs`; в `ApkInfoPanel.xaml.cs` ветка
  `".xapk" or ".apks" or ".apkm" => BundleParser.Parse(path)`. `ConfirmPath` срезает суффикс `.1`.
- `dmg-fix/`: managed-читалки вместо нативных dll.
  - `UdifImage`: чанки zero/raw/zlib/bzip2/LZFSE/LZMA(`0x80000008`, ULMO). Неподдержан только ADC(`0x80000004`).
    **Zero-fill чанки (type 0/2) любой величины** (hdiutil пишет >100 MiB): лимит `MaxRunLength`
    (32 MiB) только для чанков, рас пакующихся в буфер; zero отдаются нулями в `ReadDisk` без аллокации/кэша.
    `FindPartitions`: GPT, Apple partition map, «голый» том (один blkx `Whole_Disk` → offset 0 на всю длину).
  - `UdifLzma`: чанк `0x80000008` на практике = **полный XZ-контейнер (LZMA2)**, магия `FD 37 7A 58 5A 00`.
    Декодируется через `PureSharpCompress` XZ-поток, найденный **рефлексией** (имя/видимость
    `XZStream` в форке нестабильны → прямой `using` даёт CS0246; рефлексия по имени класса
    `XZStream`/`XzStream` и конструктору `Stream` безопасна). Фолбэк для старых raw-LZMA1: `LzmaRawDecoder`.
    Raw-LZMA1 framing: 5 байт (1 properties + 4 LE dict) + **ведущий 0x00** + 4 байта code + payload;
    properties = `(pb*5+lp)*9+lc`. XZ-чанк может быть больше распакованного (stored block) — это нормально.
  - `LzmaRawDecoder`: self-contained порт LZMA SDK (range-coder + LZMA1), без нативных dll и чужих API.
    Используется только как фолбэк, когда поток не XZ.
  - `DmgReader.Open`: сначала `TryOpenManaged(apfsOnly: true)` (APFS), затем DiscUtils
    (**`VirtualDisk.OpenDisk` внутри try** — сам может бросить `DllNotFoundException`),
    затем при пустом `InfoPlistDict` — `TryOpenManaged(apfsOnly: false)` (HFS+).
    Ошибка DiscUtils логируется только если managed-фолбэк не помог.
    В `ExtractProperties` фолбэк `CFBundleName`, если нет `CFBundleDisplayName`.
  - **`DmgReader.VolumeOpened`**: ставится `true` как только managed-читалка распознала том
    (APFS или HFS+), независимо от наличия `.app`. Если том распознан, но `.app` не найден —
    это **валидный образ-установщик** (приложение внутри `.pkg` или вложенного `.dmg`), НЕ ошибка:
    `Open` делает ранний возврат без DiscUtils и **без `WriteLog`**, `DmgInfoPanel` показывает
    общую карточку (имя файла, размер, дату). `VolumeLabel` заполняется именем тома при
    распознавании; в `ExtractProperties` фолбэк `DisplayName = VolumeLabel`, если приложения нет.
    Это убирает ложную `NotImplementedException: Unrecognized run type 2147483656` в логе для
    APFS/HFS+ образов без `.app` на корне.
  - `HfsPlusVolume`: читает **decmpfs-сжатые файлы** (иначе `Info.plist` в образах hdiutil не читается).
    Флаг сжатия = `ownerFlags & 0x20` (record+41); data fork = record+88, resource fork = record+168.
    **Attributes fork в заголовке тома = offset 432** (352 — allocation bitmap, НЕ он!);
    catalog = 272, extents overflow = 192; attributes B-tree = CNID 5.
    Порядок поиска заголовка `cmpf`: **data fork → resource fork → xattr** (`com.apple.decmpfs`).
    Типы: 1 = inline после 16-байтного заголовка; 2 = plain resource fork;
    3 = zlib в resource fork (пропустить опциональные 16 байт `cmpf` и 2 байта zlib-заголовка);
    4 = LZVN в data fork после 16 байт `cmpf`. Заголовок `cmpf`: magic `cmpf`, type LE32@4, size LE64@8.
  - `LzvnDecoder`: managed raw LZVN по Apple lzfse (`lzvn_decode_base.c`):
    eos 0x06; nop 14/22; sml_l 0xE1–0xEF (L=op&0xF); lrg_l 0xE0 (L=next+16);
    med_d 0xA0–0xBF; lrg_d `(op&7)==7`; pre_d `(op&7)==6` (nibble 4,5,6,8,9,C);
    sml_d `(op&7)<=5`; исключены старшие nibble 7,A,B,D; двухбайтовые операнды — LE;
    match-копия побайтовая (distance может быть меньше длины).
- `archiveviewer-fix/`: RAR/7z с «Encrypt file names». В `BeginLoadArchive` ОТДЕЛЬНЫЙ
  `catch (CryptographicException e) when (e.Message.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)`
  ДО общего `catch (Exception)`. Штатная ситуация: в лог (`ProcessHelper.WriteLog`) НЕ писать,
  только `Debug.WriteLine(e)`; показать `lblLoading.Content = "Password-protected archive (file names are encrypted)"`
  и вернуться ДО установки `LoadPercent = 100` (иначе сетка загрузки скроется).
- `imageviewer-fix/`: маршрутизация `.cap`. В `AmbiguousExtensions` добавлен `.cap`;
  `GetRoute` для `.cap` = `IsPhaseOneRaw(path) ? Route.Image : Route.Unknown`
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
5. Сборка ТОЛЬКО csproj плагина (решение — `QuickLook.slnx`, не собирать целиком):
   `$root = (Get-Location).Path + "\"; msbuild QuickLook.Plugin\<Plugin>\<Plugin>.csproj /restore /m /p:Configuration=Release "/p:SolutionDir=$root"`
6. Листинг `Build/Release/QuickLook.Plugin/<Plugin>/`.
7. `actions/upload-artifact@v4`: имя `QuickLook.Plugin.<Plugin>-fixed`,
   path `Build/Release/QuickLook.Plugin/<Plugin>/`, `if-no-files-found: error`.

Предупреждение раннера «Node.js 20 is deprecated …» — информационное, на сборку не влияет.
Внутренние API PureSharpCompress (напр. `LzmaDecoder`) могут быть internal/отсутствовать → CS0246.
Публичные/рефлексивные обращения безопасны; при сомнении — self-contained managed-код.
Внимание: `ExtractProperties` использует `out object value` + `value is string stringValue` в
ОТДЕЛЬНЫХ блоках `{ }` — без скобок будет CS0128 (повторное объявление `stringValue`).

## Установка и регрессионная проверка

Установка: заменить `%LOCALAPPDATA%\QuickLook\Plugins\<Plugin>\` содержимым артефакта,
полностью выйти из QuickLook (трей) и запустить снова. Если DLL не обновляется — удалить
папку плагина целиком и распаковать артефакт заново.
Проверять после каждой пересборки:
- APK с не-png иконкой (webp/xml/отсутствует) → карточка с метаданными, не пустая и не «Preview failed».
- `.xapk / .apks / .apkm` → отображаются как APK.
- `!!OK_ComfortFiles v1.22.0.dmg` (GPT + APFS, LZFSE) → имя/версия/иконка читаются.
- `!!_BAD_ComfortFiles v1.23.0.dmg` (голый HFS+, LZFSE, большой zero-run, decmpfs) →
  имя/версия/иконка читаются, в логе НЕТ `DllNotFoundException: lzfse`.
- Образ с ULMO/XZ-чанками (APFS) → читается, в логе НЕТ `NotImplementedException: Unrecognized run type 2147483656`.
- `!!_BAD_ParallelsDesktopBusiness v27.2.0-58772b.dmg` (APFS, XZ, **без .app** — установщик) →
  общая карточка (имя файла, размер, дата, имя тома), в логе **НЕТ** записей.
- Обычный HFS+ DMG без сжатия → как раньше.
- RAR с «Encrypt file names» → надпись про пароль, БЕЗ записи в лог; RAR без шифрования имён → обычный список.
- `.cap` BIOS → не картинка; `.cap` Phase One RAW → картинка.
- Текст метаданных AppViewer выделяется мышью и копируется (upstream-фича, не сломать оверлеем).

Тестовые образцы в корне репозитория: `BAD_PowerShortcutsPro v1.5.5.apk`,
`SolidExplorer_manifest_and_arsc_only.apk`, `SwiftBackupPro_manifest_and_arsc_only.apk`,
`!!OK_ComfortFiles v1.22.0.dmg`, `!!_BAD_ComfortFiles v1.23.0.dmg`.

## Диагностика DMG (если снова сломается)

- Пустая карточка + лог DiscUtils = managed-фолбэк не смог; ищи причину в managed-пути
  (Parse/том/decmpfs/декодер), а не в нативных dll.
- Пустая карточка БЕЗ лога и без имени приложения = том открыт, но `.app` нет (установщик) →
  это ожидаемо (VolumeOpened), общая карточка корректна.
- Трейлер `koly` = последние 512 байт; `dataFork`=BE64@24, `xmlOffset`=BE64@216, `xmlLength`=BE64@224.
- XML-plist → `resource-fork` → `blkx` (массив dict, `Data`=base64 `mish`).
  mish: firstSector BE64@8, dataStart BE64@24, count BE32@200; записи по 40 байт с 204:
  type BE32, comment BE32, sectorNumber BE64, sectorCount BE64, compOffset BE64, compLength BE64.
  Типы: 0/2=zero, 1=raw, 0x80000004=ADC(не поддержан), 0x80000005=zlib, 0x80000006=bzip2,
  0x80000007=LZFSE, 0x80000008=LZMA/ULMO(=XZ), 0x7ffffffe=comment, 0xffffffff=end.
- Несколько blkx с GPT/Apple_APFS = разметка есть; один blkx `Whole_Disk` = разметки нет.
- ФС: APFS → `NXSB`@32 декомпрессированного начала; HFS+ → `H+`/`HX`@1024.
- **Framing LZMA-чанка: первые байты `FD 37 7A 58 5A 00` = XZ-контейнер (LZMA2), НЕ raw-LZMA1.**
  raw-LZMA1 (фолбэк): байт0=props(часто 5d), байты1–4=dict LE, байт5=0x00, байты6–9=code.
- decmpfs: заголовок `cmpf` + type LE32 + size LE64; типы/расположение — см. раздел фиксов.
- Если образ большой — попросить вывод 7-zip по содержимому тома (есть ли `.app` на корне) и
  дамп этим PowerShell (путь подставить):

```powershell
$p = 'C:\path\to\image.dmg'
$fs = [IO.File]::OpenRead($p)
function ReadAt([long]$off,[int]$n){ $b=New-Object byte[] $n; $fs.Seek($off,'Begin')|Out-Null; $r=0; while($r -lt $n){$k=$fs.Read($b,$r,$n-$r); if($k -le 0){break}; $r+=$k}; return ,$b }
function BE32([byte[]]$b,[int]$o){ ([uint32]$b[$o] -shl 24) -bor ([uint32]$b[$o+1] -shl 16) -bor ([uint32]$b[$o+2] -shl 8) -bor $b[$o+3] }
function BE64([byte[]]$b,[int]$o){ ([uint64](BE32 $b $o) -shl 32) -bor (BE32 $b ($o+4)) }
$len=$fs.Length; $koly=ReadAt ($len-512) 512
$dataFork=BE64 $koly 24; $xmlOff=BE64 $koly 216; $xmlLen=BE64 $koly 224
Write-Host ("koly dataFork={0} xmlOff={1} xmlLen={2}" -f $dataFork,$xmlOff,$xmlLen)
$xml=[Text.Encoding]::UTF8.GetString((ReadAt $xmlOff ([int]$xmlLen)))
$firstComp=$null
foreach($m in [regex]::Matches($xml,'<data>([\s\S]*?)</data>')){
  $mish=[Convert]::FromBase64String($m.Groups[1].Value.Trim())
  if($mish.Length -lt 204){continue}; if((BE32 $mish 0) -ne 0x6d697368){continue}
  $fs0=BE64 $mish 8; $ds=BE64 $mish 24; $cnt=BE32 $mish 200
  Write-Host ("blkx firstSector={0} dataStart={1} count={2}" -f $fs0,$ds,$cnt)
  for($i=0;$i -lt [Math]::Min(3,$cnt);$i++){
    $o=204+40*$i
    $t=BE32 $mish $o; $sn=BE64 $mish ($o+8); $sc=BE64 $mish ($o+16); $co=BE64 $mish ($o+24); $cl=BE64 $mish ($o+32)
    Write-Host ("  run{0} type=0x{1:x8} sectorNum={2} sectorCount={3} bytes={4} compOff={5} compLen={6}" -f $i,$t,$sn,$sc,($sc*512),$co,$cl)
    if($i -eq 0 -and $null -eq $firstComp){$firstComp=$dataFork+$ds+$co}
  }
}
if($null -ne $firstComp){ $h=ReadAt $firstComp 48; Write-Host ("first comp bytes: "+(($h|ForEach-Object{$_.ToString('x2')}) -join ' ')) }
$fs.Close()
