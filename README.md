<img src="assets/icon.svg" width="64" height="64" alt="">

# CollaNote Viewer

A read-only Windows desktop viewer for CollaNote notebooks. It draws your handwriting from the saved pen strokes, on plain paper or over an imported PDF, and updates while you write on your iPad. The app reads local files. iCloud for Windows handles downloading and syncing them.

[Download the Windows app](https://github.com/FranciscoPorto-dev/collanote-viewer/releases/latest/download/CollaNoteViewer.exe) · [Release notes](https://github.com/FranciscoPorto-dev/collanote-viewer/releases/latest) · [MIT license](LICENSE)

![CollaNote Viewer showing the Physics folder and a sample notebook with a handwritten projectile motion diagram](docs/images/notebook-library.png)

![A lecture PDF with handwritten notes over it in the dark theme, with page thumbnails on the right](docs/images/pdf-notes.png)

## What it does

- Shows handwriting over the PDF a notebook was created from.
- Browses your iCloud folders, with note previews, search, and sorting by date or name.
- Scrolls through pages continuously, with thumbnails, go to page, and a full-screen reading mode.
- Exports a notebook as a PDF, saves or copies a page as an image, and prints.
- Follows the Windows light or dark theme. The paper stays white, so ink keeps its colors.
- Reopens the last note at the page you left.

## Install

Download `CollaNoteViewer.exe` and open it once on Windows with .NET Framework 4.8. It installs itself for your Windows account without administrator rights, then opens. After that, search for **CollaNote Viewer** in Start. You can delete the downloaded file.

The app is copied to `%LOCALAPPDATA%\CollaNoteViewer`. To remove it, close the viewer and uninstall **CollaNote Viewer** from **Settings > Apps > Installed apps**. Your notes are not touched.

Preferences and the last page of each recent note are kept in `settings.json` in that folder. They stay on your PC, and uninstalling removes them.

Windows may warn about an unknown publisher because the executable has no Authenticode certificate. Only continue if you downloaded it from this repository. You can compare its SHA-256 with the one in the release notes.

## Open a notebook

The first time, the viewer looks in `%USERPROFILE%\iCloudDrive\iCloud~CollaNote\All Notes` and opens the most recently modified notebook it finds. After that, it returns to the folder, note and page you left.

- **Open folder** selects a library or a single `.cnote` folder. When the library has subfolders, the sidebar shows a **Folders** section.
- Select a folder to list its notebooks, including those in subfolders. Use the arrow beside a folder to expand it. Select a note below to open it. Empty folders stay visible with a count of zero.
- Search filters notebook names within the selected folder. Choose **All notes** to search the entire library. Click **Recent** or **Name** to change the order.
- **Open file** selects a `.cpage`, a notebook's `basenote.cdat` or `manifest.cnm`, or a ZIP containing one notebook. You can also drag a notebook onto the window or pass its path on the command line.
- **Fit page** opens the whole sheet at its saved proportions. **Fit ink** zooms to the handwriting. Use the width button to fill the window horizontally. Drag the paper to pan.
- Scroll vertically with the mouse wheel, trackpad or a drag to move between sheets. Click a thumbnail to jump to its page, or click the page number to type one.
- Leave the notebook open while writing on your iPad. The viewer refreshes visible pages when iCloud for Windows delivers changes. New pages appear in the same scrolling view.

Press **F11** for reading mode, which fills the screen with the page. **Ctrl+B** hides only the sidebar, and **Ctrl+T** hides the thumbnails.

![The same sample notebook scrolled between two pages with the sidebar hidden and velocity graphs visible](docs/images/continuous-scroll.png)

## Export, copy and print

Use the share button to export the notebook as a PDF, save the current page as an image, copy it or print. Exported handwriting stays sharp at any zoom. PDF pages behind it are saved as high-resolution images, so their text can't be selected in the copy.

Exporting writes only to the file you choose. If a page can't be read or you cancel, an existing file with that name stays as it was.

## Live updates

The green dot means the viewer is watching the local folder. **Updated** shows the PC time when the viewer last reloaded the page. It cannot confirm whether the iPad has finished saving or uploading. The viewer groups Windows notifications over 400 ms and checks file metadata every four seconds in case an event was missed.

During a partial save, **Retrying…** means the viewer is keeping the last readable page on screen and will check again automatically. Manual zoom and scroll position are preserved for same-size pages. **Fit ink** adjusts to include new writing.

If your latest writing has not appeared, check whether the notebook has updated in iCloud Drive in File Explorer. **F5** rereads the local copy. You can skip unreadable pages with **Page Down**.

| Shortcut | Action |
| --- | --- |
| Ctrl+Shift+O / Ctrl+O | Open folder / file |
| Ctrl+F | Search notes |
| Ctrl+B / Ctrl+T | Show or hide notes / page thumbnails |
| Page Up / Page Down | Previous / next page |
| Home / End / Ctrl+G | First page / last page / go to page |
| Ctrl+wheel or Ctrl+plus/minus | Zoom |
| Ctrl+0 / Ctrl+1 / Ctrl+2 / Ctrl+I | Fit page / actual size / fit width / fit handwriting |
| F11 | Reading mode |
| Ctrl+E / Ctrl+Shift+E | Export as PDF / save page as image |
| Ctrl+C / Ctrl+P | Copy page / print |
| F5 / F1 | Refresh / show shortcuts |

## Compatibility

Verified with CollaNote 5.1.4 format 3 notebooks containing `basenote.cdat` and numeric `.cpage` files, including one created from a PDF. The reader decodes the observed `_dkDrawing` blocks and uses the width saved with each point. It approximates pen styles. Other versions and drawing encodings may display incomplete or blank pages.

The viewer supports white paper and approximates the `Gray Squarecross S` grid. PDF pages need Windows 10 or later. Other templates, images, typed text, audio and legacy PencilKit drawings are unsupported, and the viewer warns about attachments it can't show. For a faithful copy of a mixed-content note, export it as a PDF in CollaNote. Individual JSON components are limited to 64 MiB and PDFs to 256 MiB.

## App updates

The viewer checks for new stable releases on launch and once per day. Use **Check for updates** in the sidebar for a manual check. It fetches release information from GitHub without sending note files or names. A verified update is stored under `%LOCALAPPDATA%\CollaNoteViewer\Updates` and starts automatically next time you open the viewer. It then replaces the installed copy. If a download fails, the current version remains available.

Updates come from [this repository’s GitHub Releases](https://github.com/FranciscoPorto-dev/collanote-viewer/releases). The app verifies the executable against a detached RSA signature and checks its assembly version. This is separate from Windows Authenticode signing.

## Build and test

On 64-bit Windows 10 or later with .NET Framework 4.8, run these commands from the project root in Windows PowerShell. No package restore or Visual Studio installation is required.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
.\build\CollaNoteViewer.exe
```

The executable includes the UI and icon. Running a build with a higher version than your installed copy installs it, as a download would. Tests generate temporary notebooks and exercise the reader, PDF pages, export, WPF controls, updates and installation in temporary locations. The groups run side by side and finish in a few seconds. Optionally add `-Sample "C:\path\to\example.cnote"` to test a handwritten note and save a local screenshot in `build\preview.png`. The build directory is ignored by Git.

## Contributing

Issues and pull requests are welcome. For rendering bugs, include the CollaNote version and a description of what you expected to see. Use a new notebook with sample handwriting if you need to share a reproduction. Keep personal notes and identifying metadata out of public issues.

## Prepare a release

1. Increment both versions in `src/AssemblyInfo.cs`. Use a zero fourth component and a unique three-part release version.
2. On the signing account, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\release.ps1`. It builds, tests and signs the exact executable in `build`.
3. Publish only `build/CollaNoteViewer.exe` and `build/update.json` together as assets of the corresponding latest stable GitHub release. Rebuilding the executable invalidates its matching signature.

The private signing key is stored in the Windows user key container `CollaNoteViewer.UpdateSigning.v1`. Keep a secure backup before distributing builds. Only the public key belongs in the project. Each shipped viewer trusts its embedded public key. Changing it requires a migration for existing installations.

## License

[MIT](LICENSE). This is an independent viewer and is unaffiliated with CollaNote.
