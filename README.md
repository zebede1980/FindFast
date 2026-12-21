# FastFind

A fast, two-pane file manager for Windows with "Everything"-style instant search built in. Written in-house so it can
be used where third-party tools are not approved; it has no third-party dependencies.

A tab is a **location plus a query**:

* No location: search every indexed drive (the original FastFind view).
* A location and no query: a plain folder listing, read live from disk.
* Type in the box: the folder is filtered as you type, with the full query language.
* **Subfolders** on: the folder and everything beneath it as one flat, sortable, searchable list.

Any of these can be shown as a detailed list or as **thumbnails** (the grid button beside Subfolders, or Ctrl+Shift+2
and Ctrl+Shift+6 as in Explorer): a grid of tiles with each picture's thumbnail, or the icon of anything else. Only
the tiles on screen are made, so a folder of thousands of photos scrolls freely. Arrow keys move through the grid;
selecting, opening, dragging and the right-click menu work as in the list, and "Sort by" on the right-click menu of
the empty space stands in for the column headings. Each tab remembers which view it is in.

## What it does

### File manager

* **Two panes side by side** (Ctrl+\ for one or two), each with its own **tabs**, address bar, history and filter box.
  Tab moves between panes; drag the gap between them to resize, double-click it to equalise. **Open in other pane**
  (right-click, or Shift+Enter) shows a folder on the opposite side, bringing up the second pane if only one is showing.
  **Drag a tab** along its strip to reorder it, or onto the other pane to move it there (or right-click it and choose
  Move to other pane). With one pane showing, drag a tab down off the strip and let go to open it in a second pane.
  **Lock a tab** (padlock button or Ctrl+Shift+L) and a single click on a folder (or Enter) shows it in the other pane
  instead, so you can work through a folder's contents one by one without losing your place.
* **A glass window**: the desktop shows through, blurred, behind panes of tinted glass, in dark or light to match
  Windows (or whichever you pick in Settings). Pools of coloured light glow behind the panes, in your Windows accent
  colour and three companions worked out from it. With two panes showing, the edge of the one you are working in
  lights up in the accent colour. The title bar holds the **jump box** (Ctrl+P) and the buttons for the sidebar, the
  second pane, the preview pane, settings and help. The disk usage and duplicate files windows have the same look,
  and right-click menus are glass as well, blurring whatever is behind them. This needs Windows 11 22H2 or later; on
  older Windows, or with a high-contrast theme, windows are drawn plainly and keep the ordinary title bar.
* **Address bar** with clickable breadcrumbs; Ctrl+L to type a path (`%TEMP%` and `~` work).
  **Back / forward / up** with Alt+arrows, Backspace or the extra mouse buttons.
* **Copy and move** with the same engine, progress and conflict dialogs as Explorer: F5 / F6 to the other pane,
  Ctrl+C / X / V (works with Explorer and other programs), drag and drop between panes, onto folders, onto the
  sidebar, and to or from other programs. Dropping moves within a drive and copies between drives; Ctrl copies, Shift moves.
* **Delete** to the Recycle Bin (Del) or permanently (Shift+Del); **rename** (F2) and **bulk rename** (Ctrl+F2);
  **new folder** (Ctrl+Shift+N) and **new file** (Ctrl+N); **zip and unzip**; Properties (Alt+Enter).
* **Convert to JPG** on the right-click menu of HEIC (iPhone), HEIF, AVIF, WebP and JPEG XL pictures: a JPG copy is
  saved beside each one, keeping the date taken, camera details, location and colour profile, the right way up.
  It uses the decoders in Windows, so HEIC needs Microsoft's free HEIF Image Extensions from the Store.
* **Open in Terminal** and **Open PowerShell here** on the right-click menu of a folder, of the empty space in a
  folder, and of the sidebar. PowerShell 7 is used where it is installed.
* **The real Windows right-click menu** (Send to, 7-Zip, Git, Open with, New...) is one click away at the bottom of the
  built-in menu, or directly with Shift+right-click.
* **Folders stay up to date on their own**: each folder on show is watched, so files created or deleted by other
  programs appear and disappear without pressing refresh.
* **Your own right-click actions** (Settings > Right-click actions…): name an entry, say what it is offered for
  (extensions such as `ps1; psm1`, a kind such as `video`, `folder`, or `*`), and pick the program it starts. Arguments
  can use `{path}`, `{folder}`, `{name}`, `{basename}` and `{paths}` (everything selected, handed over in one go; leaving
  the arguments empty does the same); paths with spaces are quoted for you, and the editor shows the command it comes
  to. Without `{paths}` the program is started once per selected item. An action can be set to run as administrator.
  Entries appear under Open, only when everything selected fits; ones for `folder` also appear when you right-click
  the empty part of a folder.
* **Sidebar**: search everywhere, your usual places, **pinned folders** (click "Pin current folder", drag a folder
  onto it, or right-click any folder), and drives with free space. Drop files on a place to copy or move them there.
  A drive locked by BitLocker shows a padlock; clicking it brings up the Windows unlock prompt and opens the drive
  once it is unlocked.
* **Preview pane** (Alt+P): thumbnail (pictures, PDFs, Office documents where Windows has a handler), details, and
  the first lines of text files.
* **Session restore**: the tabs you had open come back at the next launch.
* `FastFind.exe C:\some\folder` opens that folder in the running window. Settings can add **Open in FastFind** to the
  right-click menu of folders and drives in Windows.

### Safe output and bulk rename recovery

* ZIP creation and JPG conversion use exclusive, randomly named temporary files beside the destination.
  FastFind publishes the result only after writing succeeds. It leaves existing outputs and .partial files alone.
* Bulk rename requires a clean preview. FastFind checks for conflicts before moving anything, then records the
  original, temporary and final paths and volume/file IDs under %LOCALAPPDATA%\FastFind\RenameRecovery.
  Links, duplicate file identities and items without a verifiable identity are refused.
* If a move fails, FastFind tries to undo the entire batch, including nested folders and swaps. If a name is
  occupied or an item cannot be verified, the recovery record is kept. After an interruption the next launch
  offers to restore original names. Declining leaves the record for later. Reconnect missing drives or resolve
  name conflicts before retrying. Successful batches and completed recoveries discard their records.

### Search and analysis tools

* **Command palette** (Ctrl+Shift+P) finds commands, custom actions for selected items, open tabs, saved searches,
  places and collections. Arrow keys select a match and Enter runs it. Ctrl+P still jumps to folders.
* **Quick Look** (Space in the file list or thumbnails) previews the selection. Use left/right to browse, F11 for full
  screen and Space or Esc to close. Zoom images with the wheel and drag to pan. Copy image copies the preview
  (up to 4096 pixels on the long side). Audio and video use Windows playback support. Other documents including PDFs
  use shell thumbnails where available. Text previews stop at 256 Ki characters. Tables, folders and ZIP listings
  show up to 500 rows. ZIP entries are listed without extraction. Online-only files and links are skipped.
* Click a breadcrumb arrow to list sibling folders. In thumbnail view, choose a size beside the view button or
  use Ctrl+mouse wheel (64–256 px). Sizes are remembered per tab and the last choice is the default for new tabs.
* **File integrity** creates a .ffhash manifest for a folder or compares the folder against one. Keep a trusted
  copy of the manifest separately. Relative paths let you verify a backup at a different location. The report
  shows verified, modified, added and missing files. Links and online-only entries are excluded. Right-click
  one or more files and choose **Calculate SHA-256** to copy hashes without creating a manifest.
* **Collections** are named lists of paths. Right-click items from different tabs to add them. Open the collection
  in the sidebar to locate items, copy files or paths, create a ZIP, run matching custom actions or export the list.
  Removing references leaves files on disk. Moved or disconnected items may appear as unavailable.

* Middle-click a folder in the list, thumbnail grid or sidebar to open a new tab in the opposite pane.
  FastFind shows the second pane automatically and keeps the source pane active. **Ctrl+Shift+T** restores the last
  closed tab in the active pane, including filters and sort order. Closing the final tab on the right
  returns to a single pane. **Ctrl+Shift+T** can bring that pane and tab back.
* **Smart folders** in the sidebar saves a named copy of the current tab. Open a saved search to rerun it in a
  new tab. Right-click to rename or remove it.
* **Compare panes** (Ctrl+Shift+F7) reads the folders in both panes independently of filters. Choose recursion,
  differences only, or SHA-256 verification and refresh. Matching metadata alone does not prove identical content.
  Links and online-only items are skipped. Double-click a row to locate the item. Comparison is read-only.
* **File activity** watches the current folder and subfolders while open. Filter by action or path, pause or clear.
  Only the latest 2,000 displayed events are kept. Notifications can repeat or be lost under load. Pausing stops recording.
  **Folder heatmap** ranks folders by notification count, with creation, modification, deletion and rename counts.
  The time selector uses the events still in memory, and the text filter applies to both views.
* **Search inside files** searches the active tab's scope and filters as captured when the window opened. Enter
  literal text and press Enter. The first matching line per file is highlighted. Supports common text, code, CSV,
  JSON and XML extensions with UTF-8 or BOM-marked Unicode. Skips links and online-only files. Double-click to locate.
* **Disk history** is beside Refresh in the disk usage map (Ctrl+U). Opening it saves the first folder measurement
  of the day. **What changed?** in the sidebar also records file paths, sizes and modification dates, without contents.
  Choose two recorded dates or compare a day with Current. The disk map uses its displayed measurement. Refresh the map
  to measure again. File changes use metadata, so edits preserving size and date can be missed. A unique size and date
  match between removed and added files is labelled a possible move. Access changes can look like removals.
* **Every indexed local drive is recorded once a day** while FastFind is running, including in the tray, so there is a
  "before" to compare with. It checks shortly after startup and every ten minutes, keeps the first measurement of each
  day, and takes it from the index at low priority (a second or so per drive, a few for a full C:). Folder totals are
  kept for 90 recorded days and file lists, which are much larger, for 7. Allow up to about 1 GB for two million files.
  Snapshots are compressed under %LOCALAPPDATA%\FastFind\History. Turn it off for all drives in Settings.
* **Record daily** in the history window adds a folder or network location, or changes how long a drive is kept (7–365
  recorded days; press Compare to apply). A drive's file lists never go back more than 7. Uncheck it, or use Stop
  daily history in the palette, to leave a location out without deleting existing snapshots.
* **Undo rename** in the sidebar checks identity and timestamps before reversing the latest tracked single rename.
  Up to 50 renames are remembered for the session. Bulk changes and shell transfers are excluded.

### Things the index makes possible

* **Instant search** over every file and folder on your drives: a parallel scan over an in-memory name table (the
  approach Everything uses), a few milliseconds across a million entries.
* **Folder sizes**: the Size column shows each folder's total size, and sorting by it shows where the space went.
  `foldersize:>1gb` finds large folders anywhere.
* **Disk usage map** (Ctrl+U, or right-click a folder or a drive): where the space went, in the manner of WinDirStat.
  The top half is the folder tree sorted by size, with each item's share of its folder; beside it, the file types
  taking the most room. The bottom half is a treemap: every file is a block whose area is its size, nested inside its
  folder's block and shaded so the nesting reads as depth.
  * Click a block to find that file in the tree; click it again to step out to its folder, and again to the folder
    above. Select something in the tree and the map spotlights it.
  * Double-click, or scroll the wheel, to zoom the map into a folder; Backspace, the wheel or the breadcrumb zooms
    back out. The file type list and the legend follow the folder on show.
  * Colour is the kind of file (system, archives, applications, data, images, code, documents, media), the same in
    every map; each extension has its own shade of its kind's colour. Click a kind in the legend, or a type in the
    list, to pick those files out and dim the rest.
  * Right-click for Show in FastFind, zoom, copy path, delete and properties. Deleting updates the map on the spot.
  * A whole drive takes a few seconds, because the sizes come from the index; a folder the index does not cover is
    read from disk instead. Online-only OneDrive files are listed but counted as taking no space, since they do not.
  * **Space by kind**: a bar above the map splits the folder on show into system files, archives, applications,
    data, images, code, documents and media, with the size of each beside it.
  * **Applications** (tab on the right): what each application takes, gathered from everywhere Windows scatters it
    (Program Files, your application data, ProgramData, Store packages, dot-folders in your profile) and split into
    program, data, caches and logs. Click one to light up all its folders on the map; **Clear** empties its caches.
  * **Clean up** (tab on the right): what could go, in four groups.
    * *Safe to clear*: application caches, temporary files more than two days old, crash dumps. One click and a
      confirmation; programs make these again as they need them.
    * *Can be rebuilt*: the NuGet, Gradle, Maven and Cargo stores, and `node_modules`, `bin` and `obj` folders, the
      last three only inside a git working copy (the same folder names inside a released package or an installed
      program are part of that product and are never offered). A `bin` or `obj` folder is only offered when it holds
      what a build leaves there (the project's own program or library, MSBuild's and NuGet's records), not for its
      name alone; anything you put in one by hand goes with it and is not made again.
    * *Windows looks after these*: update downloads, a previous Windows installation, system dumps, the hibernation
      file. FastFind does not delete these; it opens Disk Clean-up or gives you the command.
    * *Yours to review*: the Recycle Bin, installers and old items in Downloads, large files untouched for two
      years. These are only pointed out.
  * What a clean-up may touch is checked twice, by the analysis and again at the moment of deleting: never Windows,
    Program Files or ProgramData, never your profile, Documents, Downloads or anything above them, never through a
    link (including one put in a folder's place after measuring, in which case nothing there is touched), and only
    files that were measured and shown
    (anything that arrived, changed or was replaced since is left, as is anything in use).
    Clean-ups delete for good rather than to the Recycle Bin, and each one is written to `fastfind.log`.
* **Duplicate files** (Ctrl+Shift+D, or right-click a folder or a drive): files with identical content, grouped, with
  the group wasting the most space at the top.
  * Two files can only be the same if they are the same size, and the index already knows every size, so nearly
    everything is ruled out without touching the disk. The files left are compared by content: a sample from each end
    first, then a full SHA-256 of those that still match. Nothing is called a duplicate because of its name or date.
  * Tick the copies that can go, one at a time (Space, or the tick box) or all at once: **All but the newest**,
    **All but the oldest**, or right-click a copy for **Keep only this copy** and **Tick every copy in this folder**.
    **One copy of every file is always kept**: the last unticked copy in a group cannot be ticked.
  * **Move ticked to Recycle Bin** checks each file again first. A file that has changed since it was compared is
    left alone, and so is a whole group if the copy being kept has changed. What went is written to `fastfind.log`.
  * Left out, and counted at the bottom of the window: Windows, Program Files and ProgramData (full of identical
    files that are meant to be there), the Recycle Bin, online-only OneDrive files (comparing them would download
    them), symbolic links, and second names of the same file (hard links), which take no extra space.
  * The size box sets the smallest file compared (1 MB to begin with): large files are where the space is, and
    comparing every small file on a drive takes a long time. A folder the index does not cover is read from disk.
* **Jump to any folder** (Ctrl+P): type a few letters of a folder's name from anywhere on any indexed drive.
* **Flat view of a subtree** in milliseconds, with every filter and sort available.
* **Everything-compatible query language**: `space` = AND, `|` = OR, `!` = NOT, quotes, `*`/`?` wildcards, and
  `ext:` `size:` `foldersize:` `dm:` `dc:` `path:` `infolder:` `parent:` `folder:` `file:` `type:` `regex:` `case:`
  `wfn:` `attrib:` `empty:`. Press **F1** for the full reference and every keyboard shortcut.
* **Filter panel**: match options, type, kind (documents, images, audio, video, archives, executables, code),
  extensions, size range, modified date, hide hidden/system.
* **Match highlighting**, a **column chooser** (right-click a column header) with a remembered layout, and **export**
  of any list or selection to CSV, text or Everything's `.efu` format (Ctrl+S).
* **Network shares on a schedule** — add UNC paths in Settings. Previous results stay searchable during a rescan.
  A failed or incomplete scan retains the last successful index, flags stale results and schedules a retry after
  two minutes. Use Settings to check the detail or rebuild a selected share immediately. A configured offline share
  can use a cached index up to 30 days old. Update the installed index service to enable this behaviour.
* **Tray icon and global hotkey**: closing the window keeps FastFind in the notification area; **Ctrl+Alt+F**
  (configurable) brings up search-everywhere from any program. Ctrl+Q exits.

## How the index is hosted

The window always runs as a normal user. That matters for a file manager: files you open do not inherit administrator
rights, drag and drop with other programs works, and your mapped drives are visible.

Reading the NTFS Master File Table needs administrator rights, so that job belongs to a separate small process:

```
FastFind.exe  (normal user: UI, live folder listings, file operations)
     |  named pipe, per user:  \\.\pipe\FastFind.Index.v1.<your SID>
FastFind.Service.exe  (elevated: reads the MFT, follows the USN change journal, answers searches)
```

* **Settings > Install index service** copies `FastFind.Service.exe` (and `FastFind.Core.dll`) to
  `%ProgramFiles%\FastFind\Service\<your SID>` and registers that copy as a scheduled task that starts at sign-in with
  the highest available privileges (one administrator prompt, once). With it, NTFS volumes index in seconds and stay
  live from the change journal. Running from its own folder means the service never locks FastFind's build output,
  and only an administrator can change the program the task runs elevated.
* **After rebuilding or updating FastFind**, Settings offers **Update index service**: it stops the service, copies
  the new files over and starts it again (one administrator prompt). Until then the old service keeps running; if
  its pipe protocol no longer matches, the window falls back to its own index.
* **Without the service** FastFind builds the index inside its own process by walking folders (minutes on a large
  drive the first time; cached under `%LOCALAPPDATA%\FastFind\cache` so later launches are searchable straight away)
  and keeps it fresh with `FileSystemWatcher`. Everything still works; folder browsing never depends on the index.
* If the service stops or is removed while the window is open, the window notices and switches to its own index.
* Only names, sizes, dates and attributes cross the pipe, never file contents. The pipe accepts connections from the
  user the service was installed for (plus administrators), and only an administrator can create it, so another
  process cannot pose as the index.
* When the service is installed by the same account that uses it, it runs as that user and can reach their network
  shares. When a separate administrator account installs it, it runs as SYSTEM and indexes local volumes only.

### When .NET is updated underneath it

A Windows or Visual Studio update can install a new .NET runtime and delete the one FastFind is running on. What a
program has already loaded keeps working, but anything it has not used yet (a right-click menu, say) then fails until
the program is restarted. Both processes check for this every 30 seconds:

* The **window** asks whether to restart now. Tabs and layout are kept. If it is hidden in the tray, it asks when it
  is next shown. Say No while a copy or move is running and restart afterwards.
* The **index service** restarts itself straight away, keeping its administrator rights; the window reconnects within
  a second or so.

### Using the index from scripts and other tools

The same pipe is available to anything else. The quickest way is the CLI:

```powershell
# one path per line on standard output; status on standard error
FastFind.Cli.exe --service --max 50 "ext:cs size:>10kb dm:last30days"
```

```powershell
# the biggest things in a folder and the file types using the most space, from the index (add --walk to read the disk)
FastFind.Cli.exe --usage C:\Users --max 15
# the same, plus what each application takes and what could be removed (it only reports; it never deletes)
FastFind.Cli.exe --usage C:\ --analyse
```

From .NET, reference `FastFind.Core` and use `PipeIndexClient.TryConnect(PipeProtocol.PipeName(PipeProtocol.CurrentUserSid()))`,
then `SearchAsync(new SearchRequest { Text = "..." })` and page rows with `GetRows`. The wire format is described at
the top of `PipeProtocol.cs`.

## Build and run

Requires the .NET 10 SDK on Windows.

```powershell
dotnet build -c Release
.\src\FastFind.App\bin\Release\net10.0-windows\FastFind.exe
```

`FastFind.Service.exe` is built alongside and copied next to `FastFind.exe`; keep them together.

Diagnostics: `%LOCALAPPDATA%\FastFind\fastfind.log` (window) and `service.log` (index service).
Settings: `%LOCALAPPDATA%\FastFind\settings.json`.

### Tests

```powershell
dotnet test
```

* `FastFind.Core.Tests`: query parser and search engine, size/date parsing, live index mutation and the incremental
  name order, folder sizes, live folder listing, path handling, the MFT record parser (synthetic records), the pipe
  protocol end to end (a real named pipe with a fake index behind it), the scheduled-task definition, and the disk
  usage tree (totals, ordering, removal, file kinds, reading from the index, through the pipe and from disk), and the
  usage analysis on a made-up machine (applications gathered across folders, what is and is not offered for clean-up),
  and the duplicate finder run for real on a temporary folder (files that differ only in the middle, hard links,
  locked files, what the index and the disk offer for comparing, and the check made again before deleting).
* `FastFind.App.Tests`: tab behaviour on a real temporary folder (listing, filtering, history, subfolders, live
  refresh, folder sizes, the thumbnail view kept per tab), the tile grid's layout, arrow keys and scrolling (only the
  tiles on screen made, even with 10,000 items), zip round trip, converting pictures to JPG (details kept, no double turning,
  transparency over white), export, name validation, the disk usage map's layout and shading (every
  pixel accounted for, areas in proportion, blocks nested in their folders), the rows of its tree, thumbnail
  orientation, and clean-ups run for real against a made-up machine in a temporary folder (files in use, new files,
  files that arrived after measuring, links and protected folders are all left alone), and the ticking rules of the
  duplicates list (the last copy in a group can never be ticked).

## Project layout

| Path | Purpose |
| --- | --- |
| `src/FastFind.Core/Native`, `Mft`, `Usn` | Raw volume access, MFT reader, USN change-journal watcher |
| `src/FastFind.Core/Indexing` | In-memory volume index, directory-walk indexer, watcher, cache, volume manager |
| `src/FastFind.Core/Search` | Query model, parser, size/date parsing, parallel search engine |
| `src/FastFind.Core/Browse` | Live folder listing and path helpers |
| `src/FastFind.Core/Usage` | Disk usage: the size tree, its loaders (index or disk) and the file kinds |
| `src/FastFind.Core/Duplicates` | Duplicate files: which files are worth comparing (index or disk), the comparison, and the check before deleting |
| `src/FastFind.Core/Api` | `IIndexService`, the in-process implementation, the named-pipe server and client, the service installer |
| `src/FastFind.Service` | The elevated index host |
| `src/FastFind.App` | WPF UI (Fluent theme): panes, tabs, sidebar, preview, file operations, shell integration |
| `src/FastFind.App/Treemap` | The disk usage map: squarified layout, cushion shading, colours, and the control that shows it |
| `src/FastFind.Cli` | Console harness for timing the engine and querying the service |
| `tests/` | xUnit tests |

## Notes and limits

* FastFind browses real paths: drive letters and UNC shares. Virtual shell locations (This PC, Recycle Bin, phones,
  inside zip files) are handed to Explorer; the sidebar has links for the first two.
* Undo is limited to individual renames. Recycled items can be restored from the Recycle Bin.
* Hard links are shown once (the first Win32 name in the MFT record).
* Mapped drive letters are not visible to an elevated process, so index network locations by their UNC path.
* In directory-walk mode, changes made while nothing is running are reconciled by the background rescan at start-up.
