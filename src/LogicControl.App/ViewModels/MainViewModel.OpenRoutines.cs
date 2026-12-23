using System.Collections.ObjectModel;
using LogicControl.App.Composition;
using LogicControl.Core.Analysis;
using LogicControl.Core.Model;

namespace LogicControl.App.ViewModels;

// The routines open on the Logic tab, one on screen. Whatever shows a routine - a jump, the
// organizer, Back - opens it here or comes back to it, so nothing else has to know about tabs.
public sealed partial class MainViewModel
{
    /// <summary>More than this and the one looked at longest ago closes. Closing loses nothing: edits are drafts.</summary>
    internal const int MostOpenRoutines = 20;

    private long _used;

    public ObservableCollection<OpenRoutineViewModel> OpenRoutines { get; } = [];

    /// <summary>One on its own needs no tabs.</summary>
    public bool HasSeveralRoutines => OpenRoutines.Count > 1;

    /// <summary>The window says which line is at the top, for coming back to it; null when it cannot tell.</summary>
    public Func<int?>? TopLine { get; set; }

    /// <summary>A routine was come back to: this line goes at the top again.</summary>
    public event EventHandler<int>? TopLineRequested;

    public RelayParameterCommand ShowRoutineCommand { get; private set; } = null!;

    /// <summary>Closes a tab, or the one on screen. The last one stays.</summary>
    public RelayParameterCommand CloseRoutineCommand { get; private set; } = null!;

    public RelayParameterCommand CloseOtherRoutinesCommand { get; private set; } = null!;

    public RelayCommand NextRoutineCommand { get; private set; } = null!;

    public RelayCommand PreviousRoutineCommand { get; private set; } = null!;

    private OpenRoutineViewModel? CurrentRoutine => OpenRoutines.FirstOrDefault(r => r.IsCurrent);

    private void BuildOpenRoutineCommands()
    {
        ShowRoutineCommand = new RelayParameterCommand(o => ShowRoutine(o as OpenRoutineViewModel), o => o is OpenRoutineViewModel);
        CloseRoutineCommand = new RelayParameterCommand(o => CloseRoutine(o as OpenRoutineViewModel ?? CurrentRoutine), _ => HasSeveralRoutines);
        CloseOtherRoutinesCommand = new RelayParameterCommand(o => CloseOthers(o as OpenRoutineViewModel ?? CurrentRoutine), _ => HasSeveralRoutines);
        NextRoutineCommand = new RelayCommand(() => StepRoutine(1), () => HasSeveralRoutines);
        PreviousRoutineCommand = new RelayCommand(() => StepRoutine(-1), () => HasSeveralRoutines);
        OpenRoutines.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSeveralRoutines));
            CloseRoutineCommand.NotifyCanExecuteChanged();
            CloseOtherRoutinesCommand.NotifyCanExecuteChanged();
            NextRoutineCommand.NotifyCanExecuteChanged();
            PreviousRoutineCommand.NotifyCanExecuteChanged();
        };
    }

    /// <summary>Another routine is about to be shown: how this one was left.</summary>
    private void LeaveRoutine()
    {
        if (CurrentRoutine is { } tab && ReferenceEquals(tab.Routine, _routine?.Routine))
        {
            tab.Location = SelectedLine is { ProjectLocation: >= 0 and var at } ? at : null;
            tab.Top = TopLine?.Invoke() ?? tab.Top;
        }
    }

    /// <summary>The routine on screen changed: its tab is the current one, and there is one.</summary>
    private void MarkOpenRoutine()
    {
        if (_routine?.Routine is not { } routine)
        {
            return;
        }

        OpenRoutineViewModel? tab = OpenRoutines.FirstOrDefault(r => ReferenceEquals(r.Routine, routine));
        if (tab is null)
        {
            tab = new OpenRoutineViewModel(routine);
            OpenRoutines.Add(tab);
        }

        tab.Used = ++_used;
        foreach (OpenRoutineViewModel r in OpenRoutines)
        {
            r.IsCurrent = ReferenceEquals(r, tab);
        }

        if (OpenRoutines.Count > MostOpenRoutines)
        {
            OpenRoutines.Remove(OpenRoutines.MinBy(r => r.Used)!);
        }
    }

    private void ShowRoutine(OpenRoutineViewModel? tab)
    {
        if (tab is null || tab.IsCurrent)
        {
            return;
        }

        Remember();
        ComeBackTo(tab);
    }

    /// <summary>Shows a routine as it was left, rather than at a rung somebody asked for.</summary>
    private void ComeBackTo(OpenRoutineViewModel tab)
    {
        LogicMessage = null;
        LeaveRoutine();
        KeepRungEdit();
        Routine = ViewOf(tab.Routine);
        _routine!.Highlight(tab.Location);
        References.Mark(tab.Title, tab.Location);
        SelectedTab = LogicTab;
        if (_routine.Lines.Count > 0)
        {
            TopLineRequested?.Invoke(this, Math.Clamp(tab.Top, 0, _routine.Lines.Count - 1));
        }
    }

    private void CloseRoutine(OpenRoutineViewModel? tab)
    {
        if (tab is null || !HasSeveralRoutines || !OpenRoutines.Contains(tab))
        {
            return;
        }

        if (tab.IsCurrent)
        {
            // Back opens it again.
            Remember();
            ComeBackTo(OpenRoutines.Where(r => !ReferenceEquals(r, tab)).MaxBy(r => r.Used)!);
        }

        OpenRoutines.Remove(tab);
    }

    private void CloseOthers(OpenRoutineViewModel? kept)
    {
        if (kept is null)
        {
            return;
        }

        ShowRoutine(kept);
        foreach (OpenRoutineViewModel other in OpenRoutines.Where(r => !ReferenceEquals(r, kept)).ToList())
        {
            OpenRoutines.Remove(other);
        }
    }

    private void StepRoutine(int by)
    {
        if (CurrentRoutine is { } tab)
        {
            ShowRoutine(OpenRoutines[(OpenRoutines.IndexOf(tab) + by + OpenRoutines.Count) % OpenRoutines.Count]);
        }
    }

    /// <summary>
    /// Another export was read. The same controller's keeps its tabs, on the routines as they are
    /// now; one that is gone closes.
    /// </summary>
    private void ResetOpenRoutines(bool same, LogicReferences? logic)
    {
        LeaveRoutine();
        foreach (OpenRoutineViewModel tab in OpenRoutines.ToList())
        {
            if (same && logic?.Routine(tab.Title) is { } again)
            {
                tab.Routine = again;
            }
            else
            {
                OpenRoutines.Remove(tab);
            }
        }
    }
}
