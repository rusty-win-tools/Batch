# Rusty Batch

![Rusty Batch](docs/images/banner.svg)

[Download the latest Windows release](https://github.com/rusty-win-tools/Batch/releases/latest)

Rename and organize files or make resized and converted image copies. Batch is a native Windows application. It does not require a network connection, a subscription, or another Rusty app.

## Make a batch

1. Choose **Add files**, **Add folder**, or drag files and folders onto the window. You can also run `.\Batch.exe ".\Photos" ".\Notes.txt"`. Folders add their immediate files in name order, not subfolders. Duplicate inputs are ignored.
2. Choose a recipe before adding files, or build your own list with **Add rule**. Rules run from top to bottom. Check a rule to enable it; use its arrows to move it. Text, replacement, numbering and case changes operate on the name before the extension. Numbering follows the file list, not the original filenames. Select a preview row to reorder or remove it.
3. **Organize** puts files in a subfolder of each original folder, by current extension, type, modified month (UTC), or a custom name. Stack organization rules for nested folders. Moving a conversion rule above an extension rule changes the folder used.
4. **Resize** fits inside a box without enlargement by default. Uncheck **Fit inside** for an exact size that may stretch the image. **Convert** sets the output format. Select a row to check dimensions. Image rules always create a new file; if needed, Batch adds ` - copy` to keep the original intact. Only the last selected format is encoded.
5. Compare **Before** and **After**. Hover for full paths and errors, or right-click to copy a path. Resolve all blocked rows. **Review** summarizes the changes before you confirm. **Stop** finishes the current file and leaves completed changes recorded.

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

Up to 5,000 files and 32 rules. Use drive-letter paths up to 259 UTF-16 units, without junctions, symbolic links or other reparse points. The image engine handles PNG, JPEG, BMP and WebP, up to 40 megapixels and 16,384 pixels per side. Outputs are static images. Metadata, profiles, animation and transparency may be lost depending on the codec. JPEG is lossy (quality 92); WebP output is lossless.

All processing is local. `%LOCALAPPDATA%\Batch` holds appearance preferences, the running-instance lock and undo records with paths, file metadata and digests, not image backups. Image copies are staged in the output folder. No telemetry or uploads.

## Build

Use current stable Rust (MSVC), Visual Studio C++ build tools and the Windows SDK on Windows. The app includes its own `pulse_ui` based on eframe/egui. File pickers use `rfd`; `image` handles codecs; Windows file APIs, `tempfile`, `sha2` and Serde support safe moves and undo.

```powershell
cargo test --locked
cargo run --locked
.\release.ps1
```

The release script supports `-Architecture x64` and `-Architecture arm64` with the corresponding Rust target and MSVC tools. Tests create isolated fixtures in the project directory and remove them when done.
