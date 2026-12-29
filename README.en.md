# PhotoExplorer

[日本語](README.md) | **English**

A Windows and macOS app that takes the photos you dumped off your camera or SD card and **sorts them into a clean folder structure automatically, based on their EXIF data: capture date, camera, location and more**.

> The app's interface is in Japanese. This guide gives each on-screen label in Japanese with an English translation, so you can match them to what you see on screen.

![Run log screen](docs/images/01-log.png)

For example, set 整理する写真 (Photos to organize) to your SD card and 保存先 (Destination) to `D:\Pictures`, run it, and you get:

```
D:\Pictures
├── 2024
│   ├── 07
│   │   ├── Canon_EOS_R5
│   │   │   ├── IMG_1001.JPG
│   │   │   └── IMG_1002.JPG
│   │   └── Sony_A7IV
│   │       ├── DSC1010.ARW
│   │       ├── DSC1010.xmp   ← Lightroom sidecars move with their photo
│   │       └── DSC1010.JPG
│   └── 08
│       └── ...
└── 2023
    └── ...
```

You choose the folder layout with a template such as `{yyyy}/{mm}/{dd}/{camera}`. You can also sort by location (city), lens, or file type (RAW vs JPEG).

---

## Features

- **Finds your photos** — Searches a folder and all its subfolders for JPEG, HEIC and RAW files from all major brands (CR3 / NEF / ARW / RAF / ORF / RW2 / DNG and more). Videos (mp4 / mov) can be included too.
- **Organizes by shooting info** — Reads capture date and time, camera, lens, GPS location and star rating, then copies or moves each file into the folder your template describes. It can rename files as well.
- **Lets you try first** — お試し (Trial) mode never touches a file. It only shows where each file would go.
- **Finds duplicates** — Detects files with identical content by hash and lists them with thumbnails. Extra copies can go to a holding folder or the Windows Recycle Bin.
- **Lets you undo** — Every copy and move is recorded. One click reverts a run, even an interrupted one or one from days ago.
- **Library view** — Browse your organized photos as thumbnails. Narrow them down by camera, lens, location, date range or rating, e.g. "only shots from the GR", "4 stars and up", or "taken in Kyoto".
- **Shows statistics** — Charts by camera, lens, month, location, hour of day and day of week, plus a history of past runs.
- **Safe to re-run** — Photos already in the destination are skipped, so you can point it at the whole SD card every time without creating duplicates.
- **Import by plugging in your camera** — Notices SD cards and cameras or phones connected directly over USB (PTP / MTP), and imports only the new photos with one click. It can also import automatically without asking and stay in the system tray.

---

## Using it on a Mac

Runs on macOS 15 or later (Apple silicon and Intel). The screens and features are nearly the same as on Windows, so read this guide with Explorer as Finder, the system tray as the menu bar, and Ctrl as ⌘.

1. From **[Releases](https://github.com/sui-sfc/PhotoExplorer/releases/latest)**, download **`PhotoExplorer-macos-arm64.zip`** (Apple silicon) or **`PhotoExplorer-macos-x64.zip`** (Intel), unzip it and move `PhotoExplorer.app` to Applications.
2. macOS blocks the first launch because the app is not notarized by Apple. Click Done, then open System Settings → Privacy & Security and click Open Anyway near the bottom.
3. Install ExifTool with the macOS package from [exiftool.org](https://exiftool.org/), or run `brew install exiftool`. Either one is found automatically.

Differences from the Windows version:

- Camera import works with **SD cards and other storage that mounts as a disk**. Cameras and phones connected directly over USB (PTP / MTP) are not supported yet.
- HEIC and RAW thumbnails use macOS itself, so no extra codecs are needed.
- Clicking a notification does not open the app. Use the menu bar icon instead.
- Settings and history are stored in `~/Library/Application Support/PhotoExplorer`.

To build it yourself, run `PhotoExplorer.Mac/build-app.sh` on a Mac with the .NET 10 SDK. The app is created in `dist`.

---

## Getting started

### 1. Download

Open **[Releases (latest)](https://github.com/sui-sfc/PhotoExplorer/releases/latest)**, download **`PhotoExplorer-win-x64.zip`** from "Assets", and extract it anywhere.

- No .NET installation is required.
- If Windows shows "Windows protected your PC" on first launch, click "More info" → "Run anyway".


### 2. Get ExifTool

PhotoExplorer uses the free tool [ExifTool](https://exiftool.org/) by Phil Harvey to read photo metadata. It is **not bundled**, so download it yourself:

1. On the exiftool.org home page, download the **Windows Executable** (64-bit zip).
2. The zip contains `exiftool(-k).exe` and an `exiftool_files` folder. Put **both** into the `Resources` folder next to `PhotoExplorer.exe`.

```
PhotoExplorer.exe
Resources\
├── exiftoolの置き場所.txt   (setup instructions, in Japanese)
├── exiftool(-k).exe         ← renaming it to exiftool.exe is fine
└── exiftool_files\
```

If ExifTool isn't found, a yellow banner appears in the 整理・取り込み (Organize) tab. Its buttons do the work for you: exiftool.org を開く (Open exiftool.org) and Resources フォルダを開く (Open the Resources folder). After adding the files, click 再確認 (Check again). When the 設定 (Settings) tab shows "exiftool 13.xx を使用" (using exiftool 13.xx) in green, you're ready.

If ExifTool is already on your PATH, it is used automatically. To use a copy somewhere else, set its location in the 設定 (Settings) tab.

> Sorting by city (`{city}` etc.) requires ExifTool **12.78 or later**.

### 3. Launch and organize

1. Set **整理する写真** (Photos to organize) to the folder containing your photos. You can also drag and drop a folder from Explorer.
2. Set **保存先** (Destination) to the folder where the organized photos should go.
3. Pick a **フォルダ構成** (Folder layout) from the list or type your own. A preview such as `例: D:\Pictures\2024\07\15\Canon_EOS_R5\IMG_0001.CR3` appears right below it.
4. Under 実行方法 (How to run), choose **お試し (Trial)** and click お試しで実行 (Run trial), or press F5. No files are changed.
5. Check where everything will go on the ファイル一覧 (File list) tab. If it looks right, choose **コピー (Copy)**, which keeps the originals, or **移動 (Move)**, and run again.

![File list](docs/images/02-files.png)

If something goes wrong, click 直前の実行を元に戻す (Undo last run). Copied files are deleted and moved files return to their original place.

---

## A tour of the screens

### Library (ライブラリ)

Shows every photo PhotoExplorer has read so far as a thumbnail grid. Use the drop-downs at the top to filter by camera, lens, location, type, star rating, capture date, or search text (matches file path, camera, lens, and location). Click a photo — or browse with arrow keys — to see it larger on the right along with its shooting details. Double-click or press Enter to open it, or click 地図で開く (Open in map) to view GPS-tagged shots in Google Maps.

![Library, showing only GR photos](docs/images/07-library.png)

- It lists photos the app has read at least once (trial runs count too). After organizing, it shows the copy or moved file at its new location.
- RAW thumbnails and previews are extracted directly from embedded JPEG previews, so they display quickly without needing extra Windows codecs.
- Photos moved or deleted by other tools are hidden by default; check 見つからないファイルも表示 (Show missing files) to see them.
- Export the currently filtered grid to CSV anytime via その他 (More) → 一覧を CSV で保存 (Save list as CSV).
- Thumbnails are saved after the first view, so they appear instantly next time. Clear them anytime with キャッシュ削除 (Clear cache).

### Statistics (統計)

Charts show your camera and lens mix, focal lengths, ISO values, the hours and weekdays you shoot most, where you shoot, and more. From the run history (実行履歴) below, you can undo any past run individually.

![Statistics](docs/images/03-statistics.png)

### Duplicates (重複)

Files with identical content are grouped together with thumbnails. A green frame marks the file to keep (残す) and an orange frame marks the extra copy (重複). Copy-like names ("(1)", "- コピー") and backup folders are treated as extras, while files with XMP sidecars are preferred. Click これを残す (Keep this) on any card to swap which copy is kept.

![Duplicates](docs/images/04-duplicates.png)

### Advanced options (詳細オプション)

![Advanced options](docs/images/06-options.png)

| Option | What it does |
|---|---|
| 動画も整理する (Include videos) | Also processes mp4 / mov / mts and similar files |
| XMP サイドカーも一緒に動かす (Move XMP sidecars too) | Keeps `IMG_0001.xmp` or `IMG_0001.CR3.xmp` next to its photo, and renames the sidecar when the photo is renamed |
| コピー後に中身を検証する (Verify after copying) | Re-reads each written file and compares hashes with the original |
| 重複を探す (Find duplicates) | Turn off for a slightly faster run |
| 前回の読み取り結果を再利用 (Reuse previous results) | Unchanged files reuse cached metadata, making repeat runs much faster |
| 移動後に空になった入力フォルダを削除 (Clean empty source folders after a move) | Automatically removes subfolders under the input folder that become empty after moving (never deletes the input root itself) |
| 同じフォルダ内でそのまま移動を許可する (Allow moving within the same folder) | Lets you move with the same folder as both input and output. On the same drive, files are renamed with `File.Move` instead of copied, rebuilding the folder structure almost instantly (opt-in, at your own risk) |
| 高速直接移動 (Fast direct move) | When moving to another drive, skips the SHA-256 re-read verification and `fsync`, deleting the source once the sizes match (opt-in, at your own risk) |
| 撮影日がないファイルをまとめる (Group files with no capture date) | Collects files without a capture date, such as scans, into a folder like `_NoDate`. When off, the file's own timestamp is used |
| 詳細ログ (Verbose log) | Logs what was read from every single file, for when photos aren't sorted as expected |

### Settings tab (設定)

![Settings tab](docs/images/05-settings.png)

![Dark theme](docs/images/09-library-dark.png)

| Setting | What it does |
|---|---|
| カメラ・SD カードをつないだら知らせる (Notify when a camera or SD card is connected) | Shows a banner when it finds an SD card or USB drive with a `DCIM` folder, or a camera or phone connected directly over USB |
| 確認せずに自動で取り込む (Import automatically) | Imports new photos as soon as the camera is connected |
| 取り込み後、検証できた写真をカードから削除 (Delete verified photos from the card) | Deletes from the card only the photos whose SHA-256 matches the imported file (off by default) |
| 閉じるボタンでタスクトレイに常駐する (Stay in the system tray when closed) | Closing the window keeps the app in the system tray, where it keeps watching for cameras. To quit, right-click the tray icon → 「終了」 (Exit) |
| Windows の起動時にタスクトレイで起動する (Start with Windows) | Starts in the system tray, without a window, when you sign in |
| 取り込んだ写真を作業用フォルダにもコピー (Also copy imports to a working folder) | Also keeps newly imported photos in a working folder, for example on an internal SSD. When the size limit (GB) is exceeded, the oldest imports are deleted first |
| 配色 (Theme) | Follow Windows (default), Light or Dark |
| 確認ダイアログ (Confirmation dialogs) | Choose whether to confirm before copying, before moving, and when closing during a run. Operations that cannot be undone are always confirmed |

### Importing from a camera (カメラからの取り込み)

Insert an SD card into a card reader, or connect a camera or phone with a USB cable, and a banner appears at the top of the window (or a tray notification while the window is closed). Click 「取り込む」 (Import) to **copy** the photos using your current destination, folder template and duplicate settings.

- Sources are SD cards and USB drives with a `DCIM` folder at the root, and cameras or phones connected directly over USB (PTP / MTP).
- Photos that were already imported are skipped next time, so only new photos come in each time you connect the card. Undoing an import makes those photos importable again.
- With "Delete verified photos from the card", only photos whose SHA-256 matches the file in the destination are deleted from the card. Files that are not imported (such as videos) and photos that could not be verified stay on the card. Undoing such an import keeps the imported photos instead of deleting them.
- **Working folder (for RAW development)**: With "Also copy imports to a working folder", newly imported photos (and their sidecars) are also copied into one folder per import, such as `2026-12-02_153000_EOS_DIGITAL\2026\12\IMG_0001.CR3`.
  - When the total exceeds the limit, the oldest import folders are deleted first. Only folders the app created (those with the hidden `.photoexplorer-working-copy` file) are deleted; folders you put there yourself are never touched. Anything you save inside an import folder, such as developed files, is deleted along with that folder.
  - If a single import alone exceeds the limit, the app asks before deleting all older imports to make room. During automatic imports, the copy is put on hold until you confirm it from the notification or the 「作業用フォルダにコピー」 (Copy to working folder) button at the top of the window.
  - Photos are still imported into your library as usual, so nothing is lost when working-folder files are deleted.

---

## Folder layout templates

Each `/`-separated part becomes a folder. The file-name template accepts the same variables (the extension is added automatically). On the ヘルプ (Help) tab, clicking a variable appends it to your template.

| Variable | Meaning | Example |
|---|---|---|
| `{yyyy}` / `{yy}` | Capture year (4 / 2 digits) | 2024 / 24 |
| `{mm}` / `{MMM}` | Capture month (2 digits / English abbreviation) | 07 / Jul |
| `{dd}` / `{ddd}` | Capture day / Weekday (3-letter English) | 15 / Mon |
| `{HH}` `{min}` `{ss}` | Capture hour, minute, second | 09 05 42 |
| `{camera}` | Camera name | Canon_EOS_R5 |
| `{make}` | Manufacturer | Canon |
| `{lens}` | Lens name | Canon_RF24-105_F4L |
| `{focal}` / `{iso}` | Focal length / ISO | 50mm / ISO400 |
| `{orientation}` | Orientation (Landscape / Portrait / Square) | Landscape |
| `{type}` | Kind (JPEG / RAW / HEIF / VIDEO) | RAW |
| `{ext}` | File extension | cr3 |
| `{rating}` | Star rating (0 if none) | 4 |
| `{city}` `{region}` `{country}` `{countrycode}` | Location (photos with GPS only) | Shibuya / Tokyo / Japan / JP |
| `{name}` | Original file name (without extension) | IMG_0001 |

Common combinations:

| Template | Result |
|---|---|
| `{yyyy}/{mm}/{dd}/{camera}` | 2024\07\15\Canon_EOS_R5\IMG_0001.CR3 |
| `{yyyy}/{yyyy}-{mm}-{dd}` | 2024\2024-07-15\IMG_0001.CR3 |
| `{yyyy}/{mm}/{type}` | 2024\07\RAW\IMG_0001.CR3 |
| `{country}/{city}/{yyyy}-{mm}` | Japan\Shibuya\2024-07\IMG_0001.CR3 |
| File name `{yyyy}{mm}{dd}_{HH}{min}{ss}` | …\20240715_090542.CR3 |

### Custom camera and lens names

In the 設定 (Settings) tab, click カメラ名・レンズ名の置き換え設定を開く (Open camera/lens name mappings) to open `mappings.json` in Notepad. On the left, put the original name (a partial match works); on the right, the folder name you want. Save, and the next run uses it.

```json
{
  "Camera": {
    "RICOH GR IIIx": "GR3x",
    "ILCE-7M4": "a7IV"
  },
  "Lens": {
    "FE 24-70mm F2.8 GM II": "2470GM2"
  }
}
```

---

## Safety

- **Nothing is overwritten.** If a different file with the same name exists, a number is added, like `IMG_0001_001.JPG`.
- **No double copies.** A file whose identical content already exists in the destination is skipped.
- **Copies are verified.** Each written file is read back and checked against the original.
- **Moves across drives are careful.** A move to another drive runs as copy → verify → delete original.
- **Everything is recorded.** Operations are logged one by one, so even if a run is stopped or the PC crashes, everything done up to that point can be undone.
- **Camera cards are handled with care.** Camera imports always copy, and the optional card cleanup deletes only photos whose SHA-256 matches the imported file.
- **Settings are checked first.** Problems such as the same folder for input and destination, template typos, or an unwritable destination are reported before anything runs. Moving asks for confirmation.

---

## FAQ

**Camera names show as `Unknown`, or capture dates are wrong**
ExifTool probably wasn't found. Check the ExifTool status in the 設定 (Settings) tab. If that looks fine, turn on 詳細ログ (Verbose log) and run again: the log shows the Make / Model / date read from each file.

**City names show as `Unknown`**
Either the photo has no GPS data or your ExifTool is older than 12.78.

**HEIC or RAW thumbnails show プレビューなし (No preview)**
Install the "HEIF Image Extensions" and "Raw Image Extension" from the Microsoft Store. Organizing works either way.

**Why are repeat runs faster?**
PhotoExplorer remembers the metadata it read last time and reuses it for files that haven't changed.

**Where are settings and history stored?**
In `%LocalAppData%\PhotoExplorer` (you can open it from the ヘルプ (Help) tab). Put an empty file named `portable.txt` next to `PhotoExplorer.exe` to switch to portable mode: data is then stored in a `Data` folder beside the exe, so you can carry it on a USB stick.

**Does it run on macOS or Linux?**
No, it is Windows-only (Windows 10 / 11).

### Keyboard shortcuts

| Key | Action |
|---|---|
| F5 | Run |
| Esc | Stop |
| Ctrl + S | Save log |
| Ctrl + E | Export file list as CSV |

---

## License

[MIT License](LICENSE). Copyright (c) 2026 sui-sfc

You are free to modify, redistribute and use it commercially, as long as you keep the copyright notice (`Copyright (c) 2026 sui-sfc`) and the license text.

Open-source components used by PhotoExplorer are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). ExifTool (by Phil Harvey) is not bundled.
