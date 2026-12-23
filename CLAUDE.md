# CLAUDE.md

Guidance for working in this repository.

## What this is

**LogicControl** - a Windows desktop tool that reads a Rockwell Studio 5000 **L5X** export and
shows the controller as a system: the I/O tree, every way it communicates (owned I/O, produced
and consumed tags, MSG instructions, GSV status reads), tags with cross-references, the logic
drawn as ladder, and a list of findings. The Develop tab writes logic: UDTs, AOIs, programs,
routines and tags as drafts, checked as they are typed, exported as L5X import files or merged
into a copy of the open export. It never connects to a controller - everything it writes goes
through Studio 5000.

Sibling of NetControl (same stack, same layout, same appearance system) and part of the family
with Redline PDF, the DWG viewer and File Manager.

## Stack

- .NET 10, C#, `net10.0` for the engine, `net10.0-windows` + WPF for the app and the tests.
- **No third-party packages in src/.** The engine reads L5X with System.Xml.Linq. The app's MVVM
  plumbing is `Composition/ObservableObject.cs` and `Composition/RelayCommand.cs` instead of
  CommunityToolkit.Mvvm, so the view models compile and run anywhere (see the note in
  ObservableObject).
- xUnit for tests.

## Commands

```
dotnet build LogicControl.slnx
dotnet test tests/LogicControl.Tests
dotnet run --project src/LogicControl.App -- "C:\path\to\export.L5X"
```

## Layout

```
src/LogicControl.Core/        engine - MUST NOT reference any UI assembly
    Model/                    plain records for what an export contains
    L5x/L5xReader.cs          L5X -> PlcProject. Tolerant: every attribute optional
    Logic/                    rung parsing, operand -> tag names, instruction tables, rung colouring,
                              LadderParser (branch tree), LadderLayout (geometry for the view), LadderPlaces and
                              LadderEdit (what is picked on a drawn rung, and changes to it)
    Simulation/               the Logic tab's test mode: Simulator (scans, calls, scope), SimInstructions
                              (what each instruction does), SimMemory + ExportValues (tags and their
                              values from the export), SimRungState + SimPoint (what a view asks),
                              PowerTrace + TraceWriters (why a bit is off or on, back to its causes;
                              StructuredLines reads structured text for it, which nothing runs)
    Authoring/                drafts, DraftChecker, L5xWriter (import files), ProjectMerger
                              (write into a whole-project copy), LogicTemplates, DeclarationText,
                              DraftsFromProject (project -> drafts, the "before" of a comparison)
    Authoring/History/        RevisionHistory (snapshots in the .lcdev), RevisionStore (the
                              snapshots' shared pieces), SetDiff, LineDiff,
                              RungComparison, ProjectComparison (two exports - the Compare tab and
                              Claude's compare_* tools)
    Analysis/                 cross-reference, hardware tree, comms map, findings, ProjectAnalysis,
                              PlantModel + PlantLayout (several projects joined; the System tab),
                              LogicSearch (the Search tab), AlarmList + AlarmConventions (the Alarms
                              tab: alarm tables and diagnostic calls, LC-ALM-*)
    Reports/                  CsvTable (File > Export as CSV), XlsxWorkbook (.xlsx, no package),
                              AlarmReport (File > Export alarm list)
    Assistant/                LogicTools (the AI's tool table), ClaudeClient (Messages API, SSE),
                              ConversationSession (tool-use loop), AssistantPrompt, McpServer,
                              ChatHistory (the panel's saved chats), ExportWorkspace + LogicTools.Exports.cs
                              (a folder of exports: export= on read tools, compare_exports/lines, search_exports),
                              WorkspaceFiles + LogicTools.Files.cs (the files Claude writes, journalled for undo)
    Diagnostics/              rolling trace log, ported from NetControl
src/LogicControl.App/         WPF shell
    Appearance/               NetControl's design system + this app's additions (bottom of Controls.xaml)
    Composition/              paths, MVVM plumbing
    Diagnostics/              build info, settings.json, update check/download/apply (from NetControl)
    ViewModels/               WPF-free; everything the window shows. Develop/ is the Develop tab,
                              Assistant/ the Claude panel, Logic/ the Logic tab's cross-reference,
                              Go to box, rung editor, test mode and "why is it off" (MainViewModel.Navigation.cs, .RungEdits.cs)
    Views/                    MainWindow, AppearanceWindow, UpdateWindow, LadderRungView, TopologyView
tests/LogicControl.Tests/     xUnit, net10.0-windows (references the App); Fixtures/Line3.L5X and
                              RobotCell.L5X (the controller Line3 talks to - the plant tests), AlarmCell.L5X (both alarm
                              conventions, LC-ALM-* planted and marked FINDING)
installer/                    Inno Setup script; tools/publish.ps1 builds exe + installer
.github/workflows/            verify (every push) and release (on a v* tag) - see RELEASING.md
```

## Rules

- **Findings have stable ids** (LC-HW-001...). Never renumber one; retire it and add a new id.
  Accepted findings are kept by `Finding.Identity` (rule, subject, where - not the wording), so a
  change to a rule's Subject or Location un-accepts what people accepted; change them deliberately.
  Each planted fault in `Fixtures/Line3.L5X` is marked with the rule it trips, and
  `AnalysisTests.EachPlantedFaultTripsItsRuleExactly` holds every rule to its count.
- **Alarms come from house conventions** (AlarmConventions), not ALMD/ALMA: the AlarmActive table
  (16 alarms a word, text in the bit descriptions) and zZ999_Diagnostics calls (text in the rung
  comment). Unassigned/reserved/spare slots are listed but never reported. LC-ALM-* findings are
  per table or per program, not per alarm, so a big cell does not drown the list.
- **Under-report rather than invent.** An instruction missing from `InstructionCatalog` reads
  its operands; it never guesses a write.
- **Appearance:** every colour in XAML is a `{DynamicResource}` token. The only literal allowed is
  `#ffffff` on accent fills. `Controls.xaml` above the "LOGICCONTROL ADDITIONS" line is a copy of
  NetControl's - keep it diffable. Default accent is Violet (Blue = DWG viewer, Red = PDF,
  Cyan = NetControl).
- **Logix names are case-insensitive** - every lookup uses OrdinalIgnoreCase.
- `UseWPF` drops `System.IO` from implicit usings; App files that touch files add `using System.IO;`.
- **Writing over what was read always takes a checked backup first.** ProjectMerger still refuses
  its source path (Write into project copy). ProjectWriter is the only thing that writes into the
  open export, in this order:
  1. Refuse a network location (UNC or a mapped network drive - company policy).
  2. Refuse a draft that goes into a safety program (Class="Safety").
  3. Back up to %LOCALAPPDATA%\LogicControl\backups\<file name>\ and check the copy byte for byte.
  4. Merge into `<export>.lcnew`, read that back with L5xReader and check every draft is in it.
  5. Only then replace the export.

  If any step fails, the export is left as it was. Backups are never pruned. A restore backs up
  what it replaces, so it can be undone too. A merge edits the original XML in place, so everything
  the model does not understand (modules, safety, tag values) survives untouched.
- **Write what Studio 5000 writes.** L5xWriter's output must read back through L5xReader to the
  same drafts (AuthoringTests); when Studio 5000 rejects a file, the fix is a test first.
- **The checker warns when it does not know** and errors only on what Studio 5000 would refuse. An
  instruction outside InstructionSignatures is a warning, never an error. `?` for a timer's
  Preset/Accum is what Studio exports and is not flagged.
- Whatever shows a routine sets `MainViewModel.Routine`, and that opens or finds its tab
  (`MainViewModel.OpenRoutines.cs`); nothing else adds or removes one.
- The rung editor (`RungEditViewModel`, on the Logic tab and, live, in Develop) changes the drawing, but the neutral text is still the rung: each change
  is a `LadderEdit` from text to text that leaves the rest as written, a `LadderSelection` is a stretch
  of that text, and `MainWindow.LadderEdit.cs` only turns keys and clicks into calls.
- `LadderRungView` and `TopologyView` draw in OnRender; their colours are dependency properties fed
  from tokens by the `LadderRung` and `Topology` styles. Never look a brush up inside OnRender.
- **Every jump into the logic goes through `MainViewModel.Visit`**, which records where the person
  was; setting Routine directly loses Back. What an operand means - scope, member, alias, writers,
  call target - is answered by `LogicReferences` (engine), never worked out in a view.
- **The Logic tab edits the same draft as Develop**, through `DevelopViewModel.EditRungs` (one
  revision a change). A half-typed rung is kept as a draft when the person goes elsewhere.
- **A test never guesses and never writes.** An instruction the simulator does not do gets a
  `Problem` and its power out is `Unknown`, which runs nothing downstream; do not approximate one.
  It works on its own copy of the tags: no path from `Simulation/` to the export, the drafts or a
  controller. Behaviour follows Rockwell's instruction manual, with a case in SimulatorTests.
  It runs on the UI thread in slices (`TestViewModel.Advance`), so nothing in it needs a lock.
- **Every change to the drafts is a revision.** A structural action (new, delete, template,
  revert, Claude's tools) calls `CommitPending()` *before* it changes the set and `Commit(label)`
  after; typing calls `Changed()`, which batches per draft and per minute. Get the order wrong and
  a revision is labelled with the wrong step. Reverting records a new revision - history is never
  rewritten. A set handed a history (revert, clear) takes `HistoryStore` along with `History`:
  revisions are pieces in that store, not whole snapshots (RevisionStore). Plant-level findings
  are LC-PLT-*, planted in RobotCell.L5X and marked PLANT.
- **Generic Ethernet module L5X is unverified** (ModuleFormats: CommMethod numbers, sizes in
  bytes). The first real import of a merged project with a module confirms or corrects it.
- **The assistant changes drafts, its own notes, the open L5X and files in its folders - never a controller or an .ACD.**
  The user decided (Dec 2026) that the app should get work done rather than stop at proposals.
  Claude applies its drafts to the open export on its own (apply_drafts_to_project), but only
  through ProjectWriter, so every write has a checked backup and restore_project_backup undoes it.
  Each write shows in the chat. The tool refuses drafts with checker errors. Safety logic stays out
  of reach: the prompt keeps Claude from drafting it and ProjectWriter refuses it. Notes
  (ProjectMemory, memory_* tools): Claude may save them on its own, but every save and
  forget shows in the chat (IToolHost.MemoryChanged), notes live only in
  %LOCALAPPDATA%\LogicControl\memory, and they never reach the project or a controller.
  Notes are keyed by controller name, and program notes by controller + program (every controller
  has a MainProgram).
- **Claude reads more than the open project, never writes it.** The workspace folder (File > Open
  folder for Claude, remembered in assistant.json) is read only: a subfolder per line, an export per
  zone controller, listed from the start of each file and analysed when first asked for
  (ExportWorkspace, cached until the file changes). Read tools take `export` (Line/Controller, a
  controller or file name; ambiguous names fail with the choices), compare_lines pairs zones by
  name (LogicTools.PairByName - check its report, pass pairs when names do not line up). Drafts,
  apply and memory stay on the open project. The System view's controllers are readable too.
- **Chats are saved so they can be picked up again** (ChatHistory, the panel's clock button and
  the "Pick up where you left off" card). After every turn and when the window closes, the chat on
  screen goes to `%LOCALAPPDATA%\LogicControl\chats\<id>.json` (transcript + what the back end
  needs to go on) and `index.json` (the list). `IConversation.Snapshot/Resume` is the back end's
  part: Claude Code's session id (`--resume`, same working folder), or the API conversation's
  messages. A chat goes on with the back end it was held with. Chats are listed by the comparison
  (controller + other controller), the program on screen (programs it was about: on screen when a
  question was asked, or in a tool's `program` argument) or the controller - names ignoring case.
  A Claude Code session that is gone ("No conversation found") is dropped, so the next question
  starts fresh rather than failing again. Chats are the panel's own files: they never reach the
  project or a controller; the user deletes them one at a time from the list.
- **Messages sent mid-turn are never a stop.** AssistantViewModel queues them; ConversationSession
  takes them (IAssistantSink.TakeInterjection) at each tool-results step, the Claude Code back end
  gets them attached to the next tool result (RunTool), and what is left at the end of a turn runs
  next. Stop puts what was never delivered back in the box.
- **What the tools may write:**
  - the drafts (the --mcp host saves its own .lcdev after each change), and draft tools return the
    checker's verdict;
  - the notes;
  - the open export, through ProjectWriter only;
  - files in the workspace folder and the open export's folder, through WorkspaceFiles only - the
    user decided (Dec 2026) that Claude may create, edit, copy, move and rename files there and
    write drafts into any export there, without asking first. WorkspaceFiles refuses anything
    outside those folders, on a network location (company policy) or inside .git; edits only text
    files (exports change through ProjectWriter, never as text); never writes over a file by a copy
    or move; never deletes (an undone new file is parked in the backups). Every write is backed up
    and journalled in %LOCALAPPDATA%\LogicControl\backups\files (journal.json) and shows in the
    chat with its change number (IToolHost.FilesChanged); undo_file_change undoes it, newest first.

  No tool touches a controller, the .ACD, or any file outside those folders. A new tool that would write anywhere
  else needs the same treatment: a backup or undo first, a notice in the chat, and the user's say-so
  in this file.
- **One tool table, three front ends**: the panel over the API (ConversationSession), the panel
  over the user's Claude Code (ClaudeCodeSession), and `LogicControl.exe --mcp` (McpServer). A tool
  added to LogicTools appears in all of them. Nothing may write to stdout in --mcp mode except
  protocol messages.
- **The Claude Code back end** (default with no API key): one `claude -p` per chat in stream-json
  mode, built-in tools off (`--tools ""`), `--strict-mcp-config` with LogicControl as the only
  server - `LogicControl.exe --mcp --attach <pipe>`, which forwards every call over a
  current-user-only named pipe (ToolBridgeServer/Client) to the window, where it runs on the UI
  thread against the live project and drafts. Stop kills the process; the next question resumes
  the Claude Code session by id. ClaudeCodeLocator finds claude (~/.local/bin, PATH, npm, the VS
  Code extension's copy); `claude auth status` says whether it is signed in.
- The API key is DPAPI-encrypted (Composition/DpapiKeyStore, P/Invoke - no package). Never log it.
- The installer `AppId` GUID and `InstallLocation.UninstallKey` are the same GUID. Never change it.

## Status

0.4.0. The engine, view models, updater and assistant are tested on Linux (.NET 10.0.112) with an
offline xunit stand-in: 257 tests pass. The whole app, XAML included, compiles on Linux with 0
warnings when pointed at the WindowsDesktop assemblies copied from a Windows machine (no NuGet:
`DisableImplicitFrameworkReferences` plus `<Reference>`s to the NETCore ref pack and the WPF dlls,
`EnableWindowsTargeting`, `UseAppHost=false`) - bindings and resources are only checked at run
time on Windows. Still open: import each kind of export file, and a merged copy with a Generic
Ethernet module, into a scratch Studio 5000 project (PLAN.md step A).
