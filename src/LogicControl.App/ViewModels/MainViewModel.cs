using System.IO;
using System.Net.Http;
using System.Globalization;
using LogicControl.App.Composition;
using LogicControl.App.ViewModels.Assistant;
using LogicControl.App.ViewModels.Develop;
using LogicControl.Core.Analysis;
using LogicControl.Core.Assistant;
using LogicControl.Core.Authoring;
using LogicControl.Core.L5x;
using LogicControl.Core.Model;

namespace LogicControl.App.ViewModels;

/// <summary>
/// The main window's state: the opened export, every grid's rows, the navigator, the filter.
///
/// <para>Free of WPF types on purpose, the way NetControl's view models are: everything here can
/// be built and checked by a test with no window and no message pump. Opening a file is the one
/// thing that touches a disk, and it runs on the thread pool so a 40 MB export never freezes the
/// window - the await brings the result back on whatever context called it, which in the app is
/// the UI thread.</para>
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    public const int OverviewTab = 0;
    public const int HardwareTab = 1;
    public const int CommsTab = 2;
    public const int SystemTab = 3;
    public const int TagsTab = 4;
    public const int LogicTab = 5;
    public const int FindingsTab = 6;
    public const int DevelopTab = 7;
    public const int CompareTab = 8;
    public const int SearchTab = 9;
    public const int AlarmsTab = 10;

    private ProjectAnalysis? _analysis;
    private string? _filePath;
    private string? _opening;
    private bool _isBusy;
    private string? _error;
    private string _filter = string.Empty;
    private int _selectedTab;
    private OverviewViewModel? _overview;
    private RoutineViewModel? _routine;
    private TagRowViewModel? _selectedTag;
    private HardwareRowViewModel? _selectedModule;
    private NavNodeViewModel? _selectedNode;
    private bool _showLadder = true;
    private bool _showNavigator = true;
    private bool _developing;
    private bool _showOriginal;
    private string? _updateStatus;

    private IReadOnlyList<HardwareRowViewModel> _allHardware = [];
    private IReadOnlyList<CommRowViewModel> _allComms = [];
    private IReadOnlyList<TagRowViewModel> _allTags = [];
    private IReadOnlyList<FindingRowViewModel> _allFindings = [];

    /// <param name="keys">Where the assistant's API key is kept: DPAPI in the app, memory by default.</param>
    /// <param name="handler">An HTTP handler for the assistant - a scripted one in tests.</param>
    /// <param name="model">The assistant's model, as last chosen.</param>
    /// <param name="backend">The assistant's back end as last chosen; null picks one (see AssistantViewModel).</param>
    /// <param name="claudeCode">Where and how to run Claude Code - the app's real one, or a test's.</param>
    /// <param name="recent">The recent-files list: recent.json in the app, memory by default.</param>
    /// <param name="fileBackups">Where files Claude changes are backed up, with the journal that undoes them.</param>
    /// <param name="chats">The Claude panel's past chats: %LOCALAPPDATA%\LogicControl\chats in the app, memory by default.</param>
    public MainViewModel(
        IApiKeyStore? keys = null, Func<HttpMessageHandler?>? handler = null, string? model = null,
        AssistantBackend? backend = null, ClaudeCodeEnvironment? claudeCode = null, RecentFiles? recent = null,
        AcceptedFindings? accepted = null, ProjectMemory? memory = null, ProjectBackups? backups = null,
        ChatHistory? chats = null, string? fileBackups = null)
    {
        // The app gives the real folder; tests and anything else back up into the temp folder.
        Backups = backups ?? new ProjectBackups(Path.Combine(Path.GetTempPath(), "LogicControl", "backups"));
        Recent = recent ?? new RecentFiles();
        Accepted = accepted ?? new AcceptedFindings();

        // Before the assistant: its tool table offers the memory tools only when there is a memory.
        Memory = memory ?? new ProjectMemory(null);
        Chats = chats ?? new ChatHistory(null);

        // Before the assistant too: its tool table offers the file tools only when there are files.
        Files = new WorkspaceFiles(
            () => [Workspace.Folder, _filePath is null ? null : Path.GetDirectoryName(_filePath)],
            fileBackups ?? Path.Combine(Path.GetTempPath(), "LogicControl", "backups", "files"));
        SystemView = new SystemViewModel(this);
        Compare = new CompareViewModel(this);
        Assistant = new AssistantViewModel(this, keys ?? new MemoryKeyStore(), handler, model, backend, claudeCode);
        Assistant.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AssistantViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(ShowWorkspace));
                OnPropertyChanged(nameof(IsEmpty));

                // Showing or hiding a pane asks for the layout with or without it, so a
                // maximized pane goes back first - otherwise the toggle would change nothing
                // that can be seen.
                MaximizedPane = WorkspacePane.None;
            }
        };

        ReloadCommand = new RelayCommand(() => _ = ReloadAsync(), () => _filePath is not null && !_isBusy);
        CloseCommand = new RelayCommand(Close, () => _analysis is not null);
        ClearFilterCommand = new RelayCommand(() => Filter = string.Empty);
        ShowOperandCommand = new RelayParameterCommand(o => ShowOperand(o as string), o => o is string { Length: > 0 });
        Search = new SearchViewModel(() => _analysis);
        Alarms = new AlarmsViewModel(() => _analysis);
        OpenSiteCommand = new RelayParameterCommand(o => OpenSite(o), o => SiteOf(o) is not null);
        StartDevelopingCommand = new RelayCommand(StartDeveloping);
        EditRoutineCommand = new RelayCommand(() => EditRung(null), CanEditRoutine);
        EditModuleCommand = new RelayParameterCommand(
            o =>
            {
                if ((o as HardwareRowViewModel ?? _selectedModule) is { CanDraft: true } row && Develop.EditCopyOf(row.Node.Module))
                {
                    StartDeveloping();
                }
            },
            o => (o as HardwareRowViewModel ?? _selectedModule) is { CanDraft: true });
        EditRungCommand = new RelayParameterCommand(o => EditRung(o as LogicLineViewModel), _ => CanEditRoutine());
        DiscardEditsCommand = new RelayCommand(
            () =>
            {
                if (_routine?.Routine is { } r)
                {
                    Develop.DiscardEdits(r);
                }
            },
            () => _routine?.IsEdited == true);
        BuildLogicCommands();
        Develop.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DevelopViewModel.Title))
            {
                OnPropertyChanged(nameof(DevelopHeader));
            }
        };

        // A development set goes on the recent list when it is opened or saved under a name.
        Develop.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DevelopViewModel.FilePath) && Develop.FilePath is { } set)
            {
                Recent.Add(set, RecentKind.DevelopmentSet);
            }
        };

        // The Logic tab shows an edited routine as the draft has it, so it follows every change.
        // A test runs the drafts, so it takes them on first and the routine is drawn with its state.
        Develop.Edited += (_, _) => ShowEdits();
        Develop.Revised += (_, _) => ShowEdits();
    }

    // ------------------------------------------------------------------ state

    public ProjectAnalysis? Analysis => _analysis;

    public bool HasProject => _analysis is not null;

    public bool IsEmpty => _analysis is null && !_isBusy && !_developing && !Assistant.IsOpen;

    /// <summary>The tabs are on screen: a project is open, or drafts are being written without one.</summary>
    public bool ShowWorkspace => _analysis is not null || _developing || Assistant.IsOpen;

    /// <summary>The Claude panel on the right of the window.</summary>
    public AssistantViewModel Assistant { get; }

    /// <summary>The System tab: the controller drawn as a system, and the plant when more are added.</summary>
    public SystemViewModel SystemView { get; }

    /// <summary>The Compare tab: the open project against another export.</summary>
    public CompareViewModel Compare { get; }

    /// <summary>The Develop tab: drafts, their editors, checks and exports.</summary>
    public DevelopViewModel Develop { get; } = new();

    /// <summary>
    /// Files opened lately - File &gt; Open recent. Every export read successfully (opened, compared
    /// with, or added to the system view) and every development set opened or saved goes on it.
    /// </summary>
    public RecentFiles Recent { get; }

    /// <summary>The status bar's update line - only set when a newer build is published. Click it to update.</summary>
    public string? UpdateStatus
    {
        get => _updateStatus;
        set => SetProperty(ref _updateStatus, value);
    }

    public string DevelopHeader => Develop.IsDirty ? "Develop *" : "Develop";

    /// <summary>Opens the Develop tab - with or without a project open.</summary>
    public RelayCommand StartDevelopingCommand { get; }

    /// <summary>
    /// Edits the routine on the Logic tab in place: a draft of the same name replaces it on export
    /// or merge, and the Logic tab shows the draft with every changed rung marked.
    /// </summary>
    public RelayCommand EditRoutineCommand { get; }

    /// <summary>Drafts a change to a Generic Ethernet module - its RPI, sizes, address - in the Develop tab.</summary>
    public RelayParameterCommand EditModuleCommand { get; }

    /// <summary>Opens the Develop tab's editor at one rung. The Logic tab edits in place: <see cref="EditHereCommand"/>.</summary>
    public RelayParameterCommand EditRungCommand { get; }

    /// <summary>Drops the draft that edits the routine on screen. The history keeps it.</summary>
    public RelayCommand DiscardEditsCommand { get; }

    /// <summary>The Logic tab shows the project's own routine even while it is being edited.</summary>
    public bool ShowOriginal
    {
        get => _showOriginal;
        set
        {
            if (SetProperty(ref _showOriginal, value))
            {
                RefreshRoutine(force: true);
            }
        }
    }

    /// <summary>The routine on screen has a draft editing it (whether or not the original is being shown).</summary>
    public bool RoutineHasEdits => _routine is not null && Develop.EditOf(_routine.Routine) is not null;

    private bool CanEditRoutine() =>
        _routine is { Routine.IsProtected: false } rv
        && (rv.Routine.Language == RoutineLanguage.Ladder || rv.Routine.OwnerIsAoi);

    private void EditRung(LogicLineViewModel? line)
    {
        if (_routine?.Routine is not { } r)
        {
            return;
        }

        int? at = line is { IsRemoved: false } ? line.Location : null;
        Develop.Edit(r, at);
        StartDeveloping();
    }

    /// <summary>The routine as the Logic tab should draw it: the project's, or the draft that edits it.</summary>
    private RoutineViewModel ViewOf(RoutineInfo routine) =>
        new(routine, _analysis?.Project.AddOnInstructions, _showOriginal ? null : Develop.EditOf(routine));

    private void ShowEdits()
    {
        Test.DraftsChanged();
        Trace.DraftsChanged();
        RefreshRoutine();
        RefreshDescriptions();
    }

    private void RefreshRoutine(bool force = false)
    {
        if (_routine is not { } shown)
        {
            return;
        }

        bool edited = !_showOriginal && Develop.EditOf(shown.Routine) is not null;
        if (force || edited || shown.IsEdited)
        {
            int? marked = SelectedLine?.ProjectLocation;
            Routine = ViewOf(shown.Routine);
            _routine!.Highlight(marked);
            ReattachRungEdit();
        }

        OnPropertyChanged(nameof(RoutineHasEdits));
    }

    public void StartDeveloping()
    {
        _developing = true;
        SelectedTab = DevelopTab;
        OnPropertyChanged(nameof(ShowWorkspace));
        OnPropertyChanged(nameof(IsEmpty));
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
                ReloadCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Why the last open failed, in words for the person who picked the file. Null when it did not.</summary>
    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    public string? FilePath => _filePath;

    public string Title => _filePath is null ? "LogicControl" : $"LogicControl - {Path.GetFileName(_filePath)}";

    public string StatusText
    {
        get
        {
            if (_isBusy)
            {
                return $"Reading {Path.GetFileName(_opening)}...";
            }

            if (_analysis is not { } a)
            {
                return "Open a Studio 5000 L5X export to begin.";
            }

            return string.Join("   ·   ", new[]
            {
                a.Project.SourcePath,
                $"{a.Project.Modules.Count} modules",
                $"{a.TagCount.ToString("N0", CultureInfo.InvariantCulture)} tags",
                $"{a.RungCount.ToString("N0", CultureInfo.InvariantCulture)} rungs",
                $"read in {a.Elapsed.TotalMilliseconds.ToString("N0", CultureInfo.InvariantCulture)} ms",
            });
        }
    }

    public int SelectedTab
    {
        get => _selectedTab;
        set => SetProperty(ref _selectedTab, value);
    }

    /// <summary>Narrows every grid to rows containing this text, ignoring case.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public OverviewViewModel? Overview
    {
        get => _overview;
        private set => SetProperty(ref _overview, value);
    }

    public IReadOnlyList<NavNodeViewModel> Navigator { get; private set; } = [];

    public IReadOnlyList<HardwareRowViewModel> Hardware { get; private set; } = [];

    public IReadOnlyList<CommRowViewModel> Communications { get; private set; } = [];

    public IReadOnlyList<TagRowViewModel> Tags { get; private set; } = [];

    public IReadOnlyList<FindingRowViewModel> Findings { get; private set; } = [];

    /// <summary>Tab headers carry their counts, so a filter that empties a tab is visible from the others.</summary>
    public string HardwareHeader => $"Hardware  {Hardware.Count}";

    public string CommsHeader => $"Communications  {Communications.Count}";

    public string TagsHeader => $"Tags  {Tags.Count}";

    public string FindingsHeader => $"Findings  {Findings.Count(f => !f.IsAccepted)}";

    /// <summary>Findings accepted for this controller, kept between runs.</summary>
    public AcceptedFindings Accepted { get; }

    /// <summary>What the assistant remembers per controller and program between chats. In memory only unless the app gives it a folder.</summary>
    public ProjectMemory Memory { get; }

    /// <summary>The Claude panel's past chats, to pick one up again. In memory only unless the app gives it a folder.</summary>
    public ChatHistory Chats { get; }

    /// <summary>
    /// The folder of exports Claude can read beside the open project, like a folder opened in VS Code:
    /// a subfolder per line, an export per zone controller. Read only.
    /// </summary>
    public ExportWorkspace Workspace { get; } = new();

    /// <summary>The workspace folder, or null. Setting it raises <see cref="WorkspaceFolderChanged"/> so the window can remember it.</summary>
    public string? WorkspaceFolder
    {
        get => Workspace.Folder;
        set
        {
            string? before = Workspace.Folder;
            Workspace.Folder = value is { Length: > 0 } && Directory.Exists(value) ? value : null;
            if (!string.Equals(before, Workspace.Folder, StringComparison.OrdinalIgnoreCase))
            {
                OnPropertyChanged(nameof(WorkspaceFolder));
                OnPropertyChanged(nameof(HasWorkspaceFolder));
                RefreshWorkspaceFolder();
                WorkspaceFolderChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool HasWorkspaceFolder => Workspace.Folder is not null;

    /// <summary>
    /// What Claude may write: files in the workspace folder and the open export's folder, each
    /// backed up and journalled so it can be undone (%LOCALAPPDATA%\LogicControl\backups\files).
    /// </summary>
    public WorkspaceFiles Files { get; }

    /// <summary>The Claude panel's line about the folder: which, and how many lines and exports.</summary>
    public string WorkspaceFolderText { get; private set; } = "No folder - Claude reads the open project (and a comparison) only.";

    /// <summary>Counts the folder's exports again for <see cref="WorkspaceFolderText"/>.</summary>
    public void RefreshWorkspaceFolder()
    {
        if (Workspace.Folder is not { } folder)
        {
            WorkspaceFolderText = "No folder - Claude reads the open project (and a comparison) only.";
        }
        else
        {
            IReadOnlyList<WorkspaceExport> exports = Workspace.Exports();
            int lines = exports.Select(x => x.Line).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            WorkspaceFolderText = $"Folder {Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar))}: {exports.Count}{(Workspace.Truncated ? "+" : string.Empty)} export(s)"
                + (lines > 0 ? $" in {lines} line(s)" : string.Empty);
        }

        OnPropertyChanged(nameof(WorkspaceFolderText));
    }

    public event EventHandler? WorkspaceFolderChanged;

    private bool _showAccepted;

    /// <summary>Accepted findings are left out of the list unless this is on.</summary>
    public bool ShowAccepted
    {
        get => _showAccepted;
        set
        {
            if (SetProperty(ref _showAccepted, value))
            {
                ApplyFilter();
            }
        }
    }

    /// <summary>"Show accepted (3)" - how many are hidden.</summary>
    public string ShowAcceptedText => $"Show accepted ({_allFindings.Count(f => f.IsAccepted)})";

    private void Accept(FindingRowViewModel row, bool accepted)
    {
        if (_analysis is { } analysis)
        {
            Accepted.Set(analysis.Project.Controller.Name, row.Finding, accepted);
        }

        ApplyFilter();
    }

    public RoutineViewModel? Routine
    {
        get => _routine;
        private set
        {
            if (SetProperty(ref _routine, value))
            {
                OnRoutineChanged();
                OnPropertyChanged(nameof(HasRoutine));
                OnPropertyChanged(nameof(LadderVisible));
                OnPropertyChanged(nameof(TextVisible));
                OnPropertyChanged(nameof(RoutineHasEdits));
                EditRoutineCommand.NotifyCanExecuteChanged();
                EditRungCommand.NotifyCanExecuteChanged();
                DiscardEditsCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>A routine is on the Logic tab - what the Logic menu's Ask Claude needs.</summary>
    public bool HasRoutine => _routine is not null;

    public TagRowViewModel? SelectedTag
    {
        get => _selectedTag;
        set => SetProperty(ref _selectedTag, value);
    }

    public HardwareRowViewModel? SelectedModule
    {
        get => _selectedModule;
        set
        {
            if (SetProperty(ref _selectedModule, value))
            {
                EditModuleCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>The navigator's selection. Setting it opens what it points at.</summary>
    public NavNodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value) && value is not null)
            {
                Navigate(value);
            }
        }
    }

    /// <summary>
    /// Ladder drawn with rails, contacts, coils and boxes (true), or the neutral text Studio 5000
    /// stores (false). Ladder by default; the text is still a click away for copying a rung.
    /// </summary>
    public bool ShowLadder
    {
        get => _showLadder;
        set
        {
            if (SetProperty(ref _showLadder, value))
            {
                OnPropertyChanged(nameof(ShowText));
                OnPropertyChanged(nameof(LadderVisible));
                OnPropertyChanged(nameof(TextVisible));
            }
        }
    }

    /// <summary>
    /// The Controller Organizer on the left. Hide it to give the tabs - a comparison's two panes
    /// above all - the whole width; the window keeps the width it had for when it comes back.
    /// </summary>
    public bool ShowNavigator
    {
        get => _showNavigator;
        set
        {
            if (SetProperty(ref _showNavigator, value))
            {
                // As for the Claude panel: showing or hiding it restores the normal layout.
                MaximizedPane = WorkspacePane.None;
            }
        }
    }

    private WorkspacePane _maximizedPane;

    /// <summary>
    /// The pane that fills the whole workspace, or <see cref="WorkspacePane.None"/> for the normal
    /// layout. A view state only: the widths the panes had are kept by the window, untouched, so
    /// restoring brings back exactly the layout there was.
    /// </summary>
    public WorkspacePane MaximizedPane
    {
        get => _maximizedPane;
        set
        {
            if (SetProperty(ref _maximizedPane, value))
            {
                OnPropertyChanged(nameof(IsPaneMaximized));
            }
        }
    }

    /// <summary>Some pane fills the workspace - the toolbar's Restore button shows.</summary>
    public bool IsPaneMaximized => _maximizedPane != WorkspacePane.None;

    /// <summary>
    /// Maximizes a pane, or restores the layout when that pane is already maximized. A hidden
    /// pane is shown first, so asking to maximize it never maximizes nothing.
    /// </summary>
    public void ToggleMaximized(WorkspacePane pane)
    {
        if (pane == WorkspacePane.None || _maximizedPane == pane)
        {
            MaximizedPane = WorkspacePane.None;
            return;
        }

        if (pane == WorkspacePane.Organizer)
        {
            ShowNavigator = true;
        }
        else if (pane == WorkspacePane.Assistant)
        {
            Assistant.IsOpen = true;
        }

        MaximizedPane = pane;
    }

    /// <summary>The drawn view is on screen: ladder chosen and the open routine is ladder.</summary>
    public bool LadderVisible => _showLadder && _routine?.IsLadder == true;

    /// <summary>The text view is on screen: chosen, or the routine is ST and cannot be drawn.</summary>
    public bool TextVisible => !LadderVisible;

    public bool ShowText
    {
        get => !_showLadder;
        set => ShowLadder = !value;
    }

    /// <summary>
    /// Opens a routine at a rung: a <see cref="FindingSite"/>, a finding row (its first site) or a
    /// cross-reference row. What the findings list's links and a double-click on a use run.
    /// </summary>
    public RelayParameterCommand OpenSiteCommand { get; }

    /// <summary>The Search tab.</summary>
    public SearchViewModel Search { get; }

    /// <summary>The Alarms tab: the alarm table and diagnostic calls, by the project's conventions.</summary>
    public AlarmsViewModel Alarms { get; }

    /// <summary>
    /// Raised after <see cref="OpenSite"/> has put a routine on the Logic tab: the index in
    /// <see cref="RoutineViewModel.Lines"/> to scroll into view. The window does the scrolling.
    /// </summary>
    public event EventHandler<int>? LineFocusRequested;

    /// <summary>Opens the tag an operand names on the Tags tab - "Show in Tags" on a rung's right-click menu.</summary>
    public RelayParameterCommand ShowOperandCommand { get; }

    public RelayCommand ReloadCommand { get; }

    public RelayCommand CloseCommand { get; }

    public RelayCommand ClearFilterCommand { get; }

    // ------------------------------------------------------------------ actions

    /// <summary>Reads and analyses <paramref name="path"/> off the UI thread. Never throws.</summary>
    public async Task OpenAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // The file being opened is not the file on screen until it has been read: a failed open
        // leaves the previous project, its title and its path exactly as they were.
        _opening = path;
        Error = null;
        IsBusy = true;
        RaiseAll();

        try
        {
            ProjectAnalysis analysis = await Task.Run(() => ProjectAnalysis.Open(path)).ConfigureAwait(true);
            _filePath = path;
            Load(analysis);
            Recent.Add(path, RecentKind.Export);
        }
        catch (L5xFormatException ex)
        {
            Error = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"Could not read {path}: {ex.Message}";
        }
        finally
        {
            _opening = null;
            IsBusy = false;
            RaiseAll();
        }
    }

    /// <summary>Raised when a project has been read and is about to be shown - the window logs its size.</summary>
    public event EventHandler<ProjectAnalysis>? ProjectLoaded;

    private void Loading(ProjectAnalysis analysis) => ProjectLoaded?.Invoke(this, analysis);

    public Task ReloadAsync() => _filePath is null ? Task.CompletedTask : OpenAsync(_filePath);

    /// <summary>Where the open export is backed up before LogicControl writes into it.</summary>
    public ProjectBackups Backups { get; }

    /// <summary>
    /// Writes the Develop tab's drafts into the open export itself - a checked backup first, see
    /// <see cref="ProjectWriter"/> - and shows the result. Throws with the reason when it cannot;
    /// the export is then unchanged.
    /// </summary>
    public ApplyResult ApplyDraftsToProject()
    {
        string path = _analysis is not null && _filePath is not null ? _filePath : throw new InvalidOperationException("Open a whole-controller export first.");
        Develop.CommitPending();
        ApplyResult result = ProjectWriter.Apply(path, Develop.Set, Backups);
        ShowAgain(path);
        Develop.Message = $"Wrote the drafts into {Path.GetFileName(path)}. Backup of the file as it was: {result.Backup.Path}. "
            + "Open or import it in Studio 5000 for the change to reach the .ACD.";
        return result;
    }

    /// <summary>Backups of the open export, newest first.</summary>
    public IReadOnlyList<ProjectBackup> ListBackups() => _filePath is null ? [] : Backups.List(_filePath);

    /// <summary>Puts <paramref name="backup"/> back over the open export (what is there is backed up first) and shows it.</summary>
    public ProjectBackup RestoreBackup(ProjectBackup backup)
    {
        string path = _filePath ?? throw new InvalidOperationException("No export is open.");
        ProjectBackup undo = Backups.Restore(path, backup);
        ShowAgain(path);
        return undo;
    }

    /// <summary>Reads the export again at once - the next tool call must see what was just written.</summary>
    private void ShowAgain(string path)
    {
        Load(ProjectAnalysis.Open(path));
        RaiseAll();
    }

    /// <summary>Shows an analysis that has already been built - what <see cref="OpenAsync"/> ends with.</summary>
    public void Load(ProjectAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        Loading(analysis);
        KeepRungEdit();
        Search.Clear();

        _analysis = analysis;
        _filePath ??= analysis.Project.SourcePath;
        ResetNavigation(analysis);
        Develop.AttachProject(analysis.Project);

        // Findings by subject, so a module's row and a routine's node can show their worst one.
        ILookup<string, Finding> bySubject = analysis.Findings.ToLookup(f => f.Subject, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, ModuleInfo> modules = analysis.Project.Modules
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        _allHardware = analysis.Hardware
            .SelectMany(r => r.SelfAndDescendants())
            .Select(n => new HardwareRowViewModel(
                n,
                FindingsFor(n.Module, bySubject),
                analysis.CrossReference.ModuleTagUses.TryGetValue(ModuleTags.PrefixOf(n.Module, modules), out int uses) ? uses : 0))
            .ToList();

        _allComms = analysis.Communications.Select(c => new CommRowViewModel(c)).ToList();

        _allTags = analysis.Project.AllTags
            .Select(t => new TagRowViewModel(t, analysis.CrossReference.UsesOf(t)))
            .OrderBy(t => t.Tag.Scope is null ? 0 : 1)
            .ThenBy(t => t.Scope, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string controller = analysis.Project.Controller.Name;
        _allFindings = analysis.Findings
            .Select(f => new FindingRowViewModel(f, Accept, Accepted.IsAccepted(controller, f)))
            .ToList();

        Overview = new OverviewViewModel(analysis);
        Navigator = NavigatorBuilder.Build(analysis, bySubject);
        Routine = null;
        SelectedTag = null;
        SelectedModule = null;

        // The one that was on screen, when this is the same controller read again. Otherwise the main
        // routine of the first scheduled program, so the logic tab is never blank.
        OpenRoutineViewModel? left = OpenRoutines.MaxBy(r => r.Used);
        if ((left?.Routine ?? FirstRoutine(analysis.Project)) is { } first)
        {
            Routine = ViewOf(first);
            if (left is not null)
            {
                _routine!.Highlight(left.Location);
                TopLineRequested?.Invoke(this, left.Top);
            }
        }

        ApplyFilter();
        Alarms.Refresh();
        SystemView.Rebuild();
        Compare.Refresh();
        RaiseAll();
    }

    /// <summary>Shows a module on the Hardware tab - what clicking it in the system view does.</summary>
    public void ShowModule(HardwareNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Filter = string.Empty;
        SelectedModule = _allHardware.FirstOrDefault(r => ReferenceEquals(r.Node, node));
        SelectedTab = HardwareTab;
    }

    /// <summary>Hides the error banner. The project on screen, if any, stays.</summary>
    public void DismissError() => Error = null;

    public void Close()
    {
        KeepRungEdit();
        ResetNavigation(null);
        Develop.AttachProject(null);
        _analysis = null;
        _filePath = null;
        _allHardware = [];
        _allComms = [];
        _allTags = [];
        _allFindings = [];
        Search.Clear();
        Overview = null;
        Navigator = [];
        Routine = null;
        SelectedTag = null;
        SelectedModule = null;
        Error = null;
        ApplyFilter();
        Alarms.Refresh();
        SystemView.Rebuild();
        RaiseAll();
    }

    /// <summary>Opens what a navigator node points at, on the tab that shows it.</summary>
    public void Navigate(NavNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        switch (node.Target)
        {
            case RoutineInfo routine:
                Visit(routine, null);
                break;

            case HardwareNode hardware:
                ShowModule(hardware);
                break;

            case AoiInfo aoi when LogicReferences.LogicOf(aoi) is { } logic:
                Visit(logic, null);
                break;

            case string tab when int.TryParse(tab, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index):
                SelectedTab = index;
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Opens the routine a site names on the Logic tab, marks the rung and asks the window to
    /// scroll to it. Returns false when the routine is not in the open project.
    /// </summary>
    public bool OpenSite(object? target)
    {
        if (SiteOf(target) is not { } site || _analysis is null)
        {
            return false;
        }

        RoutineInfo? routine = _analysis.Project.AllRoutines
            .FirstOrDefault(r => string.Equals(r.QualifiedName, site.Routine, StringComparison.OrdinalIgnoreCase));
        if (routine is null)
        {
            return false;
        }

        Visit(routine, site.Location);
        return true;
    }

    private static FindingSite? SiteOf(object? target) => target switch
    {
        FindingSite site => site,
        SearchHit hit => hit.Site,
        FindingRowViewModel row => row.Sites.FirstOrDefault(),
        AlarmRowViewModel alarm => alarm.Sites.FirstOrDefault(),
        TagUseRowViewModel use when use.Use.Routine != "(alias)" => FindingSite.Of(use.Use),
        Core.Logic.TagUse use when use.Routine != "(alias)" => FindingSite.Of(use),
        _ => null,
    };

    /// <summary>
    /// Shows the tag an operand refers to on the Tags tab: <c>Conveyor.Speed[2]</c> opens
    /// <c>Conveyor</c>. A program tag in the routine's own program wins over a controller tag of the
    /// same name, which is how Logix itself resolves it. A literal or an expression with no tag in
    /// it does nothing.
    /// </summary>
    public void ShowOperand(string? operand)
    {
        if (string.IsNullOrWhiteSpace(operand) || _analysis is null)
        {
            return;
        }

        string? name = Core.Logic.TagReference.BaseNames(operand).FirstOrDefault();
        if (name is null)
        {
            return;
        }

        string? owner = _routine?.Routine.Owner;
        TagRowViewModel? row =
            _allTags.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(t.Tag.Scope, owner, StringComparison.OrdinalIgnoreCase))
            ?? _allTags.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase) && t.Tag.Scope is null)
            ?? _allTags.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

        Remember();
        Filter = name;
        SelectedTag = row;
        SelectedTab = TagsTab;
    }

    // ------------------------------------------------------------------ internals

    private void ApplyFilter()
    {
        string f = _filter.Trim();
        bool all = f.Length == 0;
        bool Match(string text) => all || text.Contains(f, StringComparison.OrdinalIgnoreCase);

        Hardware = _allHardware.Where(r => Match(r.SearchText)).ToList();
        Communications = _allComms.Where(r => Match(r.SearchText)).ToList();
        Tags = _allTags.Where(r => Match(r.SearchText)).ToList();
        Findings = _allFindings.Where(r => (_showAccepted || !r.IsAccepted) && Match(r.SearchText)).ToList();

        OnPropertyChanged(nameof(Hardware));
        OnPropertyChanged(nameof(Communications));
        OnPropertyChanged(nameof(Tags));
        OnPropertyChanged(nameof(Findings));
        OnPropertyChanged(nameof(HardwareHeader));
        OnPropertyChanged(nameof(CommsHeader));
        OnPropertyChanged(nameof(TagsHeader));
        OnPropertyChanged(nameof(FindingsHeader));
        OnPropertyChanged(nameof(ShowAcceptedText));
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(Analysis));
        OnPropertyChanged(nameof(HasProject));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowWorkspace));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(Navigator));
        ReloadCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    private static IEnumerable<Finding> FindingsFor(ModuleInfo module, ILookup<string, Finding> bySubject)
    {
        IEnumerable<Finding> byName = bySubject[module.Name];
        return module.IpAddress is { } ip ? byName.Concat(bySubject[ip]) : byName;
    }

    private static RoutineInfo? FirstRoutine(PlcProject project)
    {
        string? scheduled = project.Tasks.SelectMany(t => t.ScheduledPrograms).FirstOrDefault();
        ProgramInfo? program = project.Programs.FirstOrDefault(p => string.Equals(p.Name, scheduled, StringComparison.OrdinalIgnoreCase))
            ?? project.Programs.FirstOrDefault();

        if (program is not null)
        {
            return program.Routines.FirstOrDefault(r => string.Equals(r.Name, program.MainRoutineName, StringComparison.OrdinalIgnoreCase))
                ?? program.Routines.FirstOrDefault();
        }

        return project.AllRoutines.FirstOrDefault();
    }
}
