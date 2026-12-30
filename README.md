# Rusty Batch

![Rusty Batch](docs/images/banner.svg)

[Download the latest Windows release](https://github.com/rusty-win-tools/Batch/releases/latest)

Rename and organize files, correct camera timestamps or make resized and converted image copies. Batch is a native Windows application. It does not require a network connection, a subscription, or another Rusty app.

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

All processing is local. `%LOCALAPPDATA%\Batch` holds appearance preferences, the running-instance lock and undo records with paths, file metadata and digests, not image backups. Image copies are staged in the output folder. No telemetry or uploads.

## Build

Use current stable Rust (MSVC), Visual Studio C++ build tools and the Windows SDK on Windows. The app includes its own `pulse_ui` based on eframe/egui. File pickers use `rfd`; `image` handles codecs and `time` handles camera-clock arithmetic; Windows file APIs, `tempfile`, `sha2` and Serde support safe moves and undo.

```powershell
cargo test --locked
cargo run --locked
.\release.ps1
```

The release script supports `-Architecture x64` and `-Architecture arm64` with the corresponding Rust target and MSVC tools. Tests create isolated fixtures in the project directory and remove them when done.
