<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Batch: Preview, rename, resize and organize files in bulk"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Batch</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Batch/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Batch/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Batch/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Batch/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#make-a-batch">Make a batch</a> &middot; <a href="#shortcuts">Shortcuts</a> &middot; <a href="#limits-and-privacy">Privacy</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Batch/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Rename and organize files, correct camera timestamps or make resized and converted image copies. Batch is a native Windows application. It does not require a network connection, a subscription, or another Rusty app.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Batch/releases/latest/download/Batch-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Batch/releases/latest/download/Batch-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Batch/releases/latest/download/Batch-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Batch/releases/latest/download/Batch-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Batch** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Batch.exe`. Keep `rusty-batch-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Batch.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Batch-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Batch/releases/latest/download/SHA256SUMS.txt) from the same release.

## Make a batch

1. Choose **Add files**, **Add folder**, or drag files and folders onto the window. You can also run `.\Batch.exe ".\Photos" ".\Notes.txt"`. Folders add their immediate files in name order, not subfolders. Duplicate inputs are ignored.
2. Choose a recipe before adding files, or build your own list with **Add rule**. Rules run from top to bottom. Check a rule to enable it; use its arrows to move it. Text, replacement, numbering and case changes operate on the name before the extension. Numbering follows the file list, not the original filenames. Select a preview row to reorder or remove it.
3. **Organize** puts files in a subfolder of each original folder, by current extension, type, modified month (UTC), or a custom name. Stack organization rules for nested folders. Moving a conversion rule above an extension rule changes the folder used.
4. **Resize** fits inside a box without enlargement by default. Uncheck **Fit inside** for an exact size that may stretch the image. **Convert** sets the output format. Select a row to check dimensions. Image rules always create a new file; if needed, Batch adds ` - copy` to keep the original intact. Only the last selected format is encoded.
5. Compare **Before** and **After**. Hover for full paths and errors, or right-click to copy a path. Resolve all blocked rows. **Review** summarizes the changes before you confirm. **Stop** finishes the current file and leaves completed changes recorded.

## Correct a camera clock

1. Pick the **Camera clock** recipe before adding photos, or use **+ Add rule → Camera clock** on an existing list. Use one batch per camera/clock error. The recipe writes JPEG copies in a `Corrected` subfolder. A clock rule alone adds ` - corrected` when the name and folder would be unchanged.
2. Set an **Offset** in days, hours, minutes and seconds. Choose **Earlier** for a camera that ran fast, **Later** for one that ran slow. Or select **Time pair** and enter what the camera showed and the correct local time (`YYYY-MM-DD HH:MM:SS`). **Use selected** takes either value from the selected photo's original capture time; remove a reference-only photo from the list before applying. The shift is *correct minus camera*, including date rollover. Zero makes no copies.
3. Check each before/after capture time, select a row for its target and **All dates**, and review the signed shift and skipped count before confirming. Unsupported files are skipped in full, even with rename rules. Resolve blocked files, collisions or incompatible rules first. **Undo history** removes verified unchanged copies; it never rewrites the original.

Batch reads the actual JPEG APP1 EXIF block (little- or big-endian TIFF). It shifts `DateTimeOriginal` and each present `DateTimeDigitized` and `DateTime` by the same interval, preserving their relative times. Only the 19 date/time bytes in each field are patched in a staged copy. No image re-encoding, filesystem clock adjustment, DST calculation or time-zone conversion. Subseconds, offset tags, GPS, thumbnail, XMP and other metadata remain unchanged, including any private information. Another app may display a different date source.

Use `.jpg`, `.jpeg` or `.jpe` files with one pre-scan EXIF block, complete fixed-width ASCII dates and a valid `DateTimeOriginal`. Missing capture dates, invalid related dates, out-of-range results, ambiguous or overlapping fields, unsupported TIFF layouts (including strips/tiles), oversized headers and incomplete JPEG markers are skipped rather than guessed. The reader bounds the header to 16 MiB and 1,024 segments and does not decode or validate the compressed picture. RAW, HEIC and sidecars are not modified. Do not combine a clock correction with **Resize**, **Convert** or a second clock rule.

## Safety and undo

- Batch checks the preview again before applying. Invalid Windows names, duplicate or occupied targets, file/folder conflicts, and moves onto another input (including swaps and cycles) are blocked. Case-only renames are supported. Neither a move nor a generated file can replace an existing destination.
- Changes are independent, not one all-or-nothing transaction. A locked file, insufficient disk space, or another application changing a file can cause a partial run. Check the error report. Empty folders made by Batch are not removed on undo.
- **Undo history** survives restart. Select a run and confirm **Undo batch** to reverse moves and remove unchanged generated copies. Batch checks file identity, timestamps, length and SHA-256 content before reversing a result. Missing or edited outputs, occupied original names and unavailable originals for copies are left alone. Undo more recent overlapping batches first.
- **Forget** deletes only the selected undo records, not your files. A record is written before each change, so interruption may leave an uncompleted record. Check the actual paths before forgetting it. History is not a backup.

## Shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+O | Add files |
| Ctrl+Enter | Review changes |
| Ctrl+Z | Review undo of the latest batch when not editing text |
| F5 | Recheck files and reload history |
| Ctrl+B | Collapse or expand the sidebar |

## Limits and privacy

Up to 5,000 files and 32 rules. Use drive-letter paths up to 259 UTF-16 units, without junctions, symbolic links or other reparse points. **Resize** and **Convert** handle PNG, JPEG, BMP and WebP, up to 40 megapixels and 16,384 pixels per side. Their outputs are static images. Metadata, profiles, animation and transparency may be lost depending on the codec. JPEG conversion is lossy (quality 92); WebP output is lossless. Clock correction uses a separate byte-preserving copy path.

All processing is local. `%LOCALAPPDATA%\Rusty\Batch.WinUI` holds appearance preferences, the running-instance lock and undo records with paths, file metadata and digests, not image backups. Image copies are staged in the output folder. No telemetry or uploads.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Batch.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyBatch.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Batch.exe` in the build output. Keep `rusty-batch-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build

Use current stable Rust (MSVC), Visual Studio C++ build tools and the Windows SDK on Windows. The app includes its own `pulse_ui` based on eframe/egui. File pickers use `rfd`; `image` handles codecs and `time` handles camera-clock arithmetic; Windows file APIs, `tempfile`, `sha2` and Serde support safe moves and undo.

```powershell
cargo test --locked
cargo run --locked
.\release.ps1
```

The release script supports `-Architecture x64` and `-Architecture arm64` with the corresponding Rust target and MSVC tools. Tests create isolated fixtures in the project directory and remove them when done.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
