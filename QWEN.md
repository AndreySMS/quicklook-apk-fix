# Контекст проекта quicklook-apk-fix

## Что это за репозиторий
Это НЕ форк QuickLook, а набор исправленных файлов. В GitHub Actions они накладываются
поверх официальных исходников QL-Win/QuickLook, после чего собирается DLL нужного плагина.
QuickLook распространяется под GPL-3.0; правки делаются для личного использования.

## Закреплённая версия upstream
QuickLook v4.6.0-55-gfe5fe730
SHA: fe5fe730e35fe49e43ae862f74f6dd27195eef0a
Все три workflow должны ссылаться на один и тот же SHA.

## Куда кладутся файлы (карта наложения)
| Файл в этом репо | Путь в исходниках QuickLook |
|---|---|
| fix/*.cs | QuickLook.Plugin/QuickLook.Plugin.AppViewer/PackageParsers/Apk/ |
| dmg-fix/*.cs | QuickLook.Plugin/QuickLook.Plugin.AppViewer/PackageParsers/Dmg/ |
| bundle-fix/BundleParser.cs | .../PackageParsers/Apk/ |
| bundle-fix/ApiLevel.cs | .../PackageParsers/Apk/ |
| bundle-fix/Plugin.cs | QuickLook.Plugin/QuickLook.Plugin.AppViewer/Plugin.cs |
| bundle-fix/ApkInfoPanel.xaml.cs | .../InfoPanels/ApkInfoPanel.xaml.cs |
| archiveviewer-fix/ArchiveInfoPanel.xaml.cs | QuickLook.Plugin/QuickLook.Plugin.ArchiveViewer/ArchiveFile/ |
| imageviewer-fix/AmbiguousExtensionHelper.cs | QuickLook.Plugin/QuickLook.Plugin.ImageViewer/Helpers/ |
| apkreader-fix/*.cs | библиотека ApkReader — СЕЙЧАС НЕ ПРИМЕНЯЕТСЯ (upstream не менялся, 2.1.0.0) |

Копируются ТОЛЬКО .cs-файлы. .xaml и .csproj всегда берутся из upstream — иначе
затираются его улучшения (например, selectable metadata из PR #1722/#1282).

## Суть фиксов
- fix/ApkParser.cs — TargetSdkVersion ?? MinSdkVersion; иконка читается через
  ApkIconReader.TryRead. Upstream падает с NullReferenceException, если иконка
  адаптивная (.xml) или отсутствует, и теряет все метаданные.
- fix/ApkIconReader.cs — новый файл: перебирает .png/.webp/.jpg/.jpeg, никогда не бросает.
- dmg-fix/* — managed-читалки (UdifImage, ApfsContainer, HfsPlusVolume, LzfseDecoder,
  Bzip2Decoder). DmgReader.TryOpenManaged вызывается, когда DiscUtils не берёт APFS
  или LZFSE/bzip2-сжатый образ; плюс fallback на CFBundleName.
- bundle-fix/Plugin.cs + BundleParser.cs — поддержка .xapk / .apks / .apkm.
- bundle-fix/ApkInfoPanel.xaml.cs — отличается от upstream ОДНОЙ строкой в switch:
  ".xapk" or ".apks" or ".apkm" => BundleParser.Parse(path).
- archiveviewer-fix/ArchiveInfoPanel.xaml.cs — отдельный catch CryptographicException
  (фильтр when по слову "password") перед общим catch. RAR/7z с «Шифровать имена файлов»:
  показываем «Password-protected archive (file names are encrypted)» и НЕ пишем в лог.
- imageviewer-fix/AmbiguousExtensionHelper.cs — добавлено .cap + IsPhaseOneRaw,
  чтобы прошивки BIOS не открывались как битые картинки.
- apkreader-fix/* — padding атрибутов, пропуск неизвестных ARSC-чанков, ResolveAlias,
  отбрасывание невалидных XML-имён атрибутов (защита от упаковщиков APK).

## Правила GitHub Actions
- ref: ТОЛЬКО полный 40-символьный SHA. Короткие хеши (e64100e2) и тег 4.6.0 — НЕ работают,
  сборка падала. Тег 4.6.0 к тому же СТАРШЕ нужных коммитов.
- Сборка одного проекта:
  msbuild QuickLook.Plugin\<Plugin>\<Plugin>.csproj /restore /m /p:Configuration=Release "/p:SolutionDir=$root"
- Артефакт лежит в Build/Release/QuickLook.Plugin/<Plugin>/
- Warning «Node.js 20 is deprecated» — игнорировать, на сборку не влияет.

## Как обновляться на новую версию QuickLook
1. Открыть compare/<старый SHA>...<новый SHA>, вкладка Files changed,
   отфильтровать по AppViewer / ArchiveViewer / ImageViewer.
2. Если изменились только .csproj / .xaml / Translations.config — наши файлы править НЕ нужно,
   достаточно обновить SHA и комментарии в трёх workflow.
3. Если изменился .cs, который мы подменяем, — взять НОВУЮ upstream-версию за основу
   и перенести наши правки поверх (не наоборот!).
4. Новые upstream-файлы (например Controls/SelectableTextBlock.*) копировать не нужно —
   они приходят вместе с checkout.
5. Фильтрация большого diff в PowerShell:
   Select-String -Path 'путь\diff.txt' -Pattern '^diff --git a/(QuickLook\.Plugin\.(AppViewer|ArchiveViewer|ImageViewer))' | ForEach-Object { $_.Line }

## Установка собранного плагина
Заменить папку в %LOCALAPPDATA%\QuickLook\Plugins\<Plugin>\, полностью выйти из QuickLook
(иконка в трее) и запустить заново.

## Стиль работы
- Комментарии в коде — на английском, в стиле upstream; copyright-заголовки сохранять.
- Ответы пользователю — на русском.
- Не менять форматирование upstream без необходимости: файлы подменяются целиком,
  лишний шум усложняет сравнение с следующей версией.
