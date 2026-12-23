using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LogicControl.App.ViewModels;
using LogicControl.Core.Logic;

namespace LogicControl.App.Views;

/// <summary>
/// The Logic tab's part of the window's code-behind: its keys, clicks in structured text, the
/// right-click menu on a rung, and the height of the cross-reference pane.
/// </summary>
public partial class MainWindow
{
    /// <summary>When the view last jumped to a rung - see <see cref="OnLogicLineMouseDown"/>.</summary>
    private long _jumpedAt;

    private GridLength _referencesHeight = new(220);

    private void BindLogicKeys()
    {
        void Bind(Key key, ModifierKeys modifiers, Action<MainViewModel> run) =>
            InputBindings.Add(new KeyBinding(new RelayKey(() =>
            {
                if (ViewModel is { HasProject: true } vm)
                {
                    run(vm);
                }
            }), key, modifiers));

        Bind(Key.Left, ModifierKeys.Alt, vm => vm.BackCommand.Execute(null));
        Bind(Key.Right, ModifierKeys.Alt, vm => vm.ForwardCommand.Execute(null));
        Bind(Key.G, ModifierKeys.Control, _ => ShowGoTo());
        Bind(Key.F12, ModifierKeys.None, vm => vm.GoToWriterCommand.Execute(null));
        Bind(Key.F12, ModifierKeys.Shift, vm => vm.WhyCommand.Execute(null));
        Bind(Key.F3, ModifierKeys.None, vm => vm.NextUseCommand.Execute(null));
        Bind(Key.F3, ModifierKeys.Shift, vm => vm.PreviousUseCommand.Execute(null));
        Bind(Key.F2, ModifierKeys.None, vm =>
        {
            if (vm.SelectedTab == MainViewModel.LogicTab)
            {
                vm.EditHereCommand.Execute(null);
            }
        });

        Bind(Key.T, ModifierKeys.Control, vm =>
        {
            vm.SelectedTab = MainViewModel.LogicTab;
            vm.Test.ToggleCommand.Execute(null);
        });
        Bind(Key.H, ModifierKeys.Control, vm =>
        {
            if (vm.SelectedTab == MainViewModel.LogicTab)
            {
                ShowReplace(null);
            }
        });
        Bind(Key.D, ModifierKeys.Control, vm => vm.ShowDescriptions = !vm.ShowDescriptions);
        Bind(Key.F8, ModifierKeys.None, vm => RunIfAble(vm.Test.RunCommand));
        Bind(Key.F9, ModifierKeys.None, vm => RunIfAble(vm.Test.ScanCommand));

        // On the way down: scrolling would take these keys first.
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && ViewModel is { HasProject: true, SelectedTab: MainViewModel.LogicTab } vm
                && e.Key is Key.PageUp or Key.PageDown or Key.W)
            {
                e.Handled = true;
                if (e.Key == Key.W)
                {
                    vm.CloseRoutineCommand.Execute(null);
                }
                else
                {
                    RunIfAble(e.Key == Key.PageUp ? vm.PreviousRoutineCommand : vm.NextRoutineCommand);
                }
            }
        };

        PreviewMouseDown += (_, e) =>
        {
            if (ViewModel is { } vm && e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2)
            {
                (e.ChangedButton == MouseButton.XButton1 ? vm.BackCommand : vm.ForwardCommand).Execute(null);
                e.Handled = true;
            }
        };
    }

    // ------------------------------------------------------------------ go to

    private void OnGoTo(object sender, RoutedEventArgs e) => ShowGoTo();

    private void ShowGoTo()
    {
        ViewModel?.GoTo.Open();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            GoToBox.Focus();
            GoToBox.SelectAll();
        });
    }

    /// <summary>Clicking anywhere else puts the box away.</summary>
    private void OnGoToFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && ViewModel is { } vm)
        {
            vm.GoTo.IsOpen = false;
        }
    }

    private void OnGoToSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GoToList.SelectedItem is { } item)
        {
            GoToList.ScrollIntoView(item);
        }
    }

    private void OnGoToClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject at && ItemsControl.ContainerFromElement(GoToList, at) is ListBoxItem)
        {
            ViewModel?.GoTo.Go();
        }
    }

    // ------------------------------------------------------------------ open routines

    private void OnRoutineTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: OpenRoutineViewModel tab } || ViewModel is not { } vm)
        {
            return;
        }

        switch (e.ChangedButton)
        {
            case MouseButton.Left:
                vm.ShowRoutineCommand.Execute(tab);
                e.Handled = true;
                break;
            case MouseButton.Middle:
                vm.CloseRoutineCommand.Execute(tab);
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    private void OnRoutineTabRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OpenRoutineViewModel tab } at && ViewModel is { } vm)
        {
            var menu = new ContextMenu { PlacementTarget = at };
            Add(menu, "Close", () => vm.CloseRoutineCommand.Execute(tab), "Middle click");
            Add(menu, "Close the others", () => vm.CloseOtherRoutinesCommand.Execute(tab));
            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ cross-reference

    private void OnReferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ReferencesViewModel references)
        {
            return;
        }

        if (e.PropertyName == nameof(ReferencesViewModel.IsOpen))
        {
            SizeLogicPane();
        }
        else if (e.PropertyName == nameof(ReferencesViewModel.Selected) && references.Selected is { } row)
        {
            ReferenceGrid.ScrollIntoView(row);
        }
    }

    /// <summary>
    /// The cross-reference and the trace share a row. A row with a height keeps its space even with
    /// nothing in it, so closed is zero; the height it was dragged to is kept for next time.
    /// </summary>
    private void SizeLogicPane()
    {
        bool open = ViewModel?.IsLogicPaneOpen == true;
        if (open == ReferencesRow.Height.Value > 0)
        {
            return;
        }

        if (!open)
        {
            _referencesHeight = ReferencesRow.Height;
        }

        ReferencesRow.MinHeight = open ? 90 : 0;
        ReferencesRow.Height = open ? _referencesHeight : new GridLength(0);
    }

    // ------------------------------------------------------------------ why is it off

    private void OnTraceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TraceViewModel.IsOpen))
        {
            SizeLogicPane();
        }
    }

    /// <summary>A click on a line goes to its rung; one on the arrow only opens or closes it.</summary>
    private void OnTraceClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: TraceRowViewModel row } at && at.TemplatedParent is not System.Windows.Controls.Primitives.ToggleButton)
        {
            ViewModel?.GoToTrace(row);
        }
    }

    private void OnTraceKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TraceTree.SelectedItem is TraceRowViewModel row)
        {
            ViewModel?.GoToTrace(row);
            e.Handled = true;
        }
    }

    private void OnReferenceClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject at
            && ItemsControl.ContainerFromElement(ReferenceGrid, at) is DataGridRow { Item: ReferenceRowViewModel row })
        {
            ViewModel?.GoToUse(row);
        }
    }

    private void OnReferenceKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ReferenceGrid.SelectedItem is ReferenceRowViewModel row)
        {
            ViewModel?.GoToUse(row);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ test mode

    private DispatcherTimer? _testTimer;
    private long _testAt;

    private static void RunIfAble(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    /// <summary>The test scans on this timer while it runs, below input so that the window never waits for it.</summary>
    private void OnTestChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not TestViewModel test)
        {
            return;
        }

        if (e.PropertyName == nameof(TestViewModel.IsRunning))
        {
            if (_testTimer is null)
            {
                _testTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
                _testTimer.Tick += (_, _) =>
                {
                    long now = Environment.TickCount64;
                    long passed = now - _testAt;
                    _testAt = now;
                    ViewModel?.Test.Advance(passed);
                };
            }

            _testAt = Environment.TickCount64;
            _testTimer.IsEnabled = test.IsRunning;
        }
        else if (e.PropertyName == nameof(TestViewModel.SelectedWatch) && test.SelectedWatch is { } row)
        {
            WatchList.ScrollIntoView(row);
        }
    }

    private void FocusWatchedValue()
    {
        WatchList.UpdateLayout();
        if (WatchList.SelectedItem is { } row && WatchList.ItemContainerGenerator.ContainerFromItem(row) is DependencyObject container)
        {
            FirstBox(container)?.Focus();
        }
    }

    private static TextBox? FirstBox(DependencyObject under)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(under, i);
            if ((child as TextBox ?? FirstBox(child)) is { } box)
            {
                return box;
            }
        }

        return null;
    }

    private void OnIssueClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox list && e.OriginalSource is DependencyObject at && ItemsControl.ContainerFromElement(list, at) is ListBoxItem { DataContext: { } issue })
        {
            ViewModel?.GoToIssueCommand.Execute(issue);
        }
    }

    private void OnWatchFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: WatchRowViewModel row } box)
        {
            row.IsEditing = true;
            box.SelectAll();
        }
    }

    private void OnWatchLeft(object sender, KeyboardFocusChangedEventArgs e) => EndWatchEdit(sender as TextBox, keep: false);

    private void OnWatchKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            EndWatchEdit(sender as TextBox, keep: e.Key == Key.Enter);
            e.Handled = true;
        }
        else if (sender is TextBox { DataContext: WatchRowViewModel row })
        {
            // After Enter the box shows the live value again, until something is typed.
            row.IsEditing = true;
        }
    }

    private static void EndWatchEdit(TextBox? box, bool keep)
    {
        if (box is not { DataContext: WatchRowViewModel row } || box.GetBindingExpression(TextBox.TextProperty) is not { } binding)
        {
            return;
        }

        row.IsEditing = false;
        if (keep)
        {
            binding.UpdateSource();
        }

        binding.UpdateTarget();
        if (keep)
        {
            box.SelectAll();
        }
    }

    /// <summary>What a test adds to an operand's right-click menu.</summary>
    private static void AddTestItems(ContextMenu menu, MainViewModel vm, string operand)
    {
        if (vm.Test.PointOf(operand) is not { IsValue: true } point)
        {
            return;
        }

        if (point.IsBool)
        {
            Add(menu, point.IsOn ? "Turn off" : "Turn on", () => vm.Test.Click(operand), "Click");
            Add(menu, "Force on", () => vm.Test.Force(operand, "1"));
            Add(menu, "Force off", () => vm.Test.Force(operand, "0"));
        }
        else
        {
            Add(menu, $"Force at {point.Text}", () => vm.Test.Force(operand, null));
        }

        if (point.IsForced)
        {
            Add(menu, "Release the force", () => vm.Test.Release(operand));
        }

        Add(menu, "Add to watch", () => vm.Test.Watch(operand));
        menu.Items.Add(new Separator());
    }

    // ------------------------------------------------------------------ rungs

    /// <summary>A click marks the rung; a double-click edits it in place.</summary>
    private void OnLogicLineMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LogicLineViewModel line } || ViewModel is not { } vm)
        {
            return;
        }

        // In a test, two quick clicks on an operand turn it over twice.
        if (vm.Test.IsOn && (e.OriginalSource as LadderRungView)?.PointerTarget?.Operand is not null)
        {
            vm.SelectLine(line);
            return;
        }

        // The first click of a double-click on a JSR has already gone somewhere else: the second
        // lands on whatever rung is there now, which nobody asked to edit.
        if (e.ClickCount == 2 && Environment.TickCount64 - _jumpedAt > 600)
        {
            vm.EditHereCommand.Execute(line);
            e.Handled = true;
        }
        else if (e.ClickCount == 1)
        {
            vm.SelectLine(line);
        }
    }

    /// <summary>Puts the caret in the rung's text as its editor opens, when there is no ladder to edit instead.</summary>
    private void OnRungBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: RungEditViewModel { CanEditLadder: false } } box)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                box.Focus();
                box.CaretIndex = box.Text.Length;
                (VisualParentOf<Border>(box) ?? (FrameworkElement)box).BringIntoView();
            });
        }
    }

    private static T? VisualParentOf<T>(DependencyObject child)
        where T : DependencyObject
    {
        DependencyObject? at = ParentOf(child);
        while (at is not null and not T)
        {
            at = ParentOf(at);
        }

        return at as T;
    }

    /// <summary>In text and structured text: the tag under the pointer is followed, as an operand in the ladder is.</summary>
    private void OnSegmentClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is not { } vm || e.ClickCount > 1 || NameAt(sender as TextBlock, e) is not { } name)
        {
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            vm.GoToWriterCommand.Execute(name);
        }
        else
        {
            vm.FollowName(name);
        }
    }

    private static string? NameAt(TextBlock? block, MouseEventArgs e)
    {
        if (block is not { DataContext: SegmentViewModel { Kind: "Operand" } segment }
            || block.GetPositionFromPoint(e.GetPosition(block), snapToText: false) is not { } at)
        {
            return null;
        }

        int index = at.GetTextInRun(LogicalDirection.Backward).Length;
        return (TagReference.At(segment.Text, index) ?? TagReference.At(segment.Text, index - 1))?.Path;
    }

    private void OnLogicLineRightClick(object sender, MouseButtonEventArgs e)
    {
        // Inside the rung's editor the text box has its own menu.
        if (sender is not FrameworkElement { DataContext: LogicLineViewModel line } row || ViewModel is not { } vm
            || e.OriginalSource is FrameworkElement { DataContext: RungEditViewModel })
        {
            return;
        }

        vm.SelectLine(line);
        LadderTarget? target = (e.OriginalSource as LadderRungView)?.PointerTarget
            ?? (NameAt(e.OriginalSource as TextBlock, e) is { } name ? new LadderTarget(null, name) : null);

        var menu = new ContextMenu { PlacementTarget = row };
        AddTargetItems(menu, vm, line, target);
        AddRungItems(menu, vm, line);
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void AddTargetItems(ContextMenu menu, MainViewModel vm, LogicLineViewModel line, LadderTarget? target)
    {
        if (target is null)
        {
            return;
        }

        if (target.Operand is { } tested)
        {
            AddTestItems(menu, vm, tested);
        }

        if (vm.CallTarget(target) is { } called)
        {
            Add(menu, $"Open {called.QualifiedName}", () => vm.Follow(target));
        }

        if (target.Operand is { } operand && TagReference.BaseNames(operand).Count > 0)
        {
            if (WhyText(vm, target, operand) is { } why)
            {
                Add(menu, why, () => vm.WhyCommand.Execute(operand), "Shift+F12");
            }

            Add(menu, $"Go to where {operand} is written", () => vm.GoToWriterCommand.Execute(operand), "Ctrl+click");
            Add(menu, $"Cross-reference {operand}", () => vm.CrossReferenceCommand.Execute(operand), vm.Test.IsOn ? null : "Click");
            Add(menu, "Show in Tags", () => vm.ShowOperandCommand.Execute(operand));
            Add(menu, "Search all logic for it", () =>
            {
                vm.Search.Query = operand;
                vm.Search.WholeTag = false;
                vm.SelectedTab = MainViewModel.SearchTab;
                vm.Search.Search();
            });
            Add(menu, "Copy name", () => Copy(operand));
            if (vm.CanChange(line) && TagReplace.IsTag(operand))
            {
                Add(menu, $"Replace {operand}...", () => ShowReplace(operand), "Ctrl+H");
            }
        }

        if (target.Instruction is { } instruction && vm.CanChange(line))
        {
            foreach (string other in RungEdit.Alternatives(instruction.Mnemonic))
            {
                Add(menu, $"Change {instruction.Mnemonic} to {other}", () => vm.ChangeInstruction(line, instruction, other));
            }
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }
    }

    /// <summary>Asked only of what can be a bit: in a test that is known, otherwise the instruction says.</summary>
    private static string? WhyText(MainViewModel vm, LadderTarget target, string operand)
    {
        bool bit = target.Instruction?.Mnemonic.ToUpperInvariant() is "XIC" or "XIO" or "OTE" or "OTL" or "OTU" or "ONS" or "OSR" or "OSF";
        return vm.Test.PointOf(operand) is { } point
            ? point.IsBool || (bit && point.IsValue) ? $"Why is {operand} {(point.IsOn ? "on" : "off")}?" : null
            : bit || target.Instruction is not { } i || !InstructionCatalog.IsKnown(i.Mnemonic) ? $"Why is {operand} off, or on?" : null;
    }

    private static void AddRungItems(ContextMenu menu, MainViewModel vm, LogicLineViewModel line)
    {
        if (line.RungText is not { } text)
        {
            if (menu.Items.Count == 0)
            {
                Add(menu, "Copy line", () => Copy(string.Concat(line.Segments.Select(s => s.Text))));
            }

            return;
        }

        bool can = vm.CanChange(line);
        Add(menu, "Edit rung", () => vm.EditHereCommand.Execute(line), "F2", can);
        Add(menu, "Insert rung above", () => vm.InsertAboveCommand.Execute(line), null, can);
        Add(menu, "Insert rung below", () => vm.InsertBelowCommand.Execute(line), null, can);
        Add(menu, RungEdit.IsHeldFalse(text) ? "Take the AFI off" : "Hold rung false (AFI)", () => vm.ToggleHeldFalseCommand.Execute(line), null, can);
        Add(menu, "Delete rung", () => vm.DeleteRungCommand.Execute(line), null, can);
        if (vm.RestoreRungCommand.CanExecute(line))
        {
            Add(menu, "Put back as in the project", () => vm.RestoreRungCommand.Execute(line));
        }

        menu.Items.Add(new Separator());
        Add(menu, "Copy rung", () => Copy(text));
        Add(menu, "Paste as new rung below", () => vm.PasteBelow(line, Pasted()), null, can && Pasted().Contains('(', StringComparison.Ordinal));
        menu.Items.Add(new Separator());
        Add(menu, "Ask Claude about this rung", () => vm.Assistant.AskCommand.Execute(
            $"Explain rung {line.Number} of {vm.Routine?.Title}: what it does, what drives it, and anything that looks wrong.\n\n{text}"));
    }

    private static void Add(ContextMenu menu, string header, Action run, string? gesture = null, bool enabled = true)
    {
        // An underscore in a tag name is an access key to WPF unless it is doubled.
        var item = new MenuItem { Header = header.Replace("_", "__", StringComparison.Ordinal), InputGestureText = gesture ?? string.Empty, IsEnabled = enabled };
        item.Click += (_, _) => run();
        menu.Items.Add(item);
    }

    private static void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another program has the clipboard open; pressing again works.
        }
    }

    private static string Pasted()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return string.Empty;
        }
    }
}
