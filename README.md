<img src="assets/icon.svg" width="64" height="64" alt="">

# CollaNote Viewer

A read-only Windows desktop viewer for CollaNote handwriting. It draws ink from the saved points and pen styles, so you can zoom in even when the notebook thumbnail is blank. The app reads local files. iCloud for Windows handles downloading and syncing them.

[Download the Windows app](https://github.com/FranciscoPorto-dev/collanote-viewer/releases/latest/download/CollaNoteViewer.exe) · [Release notes](https://github.com/FranciscoPorto-dev/collanote-viewer/releases/latest) · [MIT license](LICENSE)

![CollaNote Viewer showing the Physics folder and a sample notebook with a handwritten projectile motion diagram](docs/images/notebook-library.png)

## Install

Download `CollaNoteViewer.exe` and open it once on Windows with .NET Framework 4.8. It installs itself for your Windows account without administrator rights, then opens. After that, search for **CollaNote Viewer** in Start. You can delete the downloaded file.

The app is copied to `%LOCALAPPDATA%\CollaNoteViewer`. To remove it, close the viewer and uninstall **CollaNote Viewer** from **Settings > Apps > Installed apps**. Your notes are not touched.

Windows may warn about an unknown publisher because the executable has no Authenticode certificate. Only continue if you downloaded it from this repository. You can compare its SHA-256 with the one in the release notes.

## Open a notebook

At startup the viewer looks in `%USERPROFILE%\iCloudDrive\iCloud~CollaNote\All Notes` and opens the most recently modified notebook it finds.

- **Open folder** selects a library or a single `.cnote` folder. When the library has subfolders, the sidebar shows a **Folders** section.
- Select a folder to list its notebooks, including those in subfolders. Use the arrow beside a folder to expand it. Select a note below to open it. Empty folders stay visible with a count of zero.
- Search filters notebook names within the selected folder. Choose **All notes** to search the entire library.
- **Open file** selects a `.cpage`, a notebook's `basenote.cdat` or `manifest.cnm`, or a ZIP containing one notebook. You can also drag a notebook onto the window or pass its path on the command line.
- **Fit page** opens the whole sheet at its saved proportions. **Fit ink** zooms to the handwriting. Use the width button to fill the window horizontally. Drag the paper to pan.
- Scroll vertically with the mouse wheel, trackpad or a drag to move between sheets. The page counter follows the viewport. The viewer loads visible sheets and their immediate neighbors.
- Leave the notebook open while writing on your iPad. The viewer refreshes visible pages when iCloud for Windows delivers changes. New pages appear in the same scrolling view.

Press **Ctrl+B** to hide the sidebar while reading. The page counter follows you as you scroll between sheets.

![The same sample notebook scrolled between two pages with the sidebar hidden and velocity graphs visible](docs/images/continuous-scroll.png)

## Live updates

The green dot means the viewer is watching the local folder. **Updated** shows the PC time when the viewer last reloaded the page. It cannot confirm whether the iPad has finished saving or uploading. The viewer groups Windows notifications over 400 ms and checks file metadata every four seconds in case an event was missed.

During a partial save, **Retrying…** means the viewer is keeping the last readable page on screen and will check again automatically. Manual zoom and scroll position are preserved for same-size pages. **Fit ink** adjusts to include new writing.

If your latest writing has not appeared, check whether the notebook has updated in iCloud Drive in File Explorer. **F5** rereads the local copy. You can skip unreadable pages with **Page Down**.

| Shortcut | Action |
| --- | --- |
| Ctrl+Shift+O / Ctrl+O | Open folder / file |
| Ctrl+F / Ctrl+B | Search / toggle sidebar |
| Page Up / Page Down | Previous / next page |
| Ctrl+wheel or Ctrl+plus/minus | Zoom |
| Ctrl+I / Ctrl+0 / Ctrl+1 | Fit handwriting / fit page / actual size |

## Compatibility

Verified with a CollaNote 5.1.4 format 3 notebook containing `basenote.cdat` and numeric `.cpage` files. The reader decodes the observed `_dkDrawing` blocks and uses a constant width per stroke. It approximates pen styles. Other versions and drawing encodings may display incomplete or blank pages.

The viewer supports white paper and approximates the `Gray Squarecross S` grid. Other templates, PDF backgrounds, attachments, typed text, audio and legacy PencilKit drawings are unsupported. For a faithful copy of a mixed-content note, export it as a PDF in CollaNote. Individual JSON components are limited to 64 MiB.

## App updates

The viewer checks for new stable releases on launch and once per day. Use **Check for updates** in the sidebar for a manual check. It fetches release information from GitHub without sending note files or names. A verified update is stored under `%LOCALAPPDATA%\CollaNoteViewer\Updates` and starts automatically next time you open the viewer. It then replaces the installed copy. If a download fails, the current version remains available.

Updates come from [this repository’s GitHub Releases](https://github.com/FranciscoPorto-dev/collanote-viewer/releases). The app verifies the executable against a detached RSA signature and checks its assembly version. This is separate from Windows Authenticode signing.

## Build and test

On 64-bit Windows with .NET Framework 4.8, run these commands from the project root in Windows PowerShell. No package restore or Visual Studio installation is required.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
.\build\CollaNoteViewer.exe
```

The executable includes the UI and icon. Running a build with a higher version than your installed copy installs it, as a download would. Tests generate temporary notebooks and exercise the reader, WPF controls, updates and installation in temporary locations. Optionally add `-Sample "C:\path\to\example.cnote"` to test a handwritten note and save a local screenshot in `build\preview.png`. The build directory is ignored by Git.

## Contributing

Issues and pull requests are welcome. For rendering bugs, include the CollaNote version and a description of what you expected to see. Use a new notebook with sample handwriting if you need to share a reproduction. Keep personal notes and identifying metadata out of public issues.

## Prepare a release

1. Increment both versions in `src/AssemblyInfo.cs`. Use a zero fourth component and a unique three-part release version.
2. On the signing account, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\release.ps1`. It builds, tests and signs the exact executable in `build`.
3. Publish only `build/CollaNoteViewer.exe` and `build/update.json` together as assets of the corresponding latest stable GitHub release. Rebuilding the executable invalidates its matching signature.

The private signing key is stored in the Windows user key container `CollaNoteViewer.UpdateSigning.v1`. Keep a secure backup before distributing builds. Only the public key belongs in the project. Each shipped viewer trusts its embedded public key. Changing it requires a migration for existing installations.

## License

[MIT](LICENSE). This is an independent viewer and is unaffiliated with CollaNote.
