# LogicControl

Reads a Rockwell Studio 5000 L5X export and shows the controller as a system - and writes logic
back as L5X for Studio 5000 to import.

**Reading**

- **Hardware** - the I/O tree rebuilt with slots, IP addresses, revisions, keying and RPIs.
- **Communications** - owned I/O connections, produced and consumed tags, every MSG with where its
  path ends and which rung fires it, and GSV module-status reads.
- **Tags** - every tag with read/write counts and a cross-reference to each rung or ST line.
- **Logic** - ladder drawn with rails, contacts, coils, boxes and branches (or the neutral text,
  Ctrl+L). Tag descriptions sit on the
  rungs (Ctrl+D). Click an operand to list every use of it under
  the ladder, Ctrl+click for the rung that writes it, a JSR or Add-On to step into it; Back,
  Forward and Ctrl+G get around. Every routine you open keeps
  its own tab. Double-click a rung to edit it on the
  drawing: pick a contact or a gap, add instructions and branches there, type tags in place with
  names suggested as you type; Ctrl+H replaces a tag across a rung or routine. **Test** (Ctrl+T)
  runs the logic on your PC with your edits in it: toggle bits, type values, force, watch, and see
  power on the rungs. It is a simulation of ladder, not of a controller: no I/O, and what it cannot
  run it marks. **Why is this off?** (right-click a bit, or Shift+F12) lists what holds it off, rung
  by rung, back to the inputs and values it comes down to - by the test's values, or by those saved
  in the export.
- **System** - the controller drawn as a system: bridges, devices and every link, coloured by kind.
  Add the other controllers' exports and they join into one plant, checked across controllers:
  consumed tags nobody produces, type and RPI mismatches, messages to tags that are not there, two
  controllers owning one device.
- **Findings** - duplicate IPs, inhibited modules, consumed tags from nowhere, messages nothing
  fires or checks, double coils, tags written from two tasks, RPIs slower than the task reading
  them, unscheduled programs, uncalled routines, undeclared tags and more. Click a finding's rung
  to open it.
- **Alarms** - every alarm the project raises by its house conventions, not ALMD/ALMA: the GUI's
  alarm table (`AlarmActive` bits, 16 a word, text in the bit descriptions) and diagnostic calls
  (`JSR(zZ999_Diagnostics,...,kAlarm[N],...)`, text and remedy in the rung comment). Each with
  what makes it come on, whether it is momentary, held until reset, latched or switched off, and
  what resets it. Flags alarm texts nothing sets, alarms set with no text, and numbers that do not
  match. *File > Export alarm list* writes it to Excel.

**Comparing** (the Compare tab)

- The open project against another export - a backup, another line, a contractor's version: every
  difference in data types, Add-Ons, modules, tasks, programs, routines and tags, rungs drawn as
  ladder. Any two routines can be compared, even with different names.
- Take the other version of anything into the Develop tab as a draft, or have Claude review the
  differences and draft a merge.

**Writing** (the Develop tab)

- Draft **data types**, **Add-On Instructions**, **programs**, **ladder routines** and **tags** -
  or paste a member or tag list straight out of Excel.
- **Generate** from templates: motor starter (as rungs or as an AOI), two-position valve, latched
  alarm, analog input, heartbeat - one UDT, a tag per instance, the rungs for each.
- **Edit in place** any routine or AOI in the open project: the Logic tab shows your version with
  every added, changed and removed rung marked, against the project's own.
- **History**: every step is a revision - yours, Claude's, a template's - with what it changed,
  rung by rung. Go back to any of them; going back is itself a step, so it can be undone. Compare
  all the drafts with the open project before exporting.
- **Generic Ethernet modules**: draft a new one or change one in the project, written into a
  project copy.
- Every rung is drawn as it is typed and **checked** against the instruction set, the operand
  counts, and the tags, members and AOIs the project and the drafts declare.
- **Export import files** - one L5X per item, numbered in import order, with what each needs
  carried as context - or **write into a copy of the project** and open that in Studio 5000.
- Save the drafts as a `.lcdev` file and carry on later.

**Claude** (the assistant panel, Ctrl+Shift+A)

- Ask about the open project - "why doesn't M101 start?", "what talks to the robot PLC?", "review
  the findings" - and Claude reads the routines, tags, cross-references and comms to answer, citing
  Program/Routine rung numbers.
- Ask for logic - "add a jam timer to every conveyor" - and Claude drafts the tags, UDTs, rungs or
  AOIs into the Develop tab, checked like anything typed by hand, for you to review and export.
- Runs on **your Claude plan**: the panel drives your own [Claude Code](https://code.claude.com/docs/en/setup)
  in the background (install it once and sign in; the panel walks you through it), so no API key
  or credits are needed. Or pick **API key** in the panel to use the API directly, billed per use.
  Project details Claude reads are sent to Anthropic to answer either way.

**Or use Claude in VS Code** with your own Claude plan: LogicControl is also an MCP server.

```
claude mcp add logiccontrol -- "%LOCALAPPDATA%\Programs\LogicControl\LogicControl.exe" --mcp
```

Then ask Claude to open an export (or pass its path after `--mcp`). Drafts are saved to
`Documents\LogicControl\Claude drafts.lcdev` (`--drafts <file>` to change it); open that file in
LogicControl to review and export.

It never connects to a controller. Everything it writes goes through Studio 5000's import and
verify, and a person, before it gets near one.

## Getting an L5X

Studio 5000: **File > Save As**, set the type to **Logix Designer XML File (*.L5X)**. The .ACD
project file is Rockwell's own binary format and is not read directly.

## Getting what LogicControl wrote into Studio 5000

- **Import files** (Export import files...): in Studio 5000's Controller Organizer, right-click
  where each belongs and use its Import command - *Data Types > User-Defined* for a data type,
  *Add-On Instructions* for an AOI, a task for a program, a program for a routine. Do them in the
  files' number order; the import dialog shows what each file creates or overwrites.
- **Project copy** (Write into project copy...): needs a whole-controller export open. Studio 5000
  *File > Open*, type L5X, picks the file and builds a new .ACD from it.
- **Open project** (Write into open project...): writes the drafts into the open export itself, and
  Claude can do the same from the assistant panel.
  - A backup is taken first and checked byte for byte, in %LOCALAPPDATA%\LogicControl\backups.
  - The written file is read back before it replaces the export.
  - Ask Claude to list or restore a backup to undo a write.
  - Refused for safety programs and for files on a network share.
  - Only the L5X changes; open or import it in Studio 5000 as above.

## Install

Download `LogicControl-Setup-<version>.exe` from the
[latest release](https://github.com/Robbuie/LogicControl/releases/latest) - a per-user install, no
administrator prompt - or the loose `LogicControl.exe` to run from anywhere. The app tells you when
a newer build is published and updates itself from the status bar.

## Build

```
dotnet build LogicControl.slnx
dotnet test LogicControl.slnx
```

Releases are built by GitHub Actions on a tag - see [RELEASING.md](RELEASING.md).
