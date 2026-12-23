using LogicControl.App.Composition;
using LogicControl.Core.Model;

namespace LogicControl.App.ViewModels;

/// <summary>A routine kept open on the Logic tab, and where it was left.</summary>
public sealed class OpenRoutineViewModel(RoutineInfo routine) : ObservableObject
{
    private bool _isCurrent;

    /// <summary>The project's routine; another one after the export is read again.</summary>
    public RoutineInfo Routine { get; internal set; } = routine;

    public string Title => Routine.QualifiedName;

    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => SetProperty(ref _isCurrent, value);
    }

    /// <summary>The rung that was marked, as the project numbers it.</summary>
    internal int? Location { get; set; }

    /// <summary>The first line that was in view.</summary>
    internal int Top { get; set; }

    /// <summary>Higher is more recent.</summary>
    internal long Used { get; set; }
}
