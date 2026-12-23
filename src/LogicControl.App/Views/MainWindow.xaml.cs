// UseWPF drops System.IO from the implicit usings; dropped files are checked on disk.
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using LogicControl.App.Composition;
using LogicControl.App.Diagnostics;
using LogicControl.App.ViewModels;
using LogicControl.App.ViewModels.Develop;
using LogicControl.Core.Authoring;

namespace LogicControl.App.Views;

/// <summary>
/// The main window's code-behind: only what needs a window - file dialogs, drag and drop,
/// shortcuts, and the tree view's selection, which WPF will not bind. Everything else is
/// <see cref="MainViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    private const string L5xFilter = "Studio 5000 export (*.L5X)|*.L5X;*.l5x|All files (*.*)|*.*";
    /// <summary>Guards the update check against a second press while one is in flight.</summary>
    private bool _checkingForUpdates;

    private const string SetFilter = "LogicControl development set (*.lcdev)|*.lcdev|All files (*.*)|*.*";

    public MainWindow()
    {
        InitializeComponent();

        Drop += OnDrop;
        DragOver += OnDragOver;

        InputBindings.Add(new KeyBinding(new RelayKey(() => OnOpen(this, new RoutedEventArgs())), Key.O, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayKey(() => ViewModel?.ReloadCommand.Execute(null)), Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayKey(FocusSearch), Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayKey(ShowLogicSearch), Key.F, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayKey(ClearSearch), Key.Escape, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayKey(() =>
        {
            if (ViewModel is { } vm)
            {
                vm.ShowLadder = !vm.ShowLadder;
            }
        }), Key.L, ModifierKeys.Control));

        InputBindings.Add(new KeyBinding(new RelayKey(() => OnDevelopSave(this, new RoutedEventArgs())), Key.S, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayKey(() => SaveDevelop(saveAs: true)), Key.S, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayKey(ReopenLastExport), Key.O, ModifierKeys.Control | ModifierKeys.Shift));

        InputBindings.Add(new KeyBinding(new RelayKey(() =>
        {
            if (ViewModel is { } vm)
            {
                vm.Assistant.IsOpen = !vm.Assistant.IsOpen;
            }
        }), Key.A, ModifierKeys.Control | ModifierKeys.Shift));

        InputBindings.Add(new KeyBinding(new RelayKey(() =>
        {
            if (ViewModel is { } vm)
            {
                vm.ShowNavigator = !vm.ShowNavigator;
            }
        }), Key.N, ModifierKeys.Control | ModifierKeys.Shift));

        BindLogicKeys();
        InputBindings.Add(new KeyBinding(new RelayKey(MaximizeFocusedPane), Key.M, ModifierKeys.Control | ModifierKeys.Shift));

        DataContextChanged += OnDataContextChanged;
        Closing += OnClosing;

        Key[] digits = [Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D6, Key.D7, Key.D8, Key.D9];
        for (int i = 0; i < digits.Length; i++)
        {
            int tab = i;
            InputBindings.Add(new KeyBinding(new RelayKey(() => ShowTab(tab)), digits[i], ModifierKeys.Control));
        }
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    // ------------------------------------------------------------------ opening

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open a Studio 5000 L5X export",
            Filter = L5xFilter,
            CheckFileExists = true,
        };

        if (ViewModel?.FilePath is { } current && Path.GetDirectoryName(current) is { } folder && Directory.Exists(folder))
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            _ = ViewModel?.OpenAsync(dialog.FileName);
        }
    }

    /// <summary>Picks another export to compare the open project with, on the Compare tab.</summary>
    private void OnCompareWith(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Compare the open project with another L5X export",
            Filter = L5xFilter,
            CheckFileExists = true,
        };

        if (vm.FilePath is { } current && Path.GetDirectoryName(current) is { } folder && Directory.Exists(folder))
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            vm.SelectedTab = MainViewModel.CompareTab;
            _ = vm.Compare.OpenAsync(dialog.FileName);
        }
    }

    /// <summary>Opens another controller's export beside the main one, on the System tab.</summary>
    private void OnAddController(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Add a controller to the system view",
            Filter = L5xFilter,
            CheckFileExists = true,
            Multiselect = true,
        };

        if (vm.FilePath is { } current && Path.GetDirectoryName(current) is { } folder && Directory.Exists(folder))
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            vm.SelectedTab = MainViewModel.SystemTab;
            _ = AddControllersAsync(vm, dialog.FileNames);
        }
    }

    private static async Task AddControllersAsync(MainViewModel vm, IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            await vm.SystemView.AddAsync(path).ConfigureAwait(true);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = FirstDroppedFile(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (FirstDroppedFile(e) is { } path)
        {
            // A dropped .lcdev opens on the Develop tab, as it does from Open with.
            if (path.EndsWith(DevelopmentSet.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                OpenDevelopmentSet(path);
            }
            else
            {
                _ = ViewModel?.OpenAsync(path);
            }
        }
    }

    // ------------------------------------------------------------------ recent files

    /// <summary>
    /// Fills one of File's recent submenus as it opens, so it is never stale: Tag "open" lists
    /// exports and development sets, "compare" and "add" list exports only.
    /// </summary>
    private void OnRecentSubmenuOpened(object sender, RoutedEventArgs e)
    {
        // SubmenuOpened bubbles; only the menu that opened rebuilds.
        if (sender is not MenuItem menu || !ReferenceEquals(e.OriginalSource, menu) || ViewModel is not { } vm)
        {
            return;
        }

        string action = menu.Tag as string ?? "open";
        RecentFiles recent = vm.Recent;
        menu.Items.Clear();

        IEnumerable<RecentFile> exports = recent.Exports;
        if (action != "open" && vm.FilePath is { } current)
        {
            // Comparing or adding the file that is already open means nothing.
            exports = exports.Where(f => !string.Equals(f.Path, Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase));
        }

        int number = 0;
        foreach (RecentFile file in exports)
        {
            menu.Items.Add(RecentItem(file, ++number, action));
        }

        if (action == "open" && recent.DevelopmentSets.Count > 0)
        {
            if (number > 0)
            {
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(new MenuItem { Header = "Development sets", IsEnabled = false });
            foreach (RecentFile file in recent.DevelopmentSets)
            {
                menu.Items.Add(RecentItem(file, ++number, action));
            }
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(nothing yet)", IsEnabled = false });
            return;
        }

        if (action == "open")
        {
            menu.Items.Add(new Separator());
            var removeMissing = new MenuItem { Header = "_Remove missing files", IsEnabled = recent.HasMissing };
            removeMissing.Click += (_, _) => recent.RemoveMissing();
            menu.Items.Add(removeMissing);

            var clear = new MenuItem { Header = "C_lear the list" };
            clear.Click += (_, _) => recent.Clear();
            menu.Items.Add(clear);
        }
    }

    /// <summary>One recent file: "_1  Line3.L5X" with its folder on the right and the full path as a tip.</summary>
    private MenuItem RecentItem(RecentFile file, int number, string action)
    {
        bool there = ViewModel?.Recent.Exists(file) ?? true;

        // An underscore in a file name is an access key to WPF unless it is doubled.
        string name = file.Name.Replace("_", "__", StringComparison.Ordinal);
        string prefix = number <= 9 ? $"_{number}  " : "    ";

        var item = new MenuItem
        {
            Header = prefix + name + (there ? string.Empty : "  (missing)"),
            InputGestureText = Shorten(file.Folder, 48),
            ToolTip = there ? file.Path : $"{file.Path}\n\nNot there now - a removed drive or an offline share?",
            Opacity = there ? 1.0 : 0.6,
        };

        item.Click += (_, _) => OpenRecent(file, action);
        return item;
    }

    private void OpenRecent(RecentFile file, string action)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (!vm.Recent.Exists(file))
        {
            MessageBoxResult remove = MessageBox.Show(
                this,
                $"{file.Path}\n\nis not there now. Take it off the recent list?",
                "LogicControl",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (remove == MessageBoxResult.Yes)
            {
                vm.Recent.Remove(file.Path);
            }

            return;
        }

        switch (action)
        {
            case "compare":
                vm.SelectedTab = MainViewModel.CompareTab;
                _ = vm.Compare.OpenAsync(file.Path);
                break;

            case "add":
                vm.SelectedTab = MainViewModel.SystemTab;
                _ = vm.SystemView.AddAsync(file.Path);
                break;

            default:
                if (file.Kind == RecentKind.DevelopmentSet)
                {
                    OpenDevelopmentSet(file.Path);
                }
                else
                {
                    _ = vm.OpenAsync(file.Path);
                }

                break;
        }
    }

    /// <summary>Ctrl+Shift+O: the newest export on the list that is not the one open now.</summary>
    private void OnReopenLastExport(object sender, RoutedEventArgs e) => ReopenLastExport();

    private void ReopenLastExport()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        string? current = vm.FilePath is { } open ? Path.GetFullPath(open) : null;
        RecentFile? last = vm.Recent.Exports.FirstOrDefault(
            f => !string.Equals(f.Path, current, StringComparison.OrdinalIgnoreCase) && vm.Recent.Exists(f));
        if (last is not null)
        {
            _ = vm.OpenAsync(last.Path);
        }
    }

    private void OnRevealExport(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.FilePath is { } path)
        {
            Shell.Reveal(this, path);
        }
    }

    /// <summary>File > Export as CSV: the table the item's Tag names, saved where the person picks.</summary>
    private void OnExportCsv(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { HasProject: true } vm || sender is not FrameworkElement { Tag: string tag }
            || !Enum.TryParse(tag, out CsvReport report))
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = $"Export {CsvReports.Title(report).ToLowerInvariant()} as CSV",
            Filter = "CSV for Excel (*.csv)|*.csv",
            FileName = CsvReports.FileName(vm, report),
            InitialDirectory = vm.FilePath is { } open ? Path.GetDirectoryName(open) : null,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            CsvReports.Build(vm, report).Save(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not write {dialog.FileName}: {ex.Message}", "Export as CSV", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>File > Export alarm list: the alarm workbook, saved where the person picks.</summary>
    private void OnExportAlarms(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { Analysis: { } analysis } vm)
        {
            return;
        }

        string name = $"{analysis.Project.Controller.Name} alarms.xlsx";
        var dialog = new SaveFileDialog
        {
            Title = "Export the alarm list to Excel",
            Filter = "Excel workbook (*.xlsx)|*.xlsx",
            FileName = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)),
            InitialDirectory = vm.FilePath is { } open ? Path.GetDirectoryName(open) : null,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            Core.Reports.AlarmReport.Workbook(analysis.Alarms).Save(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not write {dialog.FileName}: {ex.Message}", "Export alarm list", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCopyExportPath(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.FilePath is { } path)
        {
            try
            {
                Clipboard.SetText(path);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // Another program has the clipboard open; pressing again works.
            }
        }
    }

    /// <summary>"C:\Users\me\...\Line 3\Exports" - the start and the end, which are the parts that say which.</summary>
    private static string Shorten(string folder, int max)
    {
        if (folder.Length <= max)
        {
            return folder;
        }

        string root = Path.GetPathRoot(folder) ?? string.Empty;
        string tail = folder[^(max - root.Length - 4)..];
        int cut = tail.IndexOf(Path.DirectorySeparatorChar, StringComparison.Ordinal);
        return root + "..." + (cut >= 0 ? tail[cut..] : Path.DirectorySeparatorChar + tail);
    }

    /// <summary>The first dropped file that exists. Any extension: the reader says plainly if it is not L5X.</summary>
    private static string? FirstDroppedFile(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(File.Exists)
            : null;

    // ------------------------------------------------------------------ navigation

    private void OnNavigatorSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (ViewModel is { } vm && e.NewValue is NavNodeViewModel node)
        {
            vm.SelectedNode = node;
        }
    }

    private void OnShowTab(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out int index))
        {
            ShowTab(index);
        }
    }

    private void ShowTab(int index)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (index == MainViewModel.DevelopTab)
        {
            vm.StartDeveloping();
        }
        else
        {
            vm.SelectedTab = index;
        }
    }

    private void OnShowDevelop(object sender, RoutedEventArgs e) => ViewModel?.StartDeveloping();

    // A menu hands focus back to where it was when it closes, so the filter takes it after that.
    private void OnFocusFilter(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(FocusSearch, System.Windows.Threading.DispatcherPriority.Input);

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void ClearSearch()
    {
        if (ViewModel is { Filter.Length: > 0 } vm)
        {
            vm.Filter = string.Empty;
        }
    }

    private void OnDismissError(object sender, RoutedEventArgs e) => ViewModel?.DismissError();

    // ------------------------------------------------------------------ develop

    /// <summary>The drafts list groups by kind. Grouping is a view concern, so it is set here.</summary>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is MainViewModel vm)
        {
            ICollectionView view = CollectionViewSource.GetDefaultView(vm.Develop.Items);
            if (view.GroupDescriptions.Count == 0)
            {
                view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DraftItemViewModel.Group)));
            }

            vm.Develop.AfterTyping = AfterTyping;
            vm.Assistant.PropertyChanged += OnAssistantChanged;
            vm.PropertyChanged += OnMainChanged;
            vm.LineFocusRequested += OnLineFocusRequested;
            vm.TopLineRequested += OnTopLineRequested;
            vm.TopLine = TopLine;
            vm.References.PropertyChanged += OnReferencesChanged;
            vm.Trace.PropertyChanged += OnTraceChanged;
            vm.Test.PropertyChanged += OnTestChanged;
            vm.Test.ValueWanted += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusWatchedValue);
            SizeNavigator(vm.ShowNavigator);
            SizeAssistant(vm.Assistant.IsOpen);
            ApplyMaximized(vm.MaximizedPane);
        }
    }

    private DispatcherTimer? _typingTimer;
    private Action? _afterTyping;

    /// <summary>
    /// Holds the Develop tab's check-and-redraw until typing pauses for a quarter of a second, so
    /// a key in a 2,000-rung routine is a key, not a recheck of every draft and a new Logic tab.
    /// </summary>
    private void AfterTyping(Action work)
    {
        _afterTyping = work;
        DispatcherTimer timer = _typingTimer ??= NewTypingTimer();
        timer.Stop();
        timer.Start();
    }

    private DispatcherTimer NewTypingTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Action? run = _afterTyping;
            _afterTyping = null;
            run?.Invoke();
        };
        return timer;
    }

    // ------------------------------------------------------------------ controller organizer

    /// <summary>The organizer's width when it was last hidden, to come back at.</summary>
    private GridLength _navigatorWidth;

    private double _navigatorMinWidth;

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ShowNavigator) && sender is MainViewModel vm)
        {
            SizeNavigator(vm.ShowNavigator);
        }
        else if (e.PropertyName == nameof(MainViewModel.MaximizedPane) && sender is MainViewModel main)
        {
            ApplyMaximized(main.MaximizedPane);
        }
    }

    // ------------------------------------------------------------------ maximizing a pane

    /// <summary>
    /// Lets one card fill the workspace. The card spans all five columns on top of the others,
    /// which are hidden (not collapsed) - so no column width changes, and restoring puts back
    /// exactly the widths the organizer and the Claude panel were dragged to.
    /// </summary>
    private void ApplyMaximized(WorkspacePane pane)
    {
        bool any = pane != WorkspacePane.None;
        (FrameworkElement Card, int Column, WorkspacePane Pane)[] cards =
        [
            (NavigatorCard, 0, WorkspacePane.Organizer),
            (TabsCard, 2, WorkspacePane.Tabs),
            (AssistantCard, 4, WorkspacePane.Assistant),
        ];

        FrameworkElement? maximized = null;
        bool focusWasHidden = false;
        foreach ((FrameworkElement card, int column, WorkspacePane which) in cards)
        {
            bool isMax = which == pane;
            Grid.SetColumn(card, isMax ? 0 : column);
            Grid.SetColumnSpan(card, isMax ? Workspace.ColumnDefinitions.Count : 1);
            Panel.SetZIndex(card, isMax ? 1 : 0);
            if (isMax)
            {
                maximized = card;
            }

            if (any && !isMax)
            {
                focusWasHidden |= card.IsKeyboardFocusWithin;
            }

            HideOrRestore(card, any && !isMax);
        }

        HideOrRestore(NavigatorSplitter, any);
        HideOrRestore(AssistantSplitter, any);

        // Keys typed after maximizing must not go to a pane that can no longer be seen.
        if (focusWasHidden && maximized is not null)
        {
            Dispatcher.InvokeAsync(() => maximized.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)),
                DispatcherPriority.Input);
        }

        const string Maximize = "\uE740";
        const string Restore = "\uE73F";
        OrganizerMaximizeGlyph.Text = pane == WorkspacePane.Organizer ? Restore : Maximize;
        OrganizerMaximize.ToolTip = pane == WorkspacePane.Organizer
            ? "Restore the layout (Ctrl+Shift+M)"
            : "Maximize the Controller Organizer (double-click its title does the same)";
        AssistantMaximizeGlyph.Text = pane == WorkspacePane.Assistant ? Restore : Maximize;
        AssistantMaximize.ToolTip = pane == WorkspacePane.Assistant
            ? "Restore the layout (Ctrl+Shift+M)"
            : "Maximize the chat (double-click its title does the same)";
        MaximizeButtonGlyph.Text = any ? Restore : Maximize;
        MaximizeButtonLabel.Text = any ? "Restore" : "Maximize";
        MaximizeButton.ToolTip = any
            ? "Put the panes back as they were (Ctrl+Shift+M)"
            : "Maximize the tabs to the whole window (Ctrl+Shift+M). Double-click a tab to do the same.";
    }

    /// <summary>
    /// Hides an element over its Visibility binding, or gives the binding its say again. The
    /// cards' and splitters' visibility is bound to whether they are shown at all; maximizing
    /// must not break that binding.
    /// </summary>
    private static void HideOrRestore(FrameworkElement element, bool hide)
    {
        if (hide)
        {
            element.SetCurrentValue(VisibilityProperty, Visibility.Hidden);
        }
        else if (BindingOperations.GetBindingExpression(element, VisibilityProperty) is { } binding)
        {
            binding.UpdateTarget();
        }
        else
        {
            element.SetCurrentValue(VisibilityProperty, Visibility.Visible);
        }
    }

    /// <summary>The pane the keyboard is in - the tabs when it is in neither side pane.</summary>
    private WorkspacePane FocusedPane() =>
        NavigatorCard.IsKeyboardFocusWithin ? WorkspacePane.Organizer
        : AssistantCard.IsKeyboardFocusWithin ? WorkspacePane.Assistant
        : WorkspacePane.Tabs;

    /// <summary>Ctrl+Shift+M: maximize the pane being worked in, or restore when one is maximized.</summary>
    private void MaximizeFocusedPane()
    {
        if (ViewModel is { ShowWorkspace: true } vm)
        {
            vm.ToggleMaximized(vm.IsPaneMaximized ? vm.MaximizedPane : FocusedPane());
        }
    }

    private void OnMaximizeFocusedPane(object sender, RoutedEventArgs e) => MaximizeFocusedPane();

    /// <summary>A maximize button or menu item: its Tag names the pane (None restores).</summary>
    private void OnMaximizePane(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is FrameworkElement { Tag: string tag } && Enum.TryParse(tag, out WorkspacePane pane))
        {
            if (pane == WorkspacePane.None)
            {
                vm.MaximizedPane = WorkspacePane.None;
            }
            else
            {
                vm.ToggleMaximized(pane);
            }
        }
    }

    /// <summary>The toolbar button: maximizes the tabs, or restores whatever is maximized.</summary>
    private void OnToolbarMaximize(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.ToggleMaximized(vm.IsPaneMaximized ? vm.MaximizedPane : WorkspacePane.Tabs);
        }
    }

    /// <summary>Double-clicking a side pane's title maximizes it, or restores it.</summary>
    private void OnPaneHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && ViewModel is { } vm && sender is FrameworkElement { Tag: string tag }
            && Enum.TryParse(tag, out WorkspacePane pane))
        {
            vm.ToggleMaximized(pane);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Double-clicking a tab's header maximizes the tabs, as in Visual Studio. Only the header: a
    /// double-click in a tab's content (a grid row, a rung) means what it means there.
    /// </summary>
    private void OnTabsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || ViewModel is not { } vm || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        // A tab's content is drawn by the TabControl's presenter, not inside the TabItem, so a
        // TabItem above the clicked element means its header was clicked.
        for (DependencyObject? at = e.OriginalSource as DependencyObject; at is not null && at != Tabs; at = ParentOf(at))
        {
            if (at is TabItem)
            {
                vm.ToggleMaximized(WorkspacePane.Tabs);
                e.Handled = true;
                return;
            }
        }
    }

    private static DependencyObject? ParentOf(DependencyObject child) =>
        child is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
            ? System.Windows.Media.VisualTreeHelper.GetParent(child)
            : LogicalTreeHelper.GetParent(child);

    private void OnHideNavigator(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.ShowNavigator = false;
        }
    }

    /// <summary>
    /// Shows or hides the organizer's column. Like the Claude panel's, a hidden column must be zero
    /// wide with no minimum, or it would still take its space; the width it had comes back with it.
    /// </summary>
    private void SizeNavigator(bool show)
    {
        if (!show && NavigatorColumn.Width.Value > 0)
        {
            _navigatorWidth = NavigatorColumn.Width;
            _navigatorMinWidth = NavigatorColumn.MinWidth;
            NavigatorColumn.MinWidth = 0;
            NavigatorColumn.Width = new GridLength(0);
            NavigatorSplitterColumn.Width = new GridLength(0);
        }
        else if (show && NavigatorColumn.Width.Value <= 0)
        {
            NavigatorColumn.MinWidth = _navigatorMinWidth > 0 ? _navigatorMinWidth : 160;
            if (_navigatorWidth.Value > 0)
            {
                NavigatorColumn.Width = _navigatorWidth;
            }
            else
            {
                NavigatorColumn.SetResourceReference(ColumnDefinition.WidthProperty, "side-w-grid");
            }

            NavigatorSplitterColumn.Width = new GridLength(8);
        }

        FitAssistant();
    }

    /// <summary>The organizer or the Claude panel changed width - by a splitter, or by showing or hiding.</summary>
    private void OnSideColumnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            FitAssistant();
        }
    }

    // ------------------------------------------------------------------ assistant

    /// <summary>The width the panel opens at, and the width it had when it was last closed.</summary>
    private GridLength _assistantWidth = new(420);

    private bool _chatFollows = true;

    private void OnAssistantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.Assistant.AssistantViewModel.IsOpen) && sender is ViewModels.Assistant.AssistantViewModel a)
        {
            SizeAssistant(a.IsOpen);
            if (a.IsOpen)
            {
                Dispatcher.InvokeAsync(() => AssistantInput.Focus(), System.Windows.Threading.DispatcherPriority.Input);
            }
        }
    }

    /// <summary>
    /// Opens or closes the panel's column. A star or pixel width on a hidden column would still take
    /// space, so closed is zero; the width the user dragged it to is kept for next time.
    /// </summary>
    private void SizeAssistant(bool open)
    {
        if (!open && AssistantColumn.Width.Value > 0)
        {
            _assistantWidth = AssistantColumn.Width;
        }

        AssistantSplitterColumn.Width = open ? new GridLength(8) : new GridLength(0);
        AssistantColumn.Width = open ? _assistantWidth : new GridLength(0);
        AssistantColumn.MinWidth = open ? 280 : 0;
        FitAssistant();
    }

    /// <summary>Space the tabs keep, however wide the panel is dragged.</summary>
    private const double TabsMinWidth = 360;

    private void OnWorkspaceSizeChanged(object sender, SizeChangedEventArgs e) => FitAssistant();

    /// <summary>
    /// Keeps the Claude panel inside the window. Grid columns with minimum widths that add up to
    /// more than the window are laid out past its right edge - which cut the panel's right side
    /// off on a smaller screen - so the panel gives way first: it shrinks to what is left after the
    /// navigator and the tabs, down to a readable minimum, and the navigator narrows below that.
    /// </summary>
    private void FitAssistant()
    {
        if (AssistantColumn.Width.Value <= 0 || Workspace.ActualWidth <= 0)
        {
            return;
        }

        // The organizer's width as it is now (zero when hidden), not its minimum: the maximum below
        // used to assume the organizer at its minimum, so with it any wider the panel could be
        // dragged past the window's right edge - and a rung in the chat, stretched to the panel,
        // lost the outputs on its right to the window frame.
        double navigator = NavigatorColumn.Width.Value <= 0 ? 0 : NavigatorColumn.ActualWidth;
        double splitters = NavigatorSplitterColumn.Width.Value + AssistantSplitterColumn.Width.Value;
        double room = Workspace.ActualWidth - navigator - splitters - TabsMinWidth;
        if (room < AssistantColumn.MinWidth && navigator > 0)
        {
            navigator = Math.Max(NavigatorColumn.MinWidth, navigator - (AssistantColumn.MinWidth - room));
            NavigatorColumn.Width = new GridLength(navigator);
            room = Workspace.ActualWidth - navigator - splitters - TabsMinWidth;
        }

        double fit = Math.Max(AssistantColumn.MinWidth, room);
        if (AssistantColumn.ActualWidth > fit + 0.5 || AssistantColumn.Width.Value > fit + 0.5)
        {
            AssistantColumn.Width = new GridLength(fit);
        }

        AssistantColumn.MaxWidth = fit;
    }

    /// <summary>
    /// The wheel over a sideways-scrolling rung, table or pane: Shift+wheel scrolls it sideways;
    /// the plain wheel goes to the nearest scroller around it that scrolls down - the chat, the
    /// Compare tab's differences, History - instead of dying in a ScrollViewer that cannot use it.
    /// </summary>
    private void OnSideScrollWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer inner)
        {
            return;
        }

        e.Handled = true;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            inner.ScrollToHorizontalOffset(inner.HorizontalOffset - e.Delta);
            return;
        }

        if (OuterScroller(inner) is { } outer)
        {
            outer.ScrollToVerticalOffset(outer.VerticalOffset - e.Delta);
        }
    }

    /// <summary>The nearest ScrollViewer above <paramref name="inner"/> that scrolls vertically.</summary>
    private static ScrollViewer? OuterScroller(DependencyObject inner)
    {
        DependencyObject? at = System.Windows.Media.VisualTreeHelper.GetParent(inner);
        while (at is not null)
        {
            if (at is ScrollViewer { VerticalScrollBarVisibility: not ScrollBarVisibility.Disabled } outer)
            {
                return outer;
            }

            at = System.Windows.Media.VisualTreeHelper.GetParent(at);
        }

        return null;
    }

    /// <summary>Copies an answer as the text Claude wrote - tables and rungs included.</summary>
    private void OnCopyChatMessage(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ViewModels.Assistant.ChatMessageViewModel message })
        {
            try
            {
                Clipboard.SetText(message.Text);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // The clipboard is held by another program; trying again is the user's call.
            }
        }
    }

    /// <summary>Enter sends, Shift+Enter is a new line - the chat convention.</summary>
    private void OnAssistantInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0 && ViewModel?.Assistant is { } a)
        {
            e.Handled = true;
            if (a.SendCommand.CanExecute(null))
            {
                _chatFollows = true;
                a.SendCommand.Execute(null);
            }
        }
    }

    /// <summary>Keeps the newest text in view while it streams, unless the user has scrolled up to read.</summary>
    private void OnChatScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0)
        {
            _chatFollows = ChatScroll.VerticalOffset >= ChatScroll.ScrollableHeight - 8;
        }
        else if (_chatFollows)
        {
            ChatScroll.ScrollToEnd();
        }
    }

    private void OnSaveApiKey(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Assistant is not { } a)
        {
            return;
        }

        string? problem;
        try
        {
            problem = a.SaveKey(ApiKeyBox.Password);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            problem = $"The key could not be stored: {ex.Message}";
        }

        ApiKeyError.Text = problem ?? string.Empty;
        ApiKeyError.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        if (problem is null)
        {
            ApiKeyBox.Clear();
            AssistantInput.Focus();
        }
    }

    private void OnGetApiKey(object sender, RoutedEventArgs e) => Shell.Open(this, "https://console.anthropic.com/settings/keys");

    private void OnInstallClaudeCode(object sender, RoutedEventArgs e) => Shell.Open(this, "https://code.claude.com/docs/en/setup");

    /// <summary>
    /// Opens a console running <c>claude auth login</c>: Claude Code's own sign-in, in a browser,
    /// with the Claude account whose plan the chat should use. The panel checks again afterwards.
    /// </summary>
    private void OnSignInClaudeCode(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Assistant is not { ClaudeCodeExecutable: { } exe })
        {
            // Not found: the panel says so and offers the install guide and Locate.
            if (ViewModel is { } vm)
            {
                vm.Assistant.IsOpen = true;
            }

            return;
        }

        try
        {
            // cmd's own quoting: /k ""C:\path\claude.exe" auth login" - the outer pair is stripped.
            var info = new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = true,
                Arguments = $"/k \"\"{exe}\" auth login\"",
            };
            using System.Diagnostics.Process? console = System.Diagnostics.Process.Start(info);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Fail("Could not start Claude Code's sign-in", ex);
        }
    }

    private void OnLocateClaudeCode(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Where is claude.exe?",
            Filter = "Claude Code (claude.exe; claude.cmd)|claude.exe;claude.cmd|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true)
        {
            ViewModel?.Assistant.UseClaudeCodeAt(dialog.FileName);
        }
    }

    private void OnShowAssistantDrafts(object sender, RoutedEventArgs e) => ViewModel?.Assistant.ShowDrafts();

    private DevelopViewModel? Develop => ViewModel?.Develop;

    private void OnDevelopNew(object sender, RoutedEventArgs e)
    {
        if (Develop is { } d && ConfirmDiscard(d))
        {
            d.Load(new DevelopmentSet { ControllerName = d.ControllerName, SoftwareRevision = d.SoftwareRevision }, null);
            ViewModel?.StartDeveloping();
        }
    }

    private void OnDevelopOpen(object sender, RoutedEventArgs e)
    {
        if (Develop is not { } d || !ConfirmDiscard(d))
        {
            return;
        }

        var dialog = new OpenFileDialog { Title = "Open a development set", Filter = SetFilter, CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
        {
            OpenDevelopmentSet(dialog.FileName, confirmed: true);
        }
    }

    /// <summary>Opens a .lcdev on the Develop tab - from the dialog, the recent list or a drop.</summary>
    private void OpenDevelopmentSet(string path, bool confirmed = false)
    {
        if (Develop is not { } d || (!confirmed && !ConfirmDiscard(d)))
        {
            return;
        }

        try
        {
            d.Open(path);
            ViewModel?.StartDeveloping();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Fail("Could not open the development set", ex);
        }
    }

    private void OnDevelopSaveAs(object sender, RoutedEventArgs e) => SaveDevelop(saveAs: true);

    private void OnDevelopSave(object sender, RoutedEventArgs e) => SaveDevelop(saveAs: false);

    /// <summary>Saves the set; asks for a path the first time. False when cancelled or failed.</summary>
    private bool SaveDevelop(bool saveAs)
    {
        if (Develop is not { } d)
        {
            return false;
        }

        string? path = saveAs ? null : d.FilePath;
        if (path is null)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save the development set",
                Filter = SetFilter,
                DefaultExt = DevelopmentSet.FileExtension,
                FileName = Path.GetFileNameWithoutExtension(ViewModel?.FilePath ?? "Logic") + DevelopmentSet.FileExtension,
            };

            if (dialog.ShowDialog(this) != true)
            {
                return false;
            }

            path = dialog.FileName;
        }

        try
        {
            d.Save(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail("Could not save the development set", ex);
            return false;
        }
    }

    /// <summary>File > Open folder for Claude: a folder of exports, a subfolder per line, that Claude can read beside the open project.</summary>
    private void OnOpenWorkspaceFolder(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        string start = vm.WorkspaceFolder ?? Path.GetDirectoryName(Path.GetDirectoryName(vm.FilePath ?? string.Empty) ?? string.Empty) ?? string.Empty;
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder of exports for Claude - a subfolder per line, an export per zone",
            InitialDirectory = Directory.Exists(start) ? start : string.Empty,
        };

        if (dialog.ShowDialog(this) == true)
        {
            vm.WorkspaceFolder = dialog.FolderName;
            vm.RefreshWorkspaceFolder();
            vm.Assistant.IsOpen = true;
        }
    }

    private void OnCloseWorkspaceFolder(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            vm.WorkspaceFolder = null;
        }
    }

    private void OnDevelopExport(object sender, RoutedEventArgs e)
    {
        if (Develop is not { CanExport: true } d)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder for the import files",
            InitialDirectory = Path.GetDirectoryName(d.FilePath ?? ViewModel?.FilePath ?? string.Empty) ?? string.Empty,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            d.ExportImportFiles(dialog.FolderName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail("Could not write the import files", ex);
        }
    }

    private void OnDevelopMerge(object sender, RoutedEventArgs e)
    {
        if (Develop is not { CanMerge: true } d || ViewModel?.FilePath is not { } source)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Write the drafts into a copy of the project",
            Filter = L5xFilter,
            DefaultExt = ".L5X",
            InitialDirectory = Path.GetDirectoryName(source) ?? string.Empty,
            FileName = Path.GetFileNameWithoutExtension(source) + "_LogicControl.L5X",
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            MergeReport report = d.MergeInto(dialog.FileName);
            MessageBox.Show(
                this,
                $"Wrote {dialog.FileName}.\n\n{report}\n\nOpen it in Studio 5000 with File > Open (type L5X); "
                + "Studio 5000 builds a new .ACD from it and verifies the logic. The original export is unchanged.",
                "Project copy written",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Core.L5x.L5xFormatException or System.Xml.XmlException)
        {
            Fail("Could not write the project copy", ex);
        }
    }

    private void OnDevelopApply(object sender, RoutedEventArgs e)
    {
        if (Develop is not { CanMerge: true } || ViewModel is not { FilePath: { } source } vm)
        {
            return;
        }

        if (MessageBox.Show(
                this,
                $"Write the drafts into {Path.GetFileName(source)}?\n\nA backup of the file is taken and checked first, in "
                + $"{vm.Backups.Folder}. Only the L5X changes - open or import it in Studio 5000 for the change to reach the .ACD.",
                "Write into open project",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            ApplyResult result = vm.ApplyDraftsToProject();
            MessageBox.Show(
                this,
                $"Wrote the drafts into {Path.GetFileName(source)}.\n\n{result.Report}\n\nThe file as it was: {result.Backup.Path}",
                "Project written",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Core.L5x.L5xFormatException or System.Xml.XmlException)
        {
            Fail("Did not write into the project", ex);
        }
    }

    private void OnFindingDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: FindingRowViewModel row } && ViewModel is { } vm)
        {
            vm.OpenSiteCommand.Execute(row);
        }
    }

    private void OnSearchHitDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: Core.Analysis.SearchHit hit } && ViewModel is { } vm)
        {
            vm.OpenSiteCommand.Execute(hit);
        }
    }

    private void OnAlarmDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: AlarmRowViewModel row } && ViewModel is { } vm)
        {
            vm.OpenSiteCommand.Execute(row);
        }
    }

    private void OnShowSearch(object sender, RoutedEventArgs e) => ShowLogicSearch();

    /// <summary>Ctrl+Shift+F: the Search tab, with the selected tag (or the last search) ready to run.</summary>
    private void ShowLogicSearch()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (vm.SelectedTag is { } tag && vm.SelectedTab == MainViewModel.TagsTab)
        {
            vm.Search.Query = tag.Name;
            vm.Search.WholeTag = true;
        }

        vm.SelectedTab = MainViewModel.SearchTab;
        Dispatcher.BeginInvoke(() =>
        {
            LogicSearchBox.Focus();
            LogicSearchBox.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnTagUseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: TagUseRowViewModel row } && ViewModel is { } vm)
        {
            vm.OpenSiteCommand.Execute(row);
        }
    }

    /// <summary>
    /// Scrolls the Logic tab to a line a finding or cross-reference opened. The lists are
    /// virtualised, so the row may not exist yet: the panel is asked to bring the index into view,
    /// after the tab switch has laid the list out.
    /// </summary>
    private void OnLineFocusRequested(object? sender, int index)
    {
        _jumpedAt = Environment.TickCount64;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            ItemsControl list = ViewModel?.LadderVisible == true ? LadderList : TextList;
            if (FindChild<VirtualizingStackPanel>(list) is { } panel && index < list.Items.Count)
            {
                panel.BringIndexIntoViewPublic(index);
            }
        });
    }

    private ItemsControl LogicLines => ViewModel?.LadderVisible == true ? LadderList : TextList;

    /// <summary>The first line that is wholly or partly in view, or null while the Logic tab is not.</summary>
    private int? TopLine()
    {
        if (!LogicLines.IsVisible || FindChild<ScrollViewer>(LogicLines) is not { } scroll || FindChild<VirtualizingStackPanel>(LogicLines) is not { } panel)
        {
            return null;
        }

        return panel.Children.OfType<FrameworkElement>()
            .Where(row => row.IsVisible && row.TranslatePoint(new Point(0, row.ActualHeight), scroll).Y > 1)
            .Select(row => (int?)LogicLines.ItemContainerGenerator.IndexFromContainer(row))
            .Where(i => i >= 0).Min();
    }

    /// <summary>Puts a line at the top, where a jump is content with it anywhere in view.</summary>
    private void OnTopLineRequested(object? sender, int index)
    {
        _jumpedAt = Environment.TickCount64;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            ItemsControl list = LogicLines;
            if (index >= list.Items.Count || FindChild<ScrollViewer>(list) is not { } scroll || FindChild<VirtualizingStackPanel>(list) is not { } panel)
            {
                return;
            }

            panel.BringIndexIntoViewPublic(index);
            list.UpdateLayout();
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { IsVisible: true } row)
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + row.TranslatePoint(new Point(0, 0), scroll).Y);
            }
        });
    }

    private static T? FindChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                return found;
            }

            if (FindChild<T>(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    private void OnIssueDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: DraftIssueRowViewModel row })
        {
            Develop?.ShowIssueCommand.Execute(row);
        }
    }

    /// <summary>Unsaved drafts: offer to save before they are replaced or the window closes.</summary>
    private bool ConfirmDiscard(DevelopViewModel d)
    {
        if (!d.IsDirty || d.IsEmpty)
        {
            return true;
        }

        MessageBoxResult answer = MessageBox.Show(
            this,
            "The development set has unsaved changes. Save them first?",
            "LogicControl",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        return answer switch
        {
            MessageBoxResult.Yes => SaveDevelop(saveAs: false),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        ViewModel?.KeepRungEdit();
        if (Develop is { } d && !ConfirmDiscard(d))
        {
            e.Cancel = true;
            return;
        }

        // Claude Code and its pipe go with the window.
        ViewModel?.Assistant.Shutdown();
    }

    private void Fail(string headline, Exception ex) =>
        MessageBox.Show(this, $"{headline}.\n\n{ex.Message}", "LogicControl", MessageBoxButton.OK, MessageBoxImage.Warning);

    // ------------------------------------------------------------------ menus

    private void OnAppearance(object sender, RoutedEventArgs e) =>
        new AppearanceWindow { Owner = this }.ShowDialog();

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnHowToExport(object sender, RoutedEventArgs e) =>
        MessageBox.Show(
            this,
            "LogicControl reads Studio 5000's L5X export, not the .ACD project file.\n\n"
            + "1. Open the project in Studio 5000 Logix Designer.\n"
            + "2. File > Save As.\n"
            + "3. Set 'Save as type' to 'Logix Designer XML File (*.L5X)'.\n"
            + "4. Save, then open the .L5X here or drop it on this window.\n\n"
            + "A whole-controller export gives the full picture. A routine, program or AOI exported "
            + "on its own also opens, but checks that need the whole controller are skipped.",
            "How to export an L5X",
            MessageBoxButton.OK,
            MessageBoxImage.Information);

    private void OnShortcuts(object sender, RoutedEventArgs e) =>
        MessageBox.Show(
            this,
            "Files\n"
            + "  Ctrl+O\tOpen an L5X export\n"
            + "  Ctrl+Shift+O\tReopen the last export\n"
            + "  F5\tReload the export\n"
            + "  Ctrl+S\tSave the development set\n"
            + "  Ctrl+Shift+S\tSave the development set as...\n\n"
            + "Tabs\n"
            + "  Ctrl+1 ... Ctrl+9\tOverview, Hardware, Communications, System, Tags, Logic, Findings, Develop, Compare\n\n"
            + "Looking\n"
            + "  Ctrl+F\tFilter every grid\n"
            + "  Esc\tClear the filter\n"
            + "  Ctrl+L\tLadder or neutral text\n"
            + "  Double-click\tA finding or a search result to go to it\n\n"
            + "Logic\n"
            + "  Click\tAn operand to cross-reference it, a JSR or Add-On title to open it\n"
            + "  Ctrl+click, F12\tGo to the rung that writes it; again for the next\n"
            + "  F3, Shift+F3\tNext, previous use\n"
            + "  Shift+F12\tWhy the bit last clicked is off, or on\n"
            + "  Ctrl+G\tGo to a rung, routine, Add-On or tag\n"
            + "  Alt+Left, Alt+Right\tBack, forward (or the mouse's side buttons)\n"
            + "  Ctrl+PgUp, Ctrl+PgDn\tPrevious, next open routine\n"
            + "  Ctrl+W\tClose the routine on screen\n"
            + "  Double-click, F2\tEdit the rung in place\n"
            + "  Enter, or a letter\tWhile editing: type the tag that is picked, or an instruction in a gap\n"
            + "  Arrows, Shift+click\tWhile editing: move along the rung, pick several\n"
            + "  Ctrl+B, Ins, Del\tWhile editing: branch around, add an instruction, delete\n"
            + "  Ctrl+Space\tWhile editing a rung: the names that fit here\n"
            + "  Ctrl+H\tReplace a tag on a rung or through the routine\n"
            + "  Ctrl+D\tTag descriptions on the ladder\n"
            + "  Ctrl+T\tTest the logic offline, on or off\n"
            + "  F8, F9\tIn a test: run or pause, scan once\n"
            + "  Ctrl+Enter, Esc\tKeep the rung you are editing, or leave it as it was\n"
            + "  Right-click\tInsert, delete, XIC/XIO, hold false, copy and the rest\n\n"
            + "Layout\n"
            + "  Ctrl+Shift+N\tShow or hide the Controller Organizer\n\n"
            + "Claude\n"
            + "  Ctrl+Shift+A\tShow or hide the panel\n"
            + "  Enter\tSend (Shift+Enter for a new line)",
            "Keyboard shortcuts",
            MessageBoxButton.OK,
            MessageBoxImage.Information);

    private void OnAbout(object sender, RoutedEventArgs e) =>
        MessageBox.Show(
            this,
            BuildInfo.Describe()
            + "\n\nReads a Rockwell Studio 5000 L5X export and shows its hardware, how it communicates, "
            + "its tags and its logic as ladder, and what looks wrong. Drafts data types, Add-On "
            + "Instructions and routines and writes them as L5X for Studio 5000 to import. It never "
            + "connects to a controller.\n\n"
            + (BuildInfo.ExecutablePath is { } exe ? exe + "\n" : string.Empty)
            + AppPaths.Data + "\n\n" + MemoryUse.Describe() + "\n\n" + BuildInfo.ReleasesPage,
            "About LogicControl",
            MessageBoxButton.OK,
            MessageBoxImage.Information);

    // ------------------------------------------------------------------ updates

    /// <summary>
    /// The update check somebody asked for, which - unlike the one at startup - always answers:
    /// current, switched off, could not reach anything, or here is the new one.
    /// </summary>
    private async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (_checkingForUpdates)
        {
            return;
        }

        _checkingForUpdates = true;
        try
        {
            AppSettings settings = AppSettings.Load(AppPaths.SettingsFile);
            UpdateResult result = await UpdateCheck.RunAsync(settings, BuildInfo.Version);

            if (ViewModel is { } viewModel)
            {
                viewModel.UpdateStatus = result.IsUpdateAvailable ? result.StatusText : null;
            }

            if (result.IsUpdateAvailable)
            {
                ShowUpdateDialog(result);
                return;
            }

            string message = result.Availability switch
            {
                UpdateAvailability.Current => $"{BuildInfo.Version} is the newest published build.",
                UpdateAvailability.TurnedOff =>
                    "The update check is switched off on this machine, so nothing was contacted.\n\n"
                    + $"It is \"checkForUpdates\": false in {AppPaths.SettingsFile}.\n\n"
                    + $"Published builds are at {BuildInfo.ReleasesPage}",
                _ => $"Could not check: {result.Problem}\n\n"
                    + "That is the usual answer on a network with no route out, and it says nothing "
                    + "about whether a newer build exists.",
            };

            MessageBox.Show(
                this,
                message,
                "Check for updates",
                MessageBoxButton.OK,
                result.Availability == UpdateAvailability.Failed ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        finally
        {
            _checkingForUpdates = false;
        }
    }

    /// <summary>The status-bar line re-runs the check: the release it names may have been replaced since.</summary>
    private void OnUpdateStatusClicked(object sender, MouseButtonEventArgs e)
    {
        OnCheckForUpdates(sender, e);
        e.Handled = true;
    }

    private void OnOpenReleases(object sender, RoutedEventArgs e) => Shell.Open(this, BuildInfo.ReleasesPage);

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Fail($"{AppPaths.Logs} could not be opened", ex);
            return;
        }

        Shell.Open(this, AppPaths.Logs);
    }

    private void ShowUpdateDialog(UpdateResult result)
    {
        var dialog = new UpdateWindow(result, InstallLocation.Describe(BuildInfo.ExecutablePath), BlockedReason())
        {
            Owner = this,
        };

        dialog.ShowDialog();

        if (dialog.StatusAfterClose is { } status && ViewModel is { } viewModel)
        {
            viewModel.UpdateStatus = status;
        }

        if (dialog.ShouldShutdown)
        {
            Application.Current.Shutdown();
        }
    }

    /// <summary>
    /// Why this is not a moment to replace the application, or null. An update closes LogicControl,
    /// and unsaved drafts would go with it - so they are saved first, by the person who wrote them.
    /// </summary>
    private string? BlockedReason() =>
        Develop is { IsDirty: true, IsEmpty: false }
            ? "The development set has unsaved changes. Updating closes LogicControl, and they would be lost. "
                + "Save them first (File > Save development set), then check again."
            : null;

    /// <summary>A command over a delegate, for the window's own key bindings.</summary>
    private sealed class RelayKey(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => action();
    }
}
