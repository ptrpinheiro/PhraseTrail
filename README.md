# PhraseExpress to Espanso

Export a selected PhraseExpress library or folder on Windows. You get a readable JSON archive of the editor contents, an Espanso YAML file, and a list of phrases that need attention. The exporter uses the open PhraseExpress editor to read each definition, including its macro source. No paid export feature, Word installation, Python installation, or internet connection is required.

## Export your library

1. Double-click **Exporter.cmd**. It opens the installed PhraseExpress editor if needed, then shows the export window. **Export.cmd** opens the same window.
2. Choose a source from **PhraseExpress library**. Expand a folder to see its phrases and subfolders as they load. Click a phrase name to see a short plain-text preview when the editor provides one.
3. Everything is checked initially. Clear a phrase to omit just that entry, or clear a folder to omit its entire branch. To export only a few phrases, clear the library box first, then check the individual entries you want.
4. Choose **Project exports folder**, **Custom export folder**, or **Install matches in Espanso**. Check the displayed destination and click **Export**. Leave the PhraseExpress selection and clipboard free while the exporter reads the library.
5. When capture finishes, open the path beside **Output** in the console. The archive contains the selected phrases, the YAML contains the converted matches, and `review.txt` records exclusions. Resuming an interrupted capture retains the folder and phrase selections.

| Output | Contents |
| --- | --- |
| `match/PhraseExpress/…/phrases.yml` | Searchable Espanso matches organized by their original folders. Clearing **Keep PhraseExpress folder structure** writes one `match/phraseexpress.yml` file. |
| `library.json` | UTF-8 archive with folder paths, descriptions, visible autotexts, other visible trigger types, and the text and macro syntax obtained from each readable editor. |
| `assets/*.rtf` | The formatted version when the editor supplies RTF. Each corresponding JSON entry names its file. |
| `review.txt` | Entries needing manual conversion, duplicate findings, and skipped tree rows. Entry numbers refer to the JSON archive, starting at 1. |
| `optional/phraseexpress-file-paths.yml` | Searchable file paths for standalone, literal PhraseExpress file-opening actions, when present. Selecting one inserts the stored path as text. |

The capture temporarily uses the Windows clipboard. It restores the previous clipboard formats when it still owns the last change. A clipboard manager or Windows clipboard history can retain its own copies. Use **Ctrl+C** in the export console to cancel. Cancellation discards the partial run. If communication with the editor fails after some entries have been read, an explicitly named `.incomplete-` directory keeps the recovered JSON and RTF. Only a finished capture produces an importable YAML file.

The duplicate check groups matching nonblank body text across folders and lists abbreviations shared by multiple entries. Body comparison treats Windows and Unix line endings alike and compares the captured text and macro source.

To filter the generated YAML, tick **Skip duplicate matches** before clicking **Export**, or pass `--skip-duplicates` with `capture`, `resume`, or `convert`. The exporter keeps the first match when the source text, converted content, and recorded triggers all agree, even across folders and labels. `review.txt` lists the skipped entry numbers alongside the entries kept. The JSON archive and RTF backups retain the original entries.

To resume an interrupted export, leave the same library open and select the **last phrase** in the checkpoint's `phrases` list. From PowerShell, run the following with the actual checkpoint path and a new output directory. The exporter verifies the tree, the checkpoint position and the selected phrase's exact text and triggers before continuing. The completed directory includes the recovered assets. A brief press of Shift, Ctrl or Alt pauses navigation until you release it.

```powershell
.\Export.cmd resume ".\exports\YOUR-CHECKPOINT\incomplete-library.json" --out ".\exports\resumed"
```

## Import into Espanso

Install Espanso on the destination computer if needed. [Windows installation](https://espanso.org/docs/install/win/).

For direct export, choose **Install matches in Espanso** under **Destination**. The suggested match folder is under `ESPANSO_CONFIG_DIR` if set, or under `%APPDATA%\espanso`. If you use a different configuration, run `espanso path` and select the **match** folder inside its **Config** directory.

Direct export installs the converted YAML under **match/PhraseExpress**. If that folder or an earlier **match/phraseexpress.yml** already exists, move the old import outside **match** before running a new direct export. This keeps one copy active. The optional file-path YAML remains in the export directory for manual import.

The same options work with `capture`, `resume` and `convert`. These PowerShell examples save a new archive at a chosen path, publish a capture using the default match folder, and publish from an existing archive to a portable match folder, respectively.

```powershell
.\Export.cmd capture --out "D:\Phrase backups\My export"
.\Export.cmd capture --espanso --folders
.\Export.cmd convert ".\exports\YOUR-EXPORT\library.json" --espanso-match "D:\Espanso\match" --folders
```

To import manually instead, follow these steps.

1. Run `espanso path` to locate the **Config** directory. A standard Windows installation uses `%APPDATA%\espanso`.
2. Open the export's **match** folder. Copy its **PhraseExpress** directory and all its subfolders into the **match** folder under that Config directory. For a flat export, copy **phraseexpress.yml** instead. Move any earlier import outside the active match folder to keep a backup.
3. Open a text editor and press **Alt+Space** to open Espanso search. Enter a description, a folder name, or an original abbreviation. Choose a match to insert it. A converted form prompts for its fields.

The default export uses search so you can try the library before enabling automatic expansions. To enable the original typed abbreviations, regenerate the YAML from an archive. In PowerShell, from this project directory, substitute your export's directory name for `YOUR-EXPORT`.

```powershell
.\Export.cmd convert ".\exports\YOUR-EXPORT\library.json" --autotext --out ".\exports\with-shortcuts"
```

Copy the regenerated YAML into Espanso in place of the search-only version. The option enables the recorded abbreviations as global Espanso triggers. Review short or common abbreviations first. PhraseExpress program restrictions, disabled states, case and delimiter settings, and hotkeys need individual configuration in Espanso. Keep the original JSON archive and its assets together when you move or back them up.

If you want to paste file paths from your old shortcuts, also copy `optional/phraseexpress-file-paths.yml` into Espanso's `match` folder. Search for the phrase label or filename. The original file-opening actions are documented in the review report. External files stay at their original locations.

See [Espanso configuration directories](https://espanso.org/docs/configuration/basics/), [search and shortcuts](https://espanso.org/docs/get-started/), and [forms](https://espanso.org/docs/matches/forms/).

### Keep the PhraseExpress folder tree

To turn an existing archive into a browsable topic library, run this from the exporter directory. Add `--autotext` if you also want the recorded typed shortcuts.

```powershell
.\Export.cmd convert ".\exports\Phrases\library.json" --folders --out ".\exports\my-topic-library"
```

Copy the resulting **match/PhraseExpress** directory, including its subfolders, into Espanso's **match** directory. Keep one version of the library active. If the earlier single-file export is already installed, move its `phraseexpress.yml` outside the active match directory first so the same search results appear only once.

In File Explorer or an editor, expand the topic folders and open **phrases.yml**. A phrase's **label** is its original Description. Its text or HTML and any form or date definitions are in the same entry. Original folder names also work as search terms. Folders containing entries that need manual conversion have a **reference.json** with the original descriptions, text and macro source. An RTF path in that JSON is relative to the original archive containing `library.json`. Espanso ignores the JSON files. The hierarchy covers the folders represented by archived phrases and their parents. Windows-incompatible names are adapted on disk.

Espanso automatically loads the nested YAML files. Use Espanso's **Alt+Space** shortcut to search and expand matches, or use the **PhraseTrail** below to browse the folder tree and copy or paste a match. [Organizing matches](https://espanso.org/docs/matches/organizing-matches/) · [Tray and search](https://espanso.org/docs/get-started/#search-bar).

## PhraseTrail for Espanso

1. Double-click **Tray.cmd**. Find **PhraseTrail** in the Windows notification area, including under the hidden-icons arrow. Hover over the icon to see the version and build date. The first source build downloads YamlDotNet. Subsequent launches use the built files in `build\PhraseTrail`. [YamlDotNet on NuGet](https://www.nuget.org/packages/YamlDotNet/18.1.0).
2. Click where you want the phrase. By default, left-click the tray icon to open the phrases menu, right-click to open the PhraseTrail window, or press **Ctrl+Alt+Space** to open the window from the keyboard. Click a row to select it. Double-click a folder to open it. Click any ancestor in the folder path to jump there. **Up** (Alt+Up) goes to the parent. **Back** (Alt+Left) restores your previous folder or Pinned view, search, selection, and scroll position. Click a phrase to preview it and choose **Paste**, **Copy**, or **Edit text…**. Press **Enter** to open the selected folder or paste the selected phrase, or press **Ctrl+Enter** to copy a phrase. The picker returns to your previous location when you reopen it. Search and Pinned show the shortest folder path that distinguishes each location. Right-click a phrase in either the picker or the tray menu and choose **Open containing folder** to browse its folder with the phrase selected.
3. The search box looks through the current folder and all its subfolders by label, trigger, keyword, text, or filename. Right-click a tray folder and choose **Open in picker** to start typing a search within that folder and its descendants. In the picker, the same action is **Search this folder**. Choose **Library** to search the entire collection. Paste also leaves the phrase on the clipboard. If Windows cannot return to the original field, the picker copies the phrase so you can paste it yourself.

Open the phrases menu and choose **Settings…** to manage startup, change the picker shortcut, or swap the tray icon's left- and right-click actions. To swap them, select **Open the phrases menu with right-click**.

- **Start PhraseTrail when I sign in to Windows** starts the picker in the notification area for your Windows account. Clear the checkbox to turn this off. If startup is blocked, check **Windows Settings > Apps > Startup**. If you move PhraseTrail, open it from its new location and turn the option off and back on. [Microsoft startup settings](https://support.microsoft.com/en-us/windows/experience/startup-boot/configure-startup-applications-in-windows)
- **Keyboard shortcut** lets you select Ctrl, Alt or Shift and a key, then choose **Apply shortcut**. The change takes effect immediately and is saved for future launches. If Windows rejects the combination, the current shortcut stays active. Choose **Use default** and then **Apply shortcut** to return to **Ctrl+Alt+Space**.

To keep the icon visible, open the hidden-icons arrow by the clock and drag **PhraseTrail** out next to the clock. You can also enable it under **Taskbar settings > Other system tray icons** in Windows 11 or **Taskbar settings > Notification area > Select which icons appear on the taskbar** in Windows 10. Open **Help…** from the PhraseTrail tray menu to see these instructions and the active shortcut. [Microsoft taskbar settings](https://support.microsoft.com/en-us/windows/experience/personalization/customize-the-taskbar-in-windows)

Right-click a phrase in either view for **Paste at cursor**, **Copy to clipboard**, or **Edit text…**. Right-click a phrase or folder in either view and choose **Pin** or **Unpin**. Pinned phrases and folders appear directly at the top of the tray menu. Pins with matching names include their folder so you can tell them apart. Press Esc in an item’s action menu to return to the same row. Pin, Unpin, and Color also return you to that location. Open **Pinned** in the picker to change their order.

To reorder a folder or the **Pinned** list, clear the picker search, select a row, then click **Move up** or **Move down** below the list. You can also drag a row, use its right-click **Move** commands, or press **Ctrl+Up** or **Ctrl+Down** while the list has focus. The tray menu follows the saved order. To divide a list into groups, select a phrase or folder and click **Add separator**. You can move the separator like any row or select it and click **Remove separator**. In the tray menu, right-click an entry to add or remove a separator below it.

In the main PhraseTrail window, right-click a phrase or folder and choose **Rename…**, or select it and press **F2**. A phrase rename updates its YAML label. A folder backed by a Windows directory or a top-level YAML file is renamed on disk. A group created from comments in a flat export gets a display name in the main window.

Choose **Open in File Explorer** to select a phrase’s source YAML or open a Windows folder. A group defined in a flat export selects its source YAML when the group comes from one file. For a group that spans files, Explorer opens the match folder.

Large folders in the cascading phrases menu have alphabetical ranges. Right-click a phrase or press **Shift+F10** for **Copy to clipboard**, **Color**, and **Open YAML in editor**.

Espanso stores phrases in YAML. The helper reads those same files when it points to Espanso’s `match` folder. By default it uses `%APPDATA%\espanso\match` or the `match` folder under `ESPANSO_CONFIG_DIR` when set. **Match folder** can also point to a portable config or an export, such as `exports\Phrases-by-folder\match`. The helper keeps an in-memory copy and refreshes it when files change. **Reload** or **F5** refreshes it manually. Use **Exit** from the tray menu to close the helper. [Espanso configuration](https://espanso.org/docs/configuration/basics/).

Folders come from the YAML directory tree or the folder comments in a flat PhraseExpress export. Other top-level YAML files get a menu named after the file.

Right-click a folder and choose **Color** to set its dot and the default color of its phrases and subfolders. A subfolder can choose its own color or return to **Use parent color**. At the top level, **Use automatic color** restores the original folder color.

A phrase’s own color takes precedence over the folder. On the phrase’s **Color** submenu, **Use folder color** restores inheritance. If the phrase has a `# picker-color: purple` comment, **Use YAML color** restores that setting. Checkmarks show the current selections. The helper remembers your menu choices in your Windows profile and leaves the Espanso YAML untouched.

In the cascading menu, hover over a phrase or highlight it with the arrow keys. After 400 ms, its preview opens next to the selected phrase's menu and stays open while the pointer is inside the preview. Scroll with the mouse wheel over the preview or use **Page Up** and **Page Down**. **Preview size…** sets the minimum window height (default 10 lines) and maximum text to show (default 500 lines). Each accepts 1 to 500 lines. The preview fits within the available screen space. Both pickers display HTML as text and show template placeholders before expansion. Paste and Copy use the full phrase.

Click inside the phrase preview in the PhraseTrail window or the cascading menu to open an editable working copy of the full phrase. Select the portion you want and press **Ctrl+C** or choose **Copy selection**. You can also open the working copy with **Edit text…** or **Edit or copy text…**. For text replacements, choose **Save** or press **Ctrl+S** to update the selected phrase in its source YAML. Closing a modified working copy or exiting the tray offers **Save**, **Discard**, and **Keep editing** for editable phrases. A canceled exit keeps the working copies open. Saving preserves the pin, color, and position of each duplicate-label phrase. If another edit changed the file, reopen the phrase before saving. Use **Open source YAML** for HTML, forms, and other match types.

**Open YAML in editor** opens the file that defines the phrase with your Windows file association for YAML, with Notepad as a fallback. Save your edits in the editor and the helper will pick them up automatically.

### Edit Espanso matches

Select a phrase in the picker and click **Espanso entry…** in the bottom row. You can also right-click a phrase in the picker or tray and choose **Espanso entry…**, or open **Espanso Editor…** from the tray menu. The **Match** tab edits labels, search terms, replacement text, and single, multiple or regex triggers. Choose **Search only** to keep a labeled match available through search without a typed trigger. Use **New match** or **New file…** to add entries. **Duplicate**, **Move…**, and **Delete…** act on the selected match. Moving a match carries its pin and color to the destination.

Use the editor’s **YAML** tab to edit the whole match file, including forms, rich replacements, variables, and YAML anchors. **Save** (Ctrl+S) checks YAML syntax and stops if the file changed on disk. **Reload** (F5) reads the file again. A move changes the match’s source file, which can affect which Espanso profiles load it. Files beginning with an underscore are available in the editor and follow Espanso’s normal include and import rules. [Organize Espanso matches](https://espanso.org/docs/matches/organizing-matches/) · [Espanso include and exclude rules](https://espanso.org/docs/configuration/include-and-exclude/)

Use **Variables** to add, edit, or remove variables for the selected match or edit the global variables defined in the current file. Enter the extension’s parameters as a YAML mapping, such as `format: "%Y-%m-%d"` for a date variable. Set dependencies or parameter interpolation when needed. **Apply** stages the edit, and **Save** writes it to the match file. Update any `{{name}}` references when you rename or remove a variable. [Espanso variables](https://espanso.org/docs/matches/variables/) · [Extension parameters](https://espanso.org/docs/matches/extensions/)

Use **Forms** to edit a match’s form or a form variable, including forms from the PhraseExpress exporter. **Create form** starts a form from the text of the selected match. **Add prompt…** inserts a `[[field]]` in the layout. Choose text, multiline text, or a dropdown, and enter a default if needed. You can edit prompt text directly in the layout. **Preview…** lets you try sample values and see the resulting text. Use the **YAML** tab for list boxes, dynamic choices, and other advanced fields. [Espanso forms](https://espanso.org/docs/matches/forms/)

The picker supports plain text, HTML with a plain-text fallback, basic text and choice forms, and the date patterns generated by this exporter. A single cursor hint moves the caret back when the text after the hint fits on one line. The picker reads `.yml` and `.yaml` files in the selected folder and skips filenames beginning with `_`. For Markdown, images, scripts, other variables, match imports, or application-specific includes and exclusions, use Espanso’s own search. [Espanso matches](https://espanso.org/docs/matches/basics/) · [Espanso forms](https://espanso.org/docs/matches/forms/).

## What converts

- **Plain text** preserves Unicode, indentation and line breaks. PhraseExpress ASCII carriage-return and line-feed macros become text line breaks. YAML uses LF line endings. The JSON keeps the clipboard text with its original line endings.
- **Basic forms** support simple PhraseExpress text inputs, multiline inputs and single-choice prompts with identical display and output values. Supported defaults are preserved. Multiple prompts become fields in one Espanso dialog. A single `{#cursor}` becomes an Espanso cursor position.
- **Numeric timestamps** with supported explicit formats become Espanso date variables. For example, a Portuguese `yyyy-mm-dd hh:nn` field becomes `%Y-%m-%d %H:%M`. Date arithmetic, localized month names and unspecified formats need review.
- **Formatted text** normally becomes plain text, with the original formatting available in the RTF asset. For static phrases containing ordinary web hyperlinks, the converter reads the saved RTF with Windows' document reader and emits an Espanso HTML match when the complete visible text, link labels and destinations agree. Pictures, tables, other fields and links that cannot be verified go into the review report.
- **Complex macros** such as nested functions, scripts, simulated Tab/Enter navigation, required or validated prompts, and cross-phrase references go into the review report with their original source in JSON when readable. The exporter reads the definition without expanding it. Other editor types, including a Word-only body that cannot be read, are explicitly flagged. A blank capture for such an entry requires the original PhraseExpress library.
- **Scope** is the selected subtree and editor-visible language. Folder paths are represented in JSON and in Espanso search. System history and trash are skipped when identified. Access permissions, edit history, external files, and inactive language variants are outside the editor capture.

## Other commands

```powershell
.\Export.cmd inspect
.\Export.cmd capture --expect "My folder" --out ".\exports\my-folder"
.\Export.cmd capture --delay 500
.\Export.cmd build
```

`inspect` reports the selected item and the editor version. If the editor was minimized to the tray, launch PhraseExpress from Start to reopen its window and check the selection. `--expect` checks a name exposed by the editor. Some file roots show a caption only in the tree drawing. For those roots, verify the selection visually and run the ordinary capture. `--delay` sets the minimum refresh interval in milliseconds after a selection change. The default is 250. The reader also waits for the pane to settle and checks it after copying. `--out` accepts a new directory and can be combined with either Espanso option to place the export files outside the active match folder. Paths passed to the launcher are relative to this project unless absolute.

The live adapter targets the Windows PhraseExpress 18 desktop editor in its two-column layout. The offline converter reads this exporter's versioned JSON archive. You can edit a copy of the JSON and regenerate the YAML with `convert`.

## Choosing a long-term replacement

**Espanso is my recommendation for a library you want to keep editable across tools.** The YAML you copy into Espanso is its working library and can be backed up, compared in Git or edited directly. Federico Terzi released the first version in September 2019. The GPL-3.0 project has dozens of contributors, public GitHub Discussions, an issue tracker and community packages. Version 2.4.1 is the version used for the import checks here. [Project history](https://github.com/espanso/espanso/issues/255) · [Project and support channels](https://github.com/espanso/espanso) · [Package hub](https://hub.espanso.org/).

**SnipType** is a good Windows choice if you prefer to maintain snippets and rich text in a graphical editor. The MIT-licensed desktop project by `rteoo` stores its library in JSON and supports input dialogs with text, multiline, choice and date fields. Its earliest public commit is dated March 3, 2026. As of November 26, 2026, GitHub listed one contributor and version 1.6.0 had just shipped. That gives it a shorter maintenance history and more dependence on one developer. Support and releases run through its GitHub project. [SnipType features](https://github.com/rteoo/sniptype) · [Earliest commit](https://github.com/rteoo/sniptype/commit/93c5c3d505d62f08e7634e43c9498993a9a9faf6) · [Release](https://github.com/rteoo/sniptype/releases/tag/v1.6.0).

**Lintalist** is worth considering if your hardest templates need to operate other Windows applications. It supports searchable text bundles, interactive prompts, choice lists and AutoHotkey scripts. A fill-in template collects values in its own dialog. Driving several controls in another application requires a workflow that navigates those controls. [Lintalist manual and bundle format](https://lintalist.github.io/) · [Project and issue tracker](https://github.com/lintalist/lintalist).

## Verify the converter

After `Export.cmd build`, contributors with Python 3 can run the regression checks. The optional Espanso argument loads the test files with Espanso's own configuration reader. The tests use isolated temporary configuration, runtime and package directories.

```powershell
python tests/test_conversion.py --espanso "C:\path\to\espansod.exe"
```

To verify a real export, the following command compares the labels, replacement text and triggers loaded by Espanso with the JSON archive. For HTML matches, it also compares the link destinations with the original RTF. It verifies the optional file-path matches both on their own and alongside the main library, checks each referenced RTF file, and prints only counts. Supply `--autotext` when checking a typed-shortcut export and `--archive` if the JSON resides in another directory.

```powershell
python tests/verify_export.py ".\exports\YOUR-EXPORT" --espanso "C:\path\to\espansod.exe"
```

## Verify the tray picker

From PowerShell on 64-bit Windows, build the picker and run its fixture checks. You can pass the path to an exported match folder to check that it loads too. The checks report counts for exported phrases.

```powershell
.\Tray.cmd build
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$picker = 'build\PhraseTrail'
$sources = (Get-ChildItem -LiteralPath src\tray -Filter '*.cs').FullName
& $compiler /nologo /main:TrayTests /r:System.Windows.Forms.dll /r:System.Drawing.dll "/r:$picker\YamlDotNet.dll" "/out:$picker\TrayTests.exe" $sources tests\test_tray.cs
& ".\$picker\TrayTests.exe"
```

The source code is available under the [MIT license](LICENSE-MIT).
