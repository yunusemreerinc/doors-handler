# doors-handler

<img src="src/DoorsHandler.Desktop/Assets/AppIcon-256.png" alt="DOORS Handler icon" width="96" />

A Windows desktop app (WPF, .NET 8) that connects to the IBM DOORS (Classic, 9.x) client and **lists the modules** in its database.

## Features

- Connects to the DOORS client running on the same machine through COM, and shows the user, database and DOORS version.
- Lists **formal, link and descriptive** modules, starting from a chosen folder or project (or `/` for the whole database), optionally including subfolders.
- Filter by type (all modules / formal / link / descriptive / folders) and search by name, path, description or unique ID as you type.
- Double-click a folder or project to open it, or a module to copy its full path; `↑` goes up one folder.
- **Export the contents of selected modules** as one **JSON** file, **Excel** workbook or **HTML** report: select one or more formal modules with Ctrl/Shift; each module is opened read-only in DOORS and all its objects (heading, text, level, parent, created/modified info and user-defined attributes) are exported, optionally with their figures. See below.
- **Quality check**: checks every object of the selected modules against quality rules (missing content, vague wording such as *TBD* or *should*, several requirements in one object, or your own rules from a rules file) and lists the findings, which you can save as Excel or CSV. See below.
- **Traceability**: reads the links of the selected modules and shows which requirements are covered (for example derived from a system requirement, or verified by a test case), with the coverage per module; the report can be saved as Excel or CSV. Module exports can include each object's links too. See below.
- **Compare baselines**: shows what changed in a formal module between a baseline and the current version or another baseline (added, deleted and modified objects, with old and new values), and optionally which linked objects may need review. See below.
- **Diagnostics**: checks the DOORS installation and tries each DOORS operation once (read-only), showing what works on your DOORS version, with a report to send to your support team. See below.
- **Update from Excel**: writes headings, texts and attribute values you edited in an Excel export back to DOORS. You see and confirm every change first, and writing stays locked until a built-in write test has passed on your DOORS. This is the only feature that changes DOORS data. See below.
- Export the visible list as CSV (UTF-8 with BOM so Excel shows non-ASCII characters correctly; the column separator follows the Windows list separator, so Excel splits the columns).
- Folders you have no access to don't stop the scan; they are reported as warnings.
- If connecting or listing fails, an error banner explains **what happened**, **why** and **what to do**, with *Retry*, *Copy details* (to send to your support team) and technical details (HRESULT, privileges, architecture).
- If DOORS isn't running, **Connect** starts it and waits until it has finished starting and you have logged in (the status bar says *Waiting for DOORS to finish starting… Log in to DOORS to continue.*). If DOORS isn't ready within five minutes (for example because its login window is hidden), the connection times out; you can also click *Cancel* while it waits.
- On some DOORS installations, starting DOORS this way reports a failure while the login window is still open. DOORS Handler then doesn't show an error but waits for that DOORS (*DOORS is starting. Log in to DOORS; DOORS Handler connects as soon as DOORS is ready.*), without ever starting a second DOORS: it only attaches to a DOORS that is already running, and asks Windows for DOORS the normal way once more only when exactly one DOORS is running and has shown its main window for 3 seconds (i.e. you have logged in). If that still opens a second DOORS, it stops and tells you (*Second DOORS started*). If no DOORS process appears within 15 seconds, the original start error is shown.
- **Light / dark theme**: choose *Light* or *Dark* from the *Theme* list at the top right; the window title bar follows the theme too. The app starts in the dark theme until you choose otherwise. Your choice is saved in `%LOCALAPPDATA%\DoorsHandler\settings.json`.
- **Demo mode**: try the app with sample data on a machine without DOORS.

## Requirements

- Windows 10/11
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (the .NET 8 SDK for development)
- For development in Visual Studio: **Visual Studio 2022 version 17.8 or later** with the *.NET desktop development* workload. Visual Studio 2019 cannot build .NET 8 projects (error `NETSDK1045`).
- A licensed **IBM DOORS 9.x client** installed on the same machine (not needed for demo mode)

## Running

```bash
dotnet run --project src/DoorsHandler.Desktop
```

With demo data:

```bash
dotnet run --project src/DoorsHandler.Desktop -- --demo
```

To build a folder you can distribute:

```bash
dotnet publish src/DoorsHandler.Desktop -c Release -r win-x64 --self-contained false -o publish
```

Tests (run on Windows, Linux or macOS):

```bash
dotnet test
```

In Visual Studio, open `DoorsHandler.sln` and set **DoorsHandler.Desktop** as the startup project.

## Usage

1. With *IBM DOORS (local client)* selected under **Connection**, click **Connect**.
   If DOORS isn't running, Windows starts it and DOORS shows its own login window; the app connects once you have logged in.
2. Enter the folder or project to start from in **Root folder** (e.g. `/Vehicle Project/Requirements`, or `/` for the whole database) and click **List modules** or press Enter. Nothing is listed until you do. The root folder of your last successful listing is filled in the next time you start the app.
3. To list somewhere else, change the path and list again, or double-click a folder in the list.
4. Scanning the whole tree of a large database can take a while; untick *Include subfolders* to list only the contents of that folder.
5. Select formal modules in the list (Ctrl/Shift for several) and use the **Selected modules** bar below the search box: export them, check their quality or traceability, or compare a module's baselines. The same actions are in the right-click menu.

## Module export (JSON, Excel, HTML)

1. Select one or more **formal** modules in the list (Ctrl for individual rows, Shift for a range, Ctrl+A for all).
2. Leave **Include figures** ticked to also save the modules' figures (see *Figures* below), or untick it for text only. The choice is remembered.
3. Click **Export module…** (also in the right-click menu), choose the file type (*JSON file*, *Excel workbook* or *HTML report*) and a file name. The type you chose is offered first next time.
4. Modules are read one by one; the status bar shows which module is being read, and *Cancel* stops the export (no file is written if you cancel).

The formats:

| Format | Contents | Use it for |
| --- | --- | --- |
| JSON (`.json`) | Every module with all objects and attributes, exactly as read (format below) | Other programs and scripts |
| Excel (`.xlsx`) | A *Modules* sheet (one row per module, with its status), then one sheet per module: one row per object, the system attributes first, then the module's own attributes, and a *Figures* column with the figure files. Header rows are frozen and have filters | Reviewing, sorting and filtering in Excel |
| HTML (`.html`) | One page: a contents list, then each module as a document (headings and text indented by level, attributes under each object, figures shown inline). Follows the light/dark setting of the browser and prints one module per page | Reading, sharing and printing |

Excel keeps at most 32,767 characters per cell and 1,048,576 rows per sheet. Longer values are shortened (marked *…[shortened]*) and listed under warnings; use JSON when you need them complete. The HTML report runs no scripts and loads nothing from the internet.

Behaviour:

- Modules are opened **read-only and hidden** in DOORS and closed when reading is done. A module you already have open is left alone and stays open.
- View filters are ignored; **all objects** except soft-deleted ones are written in document order.
- Link and descriptive modules are skipped (they have no object content); the status bar says how many items were skipped.
- A module that can't be opened (deleted, no permission, locked) doesn't stop the export: the JSON gets an `error` field for that module, and it is listed under warnings. If no module can be read, no file is written and the error banner explains why.
- If the connection to DOORS is lost, the export stops and no file is written.

File format (UTF-8, non-ASCII characters written as-is):

```json
{
  "formatVersion": 1,
  "exportedAt": "2026-11-12T22:40:00+03:00",
  "database": "ProdDB",
  "exportedBy": "jdoe",
  "doorsVersion": "9.7.2.3",
  "figuresFolder": "export_figures",
  "modules": [
    {
      "name": "Software Requirements",
      "fullName": "/Vehicle Project/01 Requirements/Software Requirements",
      "uniqueId": "00001a2b",
      "description": "SRS",
      "attributeDefinitions": [ { "name": "Priority", "type": "Priority" } ],
      "objectCount": 2,
      "objects": [
        {
          "absoluteNumber": 1, "identifier": "SRS-1", "level": 1,
          "heading": "1 Introduction", "text": "",
          "createdBy": "jdoe", "createdOn": "01.10.2026",
          "lastModifiedBy": "jdoe", "lastModifiedOn": "05.11.2026",
          "attributes": { "Priority": "" }
        },
        {
          "absoluteNumber": 2, "identifier": "SRS-2", "level": 2, "parentAbsoluteNumber": 1,
          "heading": "", "text": "The system shall be ready within 2 seconds of start-up.",
          "createdBy": "jdoe", "createdOn": "01.10.2026",
          "lastModifiedBy": "amy", "lastModifiedOn": "07.11.2026",
          "attributes": { "Priority": "High" },
          "figures": [
            { "kind": "ole", "index": 1, "file": "export_figures/Software Requirements/2_1.png" }
          ]
        }
      ]
    },
    { "name": "Deleted", "fullName": "/Vehicle Project/Deleted", "uniqueId": "…", "error": "Module '/Vehicle Project/Deleted' could not be opened …" }
  ]
}
```

- `level` and `parentAbsoluteNumber` let you rebuild the module tree (top-level objects have no `parentAbsoluteNumber`).
- `attributes` holds the module's **user-defined** object attributes under their DOORS names; system attributes appear only as the fields above.
- `text` is plain text (rich-text formatting is not included; embedded pictures are exported as figures, see below). Dates are in the format DOORS displays.

### Figures

With **Include figures** ticked, the export also saves each module's figures as PNG files:

- **Embedded OLE objects** in the object text (pasted images, Visio or Word drawings, …) are saved as `<absolute number>_<n>.png`, numbered in the order they appear in the object.
- **DOORS picture objects** are saved as `<absolute number>_picture.png`.

They go into a folder next to the JSON file named after it, with one sub-folder per module:

```
export.json
export_figures/
  Software Requirements/
    2_1.png
    15_picture.png
```

In the JSON, `figuresFolder` names that folder, and each object with figures lists them under `figures` with paths relative to the JSON file. Objects without figures have no `figures` field.

- The folder is replaced when you export to the same JSON file again. A folder with that name that this app didn't create is never touched; a numbered name such as `export_figures (2)` is used instead.
- If no figure is saved, or the export is cancelled or fails, the folder is removed again.
- A figure that can't be saved doesn't stop the export; it is listed under warnings and in the module's `warnings` in the JSON.
- The DXL functions for saving pictures differ between DOORS versions. Before exporting figures, the app asks DOORS which of the functions it knows compile, without running anything, and uses those. If none work, the text is still exported and a warning lists DOORS' messages. Send those to your support team, so figure export can be adapted to your DOORS version.

> **Note:** the link-reading DXL (export *Include links* and *Traceability*) has not yet been tried against a real DOORS client. Like figure export, it first asks DOORS which link functions compile and uses only those; if a module's links can't be read, the module is still exported and a warning says why. Please report any such warning.

### Links

With **Include links** ticked (remembered between runs), the export also reads each object's links:

- **Outgoing** links (from the object) with their link module, and **incoming** links (to the object).
- For the object at the other end: its module, absolute number, identifier, and heading or the start of its text.

To read the objects at the other end, linked modules are opened **read-only and hidden**, then closed again (modules that were already open stay open). At most 64 linked modules are opened per module; links into further modules are exported with the module and absolute number only, and a warning says so. DOORS only knows where an incoming link comes from while its source module is open, so for an incoming link from a module that couldn't be opened only that module is known.

In the JSON, each object with links lists them under `links` (`direction` is `out` or `in`; `absoluteNumber`, `identifier` and `text` are left out when unknown). The Excel workbook gets a **Links** sheet, and the HTML report lists the links under each object (→ outgoing, ← incoming).

## Traceability

1. Select one or more formal modules and click **Traceability…** (also in the right-click menu).
2. The modules and their links are read from DOORS (read-only; linked modules are opened read-only as described under *Links*).
3. The window shows the coverage per module and the objects that are **not covered**. Change the rule at the top without reading DOORS again:
   - **Requirements (objects with text)** or **All objects** (headings without text are not requirements).
   - **At least N** links.
   - **Outgoing**, **incoming** or **either** direction: outgoing for "every software requirement is derived from a system requirement", incoming for "every system requirement is verified by a test".
   - **To/from** any module or one module, e.g. only links from the test cases module.
4. Show *Not covered*, *Covered* or *All checked objects*, or search. **Save report…** saves an Excel workbook (coverage per module, every checked object, the rule used) or a CSV file of the objects.

The same object linked twice (for example through two link modules) counts once. The direction and scope you choose are remembered.

## Comparing baselines

1. Select **one** formal module and click **Compare baselines…** (also in the right-click menu).
2. The module's baselines are listed (newest first) with their description, creator and date. Select the older version to compare from, and in **Compare with** choose the **current version** or another baseline.
3. **Include change impact** (remembered) also reads the module's current links, as described under *Links*.
4. Click **Compare**. Both versions are read from DOORS read-only (a baseline is loaded hidden and closed again unless it was already open), and the differences open in their own window:
   - **Changes**: every added, deleted or modified object, with the changed fields and who last modified it. Select an object to see each changed field's old and new value. Show all changes, only added, deleted or modified objects, or all objects; search by ID, text, field or user.
   - **Change impact** (when included): for each added or modified object, the objects linked to it, which may need review.
5. **Save report…** saves an Excel workbook (summary, changed objects, every changed field with its old and new value, change impact) or a CSV file of the changed fields.

What is compared:

- Objects are matched by their **absolute number**, which DOORS never reuses in a module.
- Compared are the heading, text, **position** (parent and level, so an object moved to another chapter shows as modified) and the user-defined attributes that exist in both versions; attributes that exist in only one version are listed as not compared.
- Only differences in line endings are ignored. Changes in order among objects under the same parent, and system attributes such as *Last Modified On*, are not reported.
- Change impact uses the links of the **current** version. Deleted objects are not listed there, as their links no longer exist; when comparing two baselines the window says that the links are the current ones.

> **Note:** like the link reading, the baseline DXL (listing baselines and opening one read-only) has not yet been tried against a real DOORS client. Please report any error or warning it gives.

## Quality check

1. Select one or more formal modules and click **Check quality…** (also in the right-click menu).
2. The modules are read from DOORS (read-only, like the export), then every object is checked against the rules. The results open in their own window; the main window stays usable.
3. In the results window, filter by *Errors*, *Warnings*, *Information* or *Rules not applied*, or search. **Save report…** saves an Excel workbook (findings, a summary and the rules used) or a CSV file.
4. **Load rules file…** applies your own rules and **Use built-in rules** goes back. Both check the modules again **without reading DOORS again**. The rules file you load is remembered for the next check.

The built-in rules:

| Rule | Severity | Checks |
| --- | --- | --- |
| `CONTENT` | Error | Every object has a heading or text |
| `VAGUE-WORDS` | Warning | Requirement text has no placeholders or vague words: TBD, TBC, TBA, should, appropriate, adequate, as required, if possible, etc, and/or |
| `ONE-REQUIREMENT` | Information | Requirement text has at most one "shall", so each requirement can be verified on its own |

### Rules files

A rules file is XML. [`samples/quality-rules.example.xml`](samples/quality-rules.example.xml) shows every option. DoorsIntegration's quality profiles (`scripts/quality/*.xml` there) load unchanged.

```xml
<qualityProfile name="Team review rules" revision="1">
  <rule id="PRIORITY" severity="Error" kind="Enumeration" appliesTo="Requirements">
    <field>Priority</field>
    <allowed>High</allowed><allowed>Medium</allowed><allowed>Low</allowed>
  </rule>
</qualityProfile>
```

| `kind` | Finding when | Settings |
| --- | --- | --- |
| `RequiredAny` | all of the named attributes are empty | |
| `RequiredAll` | any of the named attributes is empty | |
| `PatternAbsent` | an attribute contains text matching `pattern` (a .NET regular expression, matched ignoring case) | `pattern` |
| `Enumeration` | a non-empty value is not one of the `<allowed>` values (case-sensitive) | `<allowed>` elements |
| `NumericRange` | a non-empty value is not a number from `minimum` to `maximum` | `minimum`, `maximum` |
| `Date` (or `UtcDate`) | a non-empty value is not a date | |
| `Freshness` | a non-empty value is not a date, is in the future, or is more than `maxAgeDays` days ago | `maxAgeDays` |

Every rule needs `id`, `severity` (`Error`, `Warning` or `Information`), `kind` and at least one `<field>`: an attribute name as in DOORS, e.g. `Object Text`, `Object Heading`, `Created On` or a module's own attribute such as `Priority`. Optional: `appliesTo` (`AllObjects` (default), `Requirements` = objects with text, or `Headings` = objects with a heading) and `description` (shown in the results window and the report).

- If a module doesn't have an attribute a rule names, the rule is reported once for that module as *Not checked* instead of failing every object.
- A broken rule (e.g. an invalid pattern) is reported as *Rule error*; it never counts as passed.
- Dates are read in DOORS' formats (e.g. `1 December 2026`), ISO format (`2026-12-01`) and the Windows date format.
- Findings support a review. They are not a compliance or certification assessment.

## Updating DOORS from Excel

> **Note:** the scripts follow IBM's DXL Reference Manual (9.2), but have not yet been tried against a real DOORS client. That is why writing is locked until the write test below has passed on yours. Run it in a test database first.

This is the only feature that changes DOORS data.

1. Export the module to **Excel** with this version. The workbook contains a hidden sheet that remembers the exported values; workbooks from earlier versions can't be used.
2. Edit *Object Heading*, *Object Text* or the module's own attributes in Excel and save. You may sort, filter, move or delete columns and rows. Deleting a row changes nothing in DOORS, and new rows are ignored.
3. Connect and click **Update from Excel…**. The first time on a DOORS database, the write test opens (see below). Then choose the workbook.
4. Every edited value is listed next to the value in DOORS now. Only *Ready* ones are ticked:

   | Status | Meaning |
   | --- | --- |
   | Ready | Can be written |
   | Loses formatting | The text has bold, bullets, indents, Symbol-font characters, … in DOORS and would become plain text; tick it if that is fine |
   | Changed in DOORS | Someone changed the same value in DOORS since the export, so it isn't overwritten |
   | Already in DOORS | DOORS has the new value already |
   | Can't be written | For example a wrong type, a value that isn't in the attribute's list, a calculated attribute, text with an embedded picture, a deleted object, or a module that is open in DOORS or being edited by someone else |

5. Click **Write … changes to DOORS…** and confirm. A record with all old and new values is saved next to the workbook (`…_changes_<date>.xlsx`) before anything is written.

How writing protects the data:

- Each module is opened for exclusive editing, and all changes are checked again, including your rights and that the old values are still the ones you saw. If one can't be made, none is. Updates of more than 500 values per module are written in steps of up to 500, each saved completely or not at all.
- A module that is open in your DOORS is never touched.
- After saving, the module is read again and every value compared. *Written* means it was read back; *Check in DOORS* means the app doesn't know, for example because DOORS was closed in the middle.
- Writing can't be cancelled halfway and ignores *Limit DXL run time*, because stopping a script in the middle would leave the module open and half changed.

Objects, links, baselines and modules can't be created, moved or deleted.

### Write test

The write test creates one small formal module (*DOORS Handler write test &lt;date&gt;*) in a folder you choose, using the same scripts that later change real modules, and checks that:

- the scripts compile in your DOORS version,
- wrong types, unknown list values, formatted text and system attributes are recognised,
- nothing at all is written when one value is outdated or invalid,
- text with several lines, quotes, Turkish and German letters and symbols, a number and a list value are stored exactly as written, and nothing else changes.

If every step passes, writing is unlocked for that database and DOORS version, and the app remembers it. An app update that changes the write scripts locks it again. The test module stays in DOORS, so you can look at it, and can then be deleted. If a step fails, writing stays locked; send **Copy report** to your support team.

## Diagnostics

Click **Diagnostics…** at the top right. The checks run at once (closing the window cancels them), and nothing is changed in DOORS:

| Area | Check | What it shows |
| --- | --- | --- |
| Environment | This app | Version, 32/64-bit, administrator or not, Windows and .NET versions |
| Environment | DOORS COM registration | Whether `DOORS.Application` is registered, which program it starts (32- and 64-bit registry) and its version |
| Environment | DOORS client processes | How many DOORS clients run in your Windows session, and whether DOORS seems to run as administrator while this app doesn't |
| DOORS | DXL round trip | That DOORS runs a script and answers, with user, database, DOORS version, DXL run limit and how long it took |
| DOORS | Non-English characters | Whether Turkish, German and symbol characters (ğ ü ş ı İ ä ß µ € …) come back unchanged from DOORS |
| DOORS | List folder | Lists the root folder (not its subfolders) |
| DOORS | Read module | Reads the selected formal module, or the first formal module in the root folder |
| DOORS | Figure and link functions | Which of the DXL functions for figures and links this DOORS version supports, with DOORS' messages for the others |
| DOORS | Read links | Reads that module's links (linked modules are not opened) |
| DOORS | List baselines / Read baseline | Lists its baselines and reads the newest one |

The DOORS checks need a connection: connect first, and select a formal module (ideally one with links and baselines) before opening the window. A failed check doesn't stop the others; if the connection is lost, the remaining checks are not run.

Each check shows **OK**, **Warning**, **Failed** or **Not run**; select one to see its details. **Copy report** and **Save report…** give all results as text. The report contains your DOORS user, database and module names, so check it before sending it on.

## How it works

The DOORS client provides a COM automation server called `DOORS.Application`. The app attaches to it with late binding, so building it needs no DOORS type library or interop DLL:

1. `runStr(dxl)` runs a DXL script inside DOORS.
2. The script returns its result with `oleSetResult(...)`, which the app reads from the `result` property.
3. The result is a simple tab-separated line protocol (`OK`, `ERR`, `S`, `I`, `W`, … lines); field values are escaped so tabs or line breaks in descriptions can't break the protocol.

Every script starts with a `pragma runLim` line, which sets DOORS' DXL execution-cycle limit for that script. The **Limit DXL run time** checkbox at the top right chooses it (remembered between runs). Unticked (default): `pragma runLim, 0`, no limit, so long listings and exports are never interrupted by DOORS' *Continue / Double time / Halt* prompt. Ticked: `pragma runLim, 1000000`, so DOORS asks after 1,000,000 cycles, which also stops a script that never ends. A change applies from the next DOORS operation.

COM calls run on a separate STA thread, so the window doesn't freeze while DOORS performs a long scan.

```
src/
  DoorsHandler.Core/        Platform-independent logic (no Windows needed, unit tested)
    Dxl/DxlScripts.cs         DXL scripts sent to DOORS
    Dxl/DxlResultParser.cs    Parsing of the DXL output
    DxlDoorsClient.cs         IDoorsClient: runs the scripts through an IDxlExecutor
    DemoDoorsClient.cs        Sample data for trying the app without DOORS
    CsvExporter.cs            CSV export
    ModuleJsonExporter.cs     Reads module contents and writes JSON
    Export/                   Excel (ModuleExcelExporter) and HTML (ModuleHtmlExporter) export
    Quality/                  Quality rules, rules files, checker and report writer
    Dxl/LinkScripts.cs        DXL that reads links (probes which link functions compile first)
    Traceability/             Link coverage analysis and report writer
    Comparison/               Baseline comparison, change impact and report writer
    Diagnostics/              Diagnostic checks and their text report
    Dxl/WriteScripts.cs       The only DXL that changes DOORS data
    Writing/                  Update from Excel: reading edits, comparing, writing, record, write test
  DoorsHandler.Desktop/     WPF app
    Doors/ComDxlExecutor.cs   DOORS COM bridge (DOORS.Application)
    Doors/StaWorker.cs        Separate STA thread for COM calls
    Doors/EnvironmentInspector.cs  COM registration and DOORS process checks
    ViewModels/MainViewModel.cs
    ViewModels/QualityViewModel.cs
    ViewModels/TraceabilityViewModel.cs
    ViewModels/BaselinePickerViewModel.cs, ComparisonViewModel.cs
    MainWindow.xaml
    QualityWindow.xaml        Quality check results
    TraceabilityWindow.xaml   Traceability coverage
    BaselinePickerWindow.xaml Choosing the versions to compare
    ComparisonWindow.xaml     Baseline comparison and change impact
    DiagnosticsWindow.xaml    Diagnostics
    WriteTestWindow.xaml      Write test that unlocks writing
    UpdateWindow.xaml         Changes from an edited Excel export
    Themes/                   Light.xaml / Dark.xaml colour palettes, Controls.xaml control styles
    Theming/ThemeManager.cs   Theme switching, following the Windows setting, dark title bar
tests/
  DoorsHandler.Core.Tests/  xUnit tests
```

To add a new DOORS operation, add the script to `DxlScripts`, its parsing to `DxlResultParser` and a method to `IDoorsClient`; the COM layer doesn't need to change. When you change `WriteScripts`, also raise `WriteScripts.Revision`, so the write test has to pass again.

## Troubleshooting

When something fails, the app classifies the cause itself and shows it in the error banner. Possible causes:

| Reason in the banner | When it happens | What to do |
| --- | --- | --- |
| DOORS client not found | The `DOORS.Application` COM server is not registered (`REGDB_E_CLASSNOTREG`) | Install or repair DOORS. To try the app, choose *Demo data*. |
| DOORS could not be started | Windows couldn't start DOORS or attach to the running DOORS (`CO_E_SERVER_EXEC_FAILURE`) | Start DOORS yourself and log in, then *Retry*. |
| Access denied | One program runs as administrator and the other doesn't (`E_ACCESSDENIED`) | Run DOORS and this app with the same privileges. |
| DOORS busy | A dialog is open in DOORS, or another DXL script is running (`RPC_E_CALL_REJECTED`) | Close the open windows in DOORS, then *Retry*. |
| Timeout | DOORS wasn't ready within 5 minutes; usually its login window is hidden behind other windows. The technical details show DOORS' last answer | Find the DOORS window and log in, then *Retry*. |
| Second DOORS started | While waiting for your login, connecting opened a second DOORS instead of using the one you logged in to | Close the extra DOORS window (keep the one you logged in to), then *Retry*. |
| Connection lost | DOORS was closed or crashed after connecting | Restart DOORS, then *Retry*. |
| DOORS could not run the command | The DXL script failed or returned an empty response; a DXL error window may have opened in DOORS | Note the error text and send it to your support team with *Copy details*. |
| Folder not found | The root folder path is wrong, or you can't see that folder | Check the path (format `/Project/Folder`), or enter `/`. |
| Writing not supported | The scripts for changing values don't compile in this DOORS version; nothing was written | Make the changes in DOORS, and send the write test's report to your support team. |
| Changes not confirmed | DOORS stopped answering while changes were being written | Look at the module in DOORS before trying again; the old values are in the `…_changes_…` file. |
| Module could not be opened | During export or quality check: the module was deleted, you have no read access, or it is locked exclusively | Refresh the list and try again, or check your access in DOORS. |

The *Technical details* section shows the time, the error kind, the HRESULT, whether the app is 32- or 64-bit, and whether it runs as administrator.

If a feature doesn't work on your DOORS version (figures, links, baselines), run **Diagnostics…** with a formal module selected and send the saved report to your support team: it shows which DXL functions DOORS supports and the messages DOORS gave for the others.

## Versioning

The version uses the **X.YY** format (`0.01`, `0.02`, … `0.99`, `1.00`, …) and is shown in the window title, e.g. *DOORS Handler v0.01*. To release a new version, change only `AppVersion` in `src/DoorsHandler.Desktop/DoorsHandler.Desktop.csproj`. The build fails with a clear message if the value isn't in X.YY format.

Windows' file properties need a numeric version, so one is derived automatically: `0.01` → `0.1.0`, `0.10` → `0.10.0`, `1.00` → `1.0.0`. These keep the right order. The *Product version* in the file properties shows the X.YY text.

## App icon

The icon is in `src/DoorsHandler.Desktop/Assets/`. `AppIcon.svg` is the main design and `AppIcon-small.svg` a simplified version for 16–24 px, where the detailed one gets blurry. `AppIcon.ico` holds both, rendered at 16, 20, 24, 32, 40, 48, 64, 96, 128 and 256 px. After editing an SVG, render the PNG sizes (e.g. with Inkscape or `rsvg-convert`) and combine them into a new `AppIcon.ico`.

## Out of scope

DOORS Next (DNG, Jazz/ELM) uses OSLC/REST APIs instead of DXL and COM, so it isn't supported in this version. The `IDoorsClient` interface is designed so that an OSLC-based client could be added behind it later.
