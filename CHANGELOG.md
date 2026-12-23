# Changelog

## 0.15.0 - tracing through structured text and copies

- The cross-reference reads structured text with several statements on a line. In
  `IF A THEN M := 1; END_IF;` it is M that is written and A that is read, in the list of uses, in Go to
  where it is written and in the findings.
- **Why is this off?** now goes through structured text and block copies.
  - An assignment is followed through its expression, and through the IFs and CASEs around it: the
    parts that are in the way, as on a rung. Calls in text count too - JSR, Add-Ons, copies, timers.
  - COP, CPS and FLL lead to the same bit of what was copied, through structures, arrays and numbers
    of another size.
  - Named and not guessed at: assignments in a loop or after a RETURN, text it cannot read, and copies
    between types that are laid out differently.

## 0.14.0 - why is this off?

- **Why is this off?** Right-click a contact or coil on the Logic tab, or click one and press
  Shift+F12. It lists the rungs that write the bit and what is in the way on each, then the same for
  each of those, back to the inputs, values and timers it comes down to. A click on a line goes to its
  rung. The same answers why a bit is on.
  - In a test it uses the test's values, and follows them while the test is paused. Otherwise it uses
    the values saved in the export, which are not live ones.
  - It goes through aliases, copied words, subroutines that are not called and into Add-Ons. Structured
    text, and anything it cannot work out, is named and not guessed at.

## 0.13.1 - Delete key on the ladder

- Delete and Backspace take out an instruction you have just added, while it is still asking for its
  tag. In the box over a tag, Delete once more when it is empty does the same.

## 0.13.0 - edit on the ladder, several routines open

- **Rungs are edited on the drawing**, in the place of the rung, with the neutral text out of sight
  (Text shows it).
  - Click an instruction, a box row, a branch's side or a dot on the wire. The buttons, Paste and
    what you type go there, not at the end of the rung. Shift+click picks several.
  - Double-click or Enter types over a tag right where it is drawn; Tab goes to the next operand. A
    new instruction asks for its tag straight away. In a gap, just type: XIC Start.
  - Branch goes around what is picked and leaves you in the new leg; + Leg adds another. Delete
    leaves a bare wire in a leg, and takes the leg out the second time.
  - Arrows move, Ctrl+Z and Ctrl+Y undo and redo, Ctrl+X, C and V move logic about.
  - The same in the Develop tab, for the rung selected there: every change goes into the draft as it
    is made, and names are suggested there too.
- **Several routines open at once** on the Logic tab, each on its own tab. A jump, the organizer or
  Back opens one or comes back to it, on the rung and at the place it was left. Ctrl+PgUp and
  Ctrl+PgDn go along them; Ctrl+W, the cross or a middle click closes one. Edits stay in your drafts.
- Reloading the export stays on the routine that was open instead of going to the main one.
- **Names are suggested as you type a rung** on the Logic tab: instructions, tags the routine can
  see, members through data types, Add-Ons and aliases, I/O points already used or described, and
  routines in a JSR. The type the operand takes comes first, with descriptions alongside. Tab or
  Enter puts one in, Esc closes the list, Ctrl+Space opens it anywhere.
- **Replace a tag** (Ctrl+H, or right-click an operand) on one rung or all through a routine.
  M101 takes M101.Run with it; whole names only. Every rung is shown before and after and can be
  left out, and the change is one step in the history.

## 0.12.0 - tag descriptions on the ladder

- **Tag descriptions on the ladder**, above each contact and coil and under each operand in a box.
  On by default; Descriptions on the Logic tab or Ctrl+D turns them off. The nearest one there is:
  the member's own comment, its data type's or Add-On's, the tag's, and through an alias what it
  stands for. Long ones are cut to fit; the tooltip has the whole text.
- Comments on I/O points (Local:1:I.Data.3) are read from the export's modules, for the ladder and
  the tooltips.

## 0.11.0 - try logic offline

- **Try logic offline.** Test on the Logic tab (Ctrl+T) runs the open project on this PC, with your
  edits in it: no controller, no I/O, and nothing written to the export or the drafts. A banner says
  so for as long as it is on.
  - Starts from the export's tag values. Run or pause (F8), one scan at a time (F9), or Restart; the
    scan time sets how fast timers go. Runs everything scheduled, one program, or one routine that
    nothing calls yet.
  - Power, closed contacts, coils that are on, and the values in boxes are drawn on the ladder.
  - Click a contact or coil to turn its bit over, a number to type a value; right-click to force.
    The watch list keeps tags in view from one routine to the next.
  - Keep a rung edit and the test goes on with it, tags as they were, like an online edit.
  - JSRs with parameters and Add-Ons run too; pick which call of an Add-On to look at.
  - What it cannot run is marked on the rung and listed, never guessed: structured text, MSG,
    GSV/SSV, PID, motion, sequencers, string instructions, protected Add-Ons.

## 0.10.0 - get around and edit on the Logic tab

- **Cross-reference under the logic.** Click an operand and every use of it is listed below the
  ladder with its rung, and marked on every rung drawn. Click a use to go there; the list stays.
  Narrowed to the member clicked (writes to the whole tag count), or the whole tag, or writes
  only. Aliases are followed both ways.
- **Go to where it is written**: Ctrl+click an operand or F12; again for the next coil.
  F3 / Shift+F3 walk the uses.
- **Step into calls**: click a JSR or an Add-On's title to open it; Callers lists what calls the
  routine on screen.
- **Back and Forward** (Alt+Left / Alt+Right, the mouse's side buttons, the toolbar) from any jump.
- **Go to** (Ctrl+G): a rung number, a routine, "Motors 12", an Add-On or a tag.
- Tags and routines in structured text and neutral text are clickable too. Hovering an operand
  shows its type, description, alias and use counts. The organizer follows the routine on screen.
- **Edit a rung where it is drawn**: double-click or F2, with the ladder and checks as you type;
  Ctrl+Enter keeps it, Esc leaves it. Right-click to insert, delete, copy, paste, swap XIC/XIO or
  OTE/OTL/OTU, hold a rung false with an AFI, or put a rung back as the project has it. Each is a
  revision of the same draft the Develop tab edits. Edit all in Develop opens the whole routine.

## 0.9.0 - Claude writes files

- **Claude makes and changes files** in the workspace folder and the open export's folder, without
  asking first: notes, checklists and tag lists (write_file, edit_file, read_file, list_files),
  copies, moves, renames and new folders to organise exports by line (copy_file, move_file,
  create_folder), Studio 5000 import files (write_import_files) and alarm workbooks
  (write_alarm_report).
- **Drafts into any export** there - another zone or line - with write_drafts_into_export: the same
  checked backup and read-back as writing the open export, checked against that export.
- **Every write is backed up, shown in the chat with a change number, and can be undone**
  (list_file_changes, undo_file_change), after a restart too - the journal and backups are in
  %LOCALAPPDATA%\LogicControl\backups\files. Nothing is deleted (an undone new file is moved
  into the backups), a copy or move never writes over a file, exports are never edited as text,
  and nothing is written on a network location, into .git, into an .ACD or to a controller.

## 0.8.0 - a folder of exports for Claude

- **Open folder for Claude** (File menu, or Folder... in the Claude panel): a folder of L5X
  exports Claude can read beside the open project, like a folder opened in VS Code. Each subfolder
  is a line and each export in it a zone controller; a line can have more zones than another.
- Claude's read tools (project_overview, read_routine, find_tags, tag_references, list_alarms ...)
  take `export` to read any of them, and the System view's controllers too. New tools:
  **list_exports**; **compare_exports** - any two exports; **compare_lines** - one line against
  another, zone by zone, pairing the zones by name (or as told) and listing zones with no partner;
  **search_exports** - text or a tag across every export or one line.
- Read only: exports are read when Claude first asks for them and kept until the file changes;
  drafts still go into the open project alone. The folder is remembered between runs.

## 0.7.2 - recent chats

- **Recent chats** in the Claude panel: the clock button beside New chat (or Claude > Recent chats)
  lists earlier chats, newest first - narrowed to the comparison that is open, the program on
  screen, or the controller, or all of them. Click one to put it back on screen and carry on: a
  Claude Code chat resumes its session, an API-key chat its messages. The x removes a chat.
- **Pick up where you left off**: an empty panel offers the last chat about the open controller.
- Chats are saved after every answer and when the window closes, in
  %LOCALAPPDATA%\LogicControl\chats, so they survive a restart or an update. A Claude Code
  session that Claude Code no longer has starts fresh instead of failing.

## 0.7.1 - maximize a pane

- **Maximize a pane** to the whole workspace and put the layout back: the tabs, the Controller
  Organizer or the Claude panel. Ctrl+Shift+M maximizes the pane you are working in (or restores);
  double-click a tab or a side pane's title; the maximize button in each side pane's header or the
  toolbar's Maximize/Restore; or View > Maximize pane. The other panes keep the widths they were
  dragged to. Showing or hiding the organizer or Claude restores the layout first.

## 0.7.0 - alarms, memory, and writing the open project

- **Alarms tab** (View > Alarms): every alarm the project raises, read from its house conventions
  rather than ALMD/ALMA. Two are built in, the ones in Encore's paint cells:
  - the **GUI alarm table** - a program-scoped `AlarmActive` DINT array the GUI reads; 16 alarms a
    word, so alarm number = word x 16 + bit; the text is the bit's description ("Alarm 33 ...").
  - **diagnostic calls** - `JSR(zZ999_Diagnostics,3,kDiag.Alarm.<Category>,kAlarm[N],kHelp.<x>)`
    with `<Alarm[N]: text /*R*/ remedy>` in the rung comment.
  Each alarm shows what has to be true for it to come on (read from the rung's branches: `GateOpen
  OR (AlarmActive[0].5 AND NOT Req.FaultReset)`), whether it is momentary, held until reset,
  latched or switched off with AlwaysOff, and what resets it. Programs with identical alarms (robots
  from one template) are shown once. Double-click a row to open its rung.
- **File > Export alarm list (Excel)**: the GUI table, the diagnostics and the alarm findings, a
  sheet each, with a frozen, filtered header. Written without a package (Reports/XlsxWorkbook).
- **Alarm findings**, LC-ALM-001..006: text nothing sets; set with no text (or "Unassigned");
  can never come on (AlwaysOff); one kAlarm number with two texts; a diagnostic call with no text
  for its number; a description whose "Alarm N" is not the bit it is on. Unassigned, reserved and
  spare slots are never reported.
- Tags keep their per-bit and per-member descriptions (Studio's `<Comments>`) - `TagInfo.Comments`.
- Claude can read the alarm list: a new `list_alarms` tool, in the panel and over MCP.
- **Claude remembers between chats**, per controller and per program. Notes are kept in
  %LOCALAPPDATA%\LogicControl\memory\<controller>.json, keyed by controller name like accepted
  findings. A new chat starts with the controller's notes (the program on screen first). Claude saves
  facts it established or was told on its own, shows each one in the chat as it is saved, and asks
  before keeping anything less certain. Say "remember ..." or "forget note 4". A note whose tags or
  routines are gone from a newer export is marked "may be out of date". Tools: `memory_read`,
  `memory_save`, `memory_forget`. The panel, Claude Code and `--mcp` all share the same notes.
- **Write into the open project**, by you (Develop > Write into open project...) or by Claude
  (`apply_drafts_to_project`). Claude now carries a change through: it drafts it, checks it, fixes
  every error and writes it in, without stopping at a proposal.
  - Every write backs the file up first, to %LOCALAPPDATA%\LogicControl\backups\<file>\, and
    checks the copy byte for byte.
  - The new file is merged into `<export>.lcnew` and read back before it replaces the export, so a
    failure leaves the export as it was.
  - `list_project_backups` and `restore_project_backup` undo a write. A restore backs up what it
    replaces, so it can be undone too.
  - Refused for drafts with checker errors, for GuardLogix safety programs, and for files on a
    network location.
  - Only the L5X changes - never the .ACD or a controller.
- **Type while Claude works.** Send stays on while Claude is working and does not stop it. The
  message appears in the chat at once, and Claude reads it at its next step: with the next tool
  results (API key), or attached to the next tool result (Claude Code). If Claude was already
  writing its answer, the message is asked next, straight away. If you press Stop, whatever Claude
  never got goes back into the box.

## 0.6.0 - search, CSV and accepted findings; lighter on memory

- **Search all logic** (View > Search all logic, Ctrl+Shift+F): text or a tag name in every rung,
  rung comment and line of structured text. *Whole tag name* finds `Motor` and `Motor.Run` but
  not `Motor2`. Double-click a place to open its rung. Ctrl+Shift+F on the Tags tab searches for
  the selected tag.
- **File > Export as CSV**: findings, tags, the tag cross-reference (every use of every tag, one
  row each), hardware and communications - what the tab shows, with the filter applied - as UTF-8
  CSV that Excel opens cleanly. A cell Excel would run as a formula is written as text.
- **Accept a finding** that is known and fine: it leaves the Findings list for that controller,
  in this export and the next, so a new one stands out. *Show accepted* brings them back, faded.
  Kept in %LOCALAPPDATA%\LogicControl\accepted.json.
- **Editing a big routine no longer fills memory.** Every revision in a development set's
  history held a full copy of every draft, so editing a 2,000-rung routine in place kept a copy of
  the whole routine per step: 300 steps took about 200 MB of memory and a 130 MB .lcdev file.
  Revisions are now cut into pieces stored once and shared between them - a step that changes one
  rung stores the chunk of rungs around it. The same 300 steps take about 9 MB and a 2.6 MB file,
  and opening the file and going back to any step is faster. Every revision is still the whole
  set, so going back to any step works exactly as before.
- **Function block and SFC routines are said, not guessed about.** A new finding,
  LC-LOG-011, lists the routines whose logic is not read. A program with one of those (or a
  protected routine) no longer reports its other routines as never called - the one that cannot
  be read may call them - and the unused-tags finding says some may be used there.
- **The Claude panel draws an answer once, not once per word.** A streamed answer was cut into
  paragraphs, tables and rungs again on every token and the whole answer redrawn; now only the
  part being written changes. Every paragraph also carried a hidden ladder view, table and text
  boxes it never showed - each part now builds only what it shows.
- **Long chats stay light (API key).** Every question re-sent everything every tool had returned.
  Past about 200,000 characters of tool output, results from before the last two questions are
  replaced with a short note; Claude calls the tool again if it needs one.
- **Typing in a big routine stays quick.** Each key re-checked every draft, rechecked every rung
  and rebuilt the Logic tab; now that happens once typing pauses for a quarter of a second, and
  always before an export, a project copy or a revision.
- **The Compare tab draws only the rungs on screen**, so a routine with hundreds of changed rungs
  opens at once.
- **Comparing two routines that differ all through** no longer builds a table tens of megabytes
  big; lines unique to each side anchor the comparison and the gaps between are compared alone.
- **Help > About shows how much memory LogicControl is using**, and the log records each export
  opened: its programs, rungs, tags and modules, how long it took and the memory after.
- **Plant-sized tests.** Line3 grown to 450 programs, a 3,000-rung routine and 20,000 tags is
  opened, analysed, compared and checked on every build against a budget of time and memory
  several times what it takes today (under half a second and about 17 MB).
- **Subroutines with parameters check clean.** An SBR or RET with any parameters was refused as
  "takes 0 operands", and every JSR parameter was counted as read. A JSR's inputs now read, its
  return parameters (after the input count) write, an SBR writes what it receives and a RET reads
  what it hands back - in the checker, the cross-reference and the findings. A JSR with fewer
  parameters than its input count says is a warning.
- **Older .lcdev files open as they did** and are moved to the new form when opened; saving
  writes them back smaller. A file saved by 0.5.6 opens in an older version with its drafts but
  not its history.

## 0.5.5 - rungs hold the right rail

- **Outputs stay in view while you scroll a routine.** The Logic tab's ladder scrolled sideways as
  one list, as wide as the widest rung on screen, and a short rung could be laid out at that width,
  pushing its OTE off the right edge with nothing to its left. The list now only scrolls down; a
  rung wider than the window scrolls sideways on its own (its scrollbar, or Shift+wheel). Every
  rung that fits has its outputs against the same right rail, the visible edge, and scrolling
  sideways on one rung no longer slides the others.

## 0.5.4 - compares side by side

- **Compare and History show two panes**: the older version on the left, the newer on the right,
  a changed rung on one row with each side's own rung number and comment. Each pane is headed
  with what it is - "Open project - Line3 (Line3.L5X)" and "Other export - ...", "Revision #4"
  and "Revision #5", "Project" and "Drafts" - instead of a bare before and after. Stacked (one
  list, top to bottom) is still a toggle away, and its rung labels now name their side too.
- **The mouse wheel scrolls the Compare tab and History** wherever the pointer is. A drawn rung
  sat in its own sideways scroller, which swallowed the wheel; it now goes to the list around it,
  and Shift+wheel scrolls the rung sideways. The same for rungs and tables in the Claude panel.
- **Hide the Controller Organizer** (View > Controller Organizer, Ctrl+Shift+N, the button in its
  header or at the left of the toolbar) to give the tabs the whole width. It comes back at the
  width it had.
- **Claude panel: rungs keep their outputs in view.** The panel could be dragged wider than the
  window allowed once the organizer was wider than its minimum, cutting off the right of the
  panel - and of every rung, whose outputs sit against the right rail. Its maximum now follows
  the organizer's real width. A rung in a scroller also asks only for its natural width, so a
  width left over from before a resize can no longer lay it out past the edge.
- **Claude panel: tables wrap and resize.** Long cells wrap inside their column instead of being
  cut off at its edge. Drag the divider at a column's right edge to resize it; double-click the
  divider to fit the column to its text.

## 0.5.3 - the menu bar shows

- **The menus are visible.** They were handed to the custom title bar, which never drew them, so
  File, View, Logic, Develop, Compare, Claude and Help were missing in every build since 0.2.0.
  They are now an ordinary menu bar across the top of the window, under the title.

## 0.5.2 - a full menu

- **Every action is on the menu bar**, not just on a tab's toolbar or a key. New menus: **Logic**
  (edit this routine, discard edits, show original, ladder or text, ask Claude to explain),
  **Develop** (each New..., From template, delete, clear all drafts, History, Changes vs project,
  export, write into a project copy), **Compare** (moved from File, plus swap, show all, use the
  other version, ask Claude) and **Claude** (panel, new chat, stop, Claude's drafts, Claude Code
  sign-in and locate, API key). An item that acts on a tab brings that tab forward.
- **View** gains Filter (Ctrl+F), Clear filter (Esc) and the system view's zoom; **File** gains
  Reopen last export (Ctrl+Shift+O); **Help** gains Keyboard shortcuts.

## 0.5.1 - recent files

- **File > Open recent**: the last ten exports and ten development sets, newest first, numbered
  for the keyboard, with the folder beside each name and the full path as a tip. A file that is
  not there now (a pulled USB stick, an offline share) is dimmed and offers to come off the list;
  Remove missing files and Clear the list tidy it. Kept in %LOCALAPPDATA%\LogicControl\recent.json.
- **Compare with a recent export** and **Add a recent controller to the system view** - the same
  list, one click instead of a file dialog.
- **Ctrl+Shift+O** reopens the last export; **Save development set as** (Ctrl+Shift+S);
  **Show in Explorer** and **Copy path** for the open export.
- A dropped .lcdev opens on the Develop tab, as it does from Open with.

## 0.5.0 - compare exports, with Claude

- **Compare tab** (File > Compare with another export, Ctrl+9): the open project against another
  L5X - a backup, a sister line, a contractor's version. Every difference item by item: data types,
  Add-Ons, modules (address, RPI, keying...), tasks, programs, routines (ladder rung by rung, drawn
  as ladder; structured text line by line) and tags. Narrow it to the controller scope or one
  program, swap the direction, or compare any two routines even when their names differ.
- **Use the other export's version** of any item: it becomes a draft in the Develop tab as one
  revision, and the Logic tab shows the routine with the taken rungs marked - review, change,
  revert or export it like any other edit.
- **Claude reviews the comparison.** "Ask Claude to review" (or "Ask Claude about this" on one
  difference) has Claude read the differences through new tools - compare_summary, compare_item,
  read_other_routine - and say what changes behaviour, what looks unintended, and what to keep.
  Ask it to merge or apply changes and it drafts them against the open project. In VS Code,
  open_comparison opens the second export.

## 0.4.3 - changes drawn as ladder

- **History and Changes vs project draw rungs as ladder.** Each changed rung is drawn with its
  label (Rung 3 before / Rung 3 after), its comment, and a green or red bar for added or removed;
  unchanged rungs around a change are drawn for context. Ladder / Text switches back to the
  neutral-text listing. Data type members, tags and settings stay as text.

## 0.4.2 - easier-to-read answers, a panel that fits

- **Answers are structured.** The Claude panel now draws headings, bullet and numbered lists,
  bold and `code`, and markdown tables as real tables. Claude is told to lead with the answer, keep
  paragraphs short, and put lists of tags, modules, rungs or findings in tables.
- **Rungs are drawn as ladder by default** wherever they appear - in a code block, on a line of
  their own, after a "Rung 3:" label, or quoted inside a sentence. A comment above a rung becomes
  its caption (where it is and what it does); its neutral text is one click away to copy. Claude
  is told to show rungs rather than describe them, old and new side by side for a change.
- **The panel no longer runs off the right edge.** It shrinks to fit the window (the navigator
  narrows before the tabs do), and wide rungs and tables scroll sideways inside the chat instead
  of being cut off. A Copy button under each answer copies it as text.

## 0.4.1 - Claude on your Claude plan

- **The Claude panel runs on your Claude plan.** It now drives your own Claude Code (signed in
  with your Claude subscription) in the background, so no API key or credits are needed. Claude's
  tools still run in the open window - it reads the project on screen and its drafts land in the
  Develop tab as it works. The panel finds Claude Code, says if it needs installing or signing in,
  and opens the sign-in. An API key is still an option in the panel's list.

## 0.4.0 - edit in place with a revision history, the system view, more findings

- **Edit a routine in place.** Edit on the Logic tab (or double-click a rung) opens the routine in
  the Develop tab; the Logic tab then draws your version with every rung marked - green added,
  amber changed, faded removed - and the project's text on hover. Show original flips back;
  Discard edits drops the draft. Findings and cross-references still land on the right rung.
- **Revision history.** Every step of the work is a revision: adding, deleting, generating, each
  change Claude makes, a revert - and typing, in bursts per draft. History (Develop tab) lists them
  newest first, shows what each one changed rung by rung, what has changed since, or what the
  drafts change in the open project, and goes back to any revision. A revert is itself a revision,
  so it can be undone. The history is saved in the .lcdev file, also by `--mcp`.
- **Changes vs project**: the whole set of drafts against the open project before exporting.
- **System tab**: the controller drawn as a system - controller, bridges, devices - with I/O
  connections, produced/consumed tags and messages as coloured links. Add the other controllers'
  exports and they are joined into one plant, with six new checks only the join can make
  (LC-PLT-001..006: consumed tag nobody produces, RPI outside the producer's range, type mismatch,
  too many consumers, a message to a tag that is not there, two owners of one device).
- **Findings open their rung**: every rung or routine in the Where column is a link; double-click a
  finding or a cross-reference row to open the Logic tab on it.
- **Five new findings**: RPI slower than the periodic task reading it (LC-HW-006), a GSV status
  nobody reads (LC-COM-003), a message whose .DN/.ER nothing checks (LC-MSG-003), unused data types
  and Add-Ons (LC-LOG-009), a tag written from two tasks (LC-LOG-010).
- **Generic Ethernet modules** as drafts: new, or Edit module... on the Hardware tab; checked
  (parent port, address clashes, sizes) and written into a project copy.
- Warnings are errors in shipping code.

## 0.3.0 - Claude in LogicControl

- Claude assistant panel (Ctrl+Shift+A, or the Claude button): ask about the open project and get
  logic drafted. Claude reads routines, tags, cross-references, hardware, communications and
  findings through LogicControl's tools, and writes data types, tags, routines and AOIs into the
  Develop tab, where the checker reviews them. Rungs in answers are drawn as ladder.
- Answers stream; every tool call is listed and can be expanded; Stop, New chat, model choice
  (Sonnet, Opus, Haiku), token count.
- Uses an Anthropic API key, stored encrypted for the Windows user (or ANTHROPIC_API_KEY).
- "Ask Claude" on the Logic tab explains the routine on screen.
- `LogicControl.exe --mcp` serves the same tools to Claude in VS Code or the Claude desktop app,
  on your Claude plan with no API key; drafts land in a .lcdev file the app opens.

## 0.2.0 - ladder, writing logic, and an installer

- Logic tab draws ladder: rails, contacts, coils, instruction boxes with named operands, nested
  branches, outputs against the right rail. AOI calls show their parameter names. Click an
  operand to open its tag; Ctrl+L switches to the neutral text.
- New Develop tab: draft UDTs, AOIs, programs, ladder routines and tags; paste member and tag lists
  from Excel; every rung drawn and checked as it is typed.
- Templates: motor starter (rungs or AOI), two-position valve, latched alarm, analog input,
  heartbeat - for a list or range of instances.
- Edit a copy of any routine or AOI in the open project.
- Export Studio 5000 import files (data type, AOI, program, routine) with their context, or write
  the drafts into a copy of a whole-controller export.
- Development sets save as .lcdev.
- Packaging as NetControl: icon, per-user Inno Setup installer, GitHub release workflow, in-app
  update check and self-update.

## 0.1.0 - first cut (not released)

- L5X reader: controller, modules, ports, connections, UDTs, AOIs, tags (alias, produced,
  consumed, MESSAGE), programs, routines (ladder, ST; FBD/SFC counted), tasks.
- Analysis: cross-reference with Logix scoping, I/O tree, communications map, 15 findings rules.
- WPF shell in the family design system (11 themes, 6 accents, 3 densities; default Violet).
