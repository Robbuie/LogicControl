using System.Globalization;
using LogicControl.App.Composition;
using LogicControl.Core.Analysis;
using LogicControl.Core.Model;

namespace LogicControl.App.ViewModels;

/// <summary>
/// Ctrl+G: type a rung number, a routine, a routine and a rung ("Motors 12"), an Add-On or a tag,
/// and go to it.
/// </summary>
public sealed class GoToViewModel : ObservableObject
{
    public const int Limit = 60;

    private readonly Func<ProjectAnalysis?> _analysis;
    private readonly Func<RoutineInfo?> _here;
    private readonly Action<GoToItem> _go;
    private bool _isOpen;
    private string _query = string.Empty;
    private IReadOnlyList<GoToItem> _results = [];
    private GoToItem? _selected;

    public GoToViewModel(Func<ProjectAnalysis?> analysis, Func<RoutineInfo?> here, Action<GoToItem> go)
    {
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
        _here = here ?? throw new ArgumentNullException(nameof(here));
        _go = go ?? throw new ArgumentNullException(nameof(go));
        GoCommand = new RelayCommand(Go);
        CloseCommand = new RelayCommand(() => IsOpen = false);
        NextCommand = new RelayCommand(() => Step(1));
        PreviousCommand = new RelayCommand(() => Step(-1));
    }

    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                Look();
            }
        }
    }

    public IReadOnlyList<GoToItem> Results
    {
        get => _results;
        private set => SetProperty(ref _results, value);
    }

    public GoToItem? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public RelayCommand GoCommand { get; }

    public RelayCommand CloseCommand { get; }

    public RelayCommand NextCommand { get; }

    public RelayCommand PreviousCommand { get; }

    public void Open()
    {
        if (_analysis() is null)
        {
            return;
        }

        Look();
        IsOpen = true;
    }

    public void Go()
    {
        if (_selected is { } item)
        {
            IsOpen = false;
            _go(item);
        }
    }

    private void Step(int by)
    {
        if (_results.Count > 0)
        {
            int at = _selected is null ? -1 : _results.ToList().IndexOf(_selected);
            Selected = _results[Math.Clamp(at + by, 0, _results.Count - 1)];
        }
    }

    private void Look()
    {
        Results = _analysis() is { } a ? Find(a.Project, _here(), _query) : [];
        Selected = _results.FirstOrDefault();
    }

    internal static IReadOnlyList<GoToItem> Find(PlcProject project, RoutineInfo? here, string query)
    {
        string q = query.Trim();
        var found = new List<GoToItem>();

        // "12" is a rung of the routine on screen; "Motors 12" a rung of another.
        int space = q.LastIndexOf(' ');
        string last = q[(space + 1)..];
        int? number = int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
        if (number is { } rung && space < 0 && here is not null && Has(here, rung))
        {
            found.Add(ItemOf(here, rung));
        }

        string name = number is not null && space > 0 ? q[..space].Trim() : q;
        IEnumerable<(RoutineInfo Routine, int Rank)> routines = project.AllRoutines
            .Select(r => (r, Rank(name, r.OwnerIsAoi ? r.Owner : r.Name, r.QualifiedName)))
            .Where(r => r.Item2 >= 0);
        found.AddRange(routines
            .Where(r => number is null || space < 0 || Has(r.Routine, number.Value))
            .OrderBy(r => r.Rank)
            .Take(Limit)
            .Select(r => ItemOf(r.Routine, space > 0 ? number : null)));

        if (q.Length > 0)
        {
            // A member is typed after its tag's name: "Robot.Ready" finds Robot, at .Ready.
            int cut = q.IndexOfAny(['.', '[']);
            string tagName = cut > 0 ? q[..cut] : q;
            string rest = cut > 0 ? q[cut..] : string.Empty;
            found.AddRange(project.AllTags
                .Select(t => (Tag: t, Rank: rest.Length > 0
                    ? string.Equals(t.Name, tagName, StringComparison.OrdinalIgnoreCase) ? 0 : -1
                    : Rank(q, t.Name, t.Description ?? string.Empty)))
                .Where(t => t.Rank >= 0)
                .OrderBy(t => t.Rank)
                .ThenBy(t => t.Tag.Name, StringComparer.OrdinalIgnoreCase)
                .Take(Limit)
                .Select(t => new GoToItem("Tag", t.Tag.Name + rest, $"{t.Tag.DataType ?? "alias"} · {t.Tag.Scope ?? "controller"}{(t.Tag.Description is { } d ? $" · {d.ReplaceLineEndings(" ")}" : string.Empty)}")
                { Tag = t.Tag, Rest = rest }));
        }

        return [.. found.Take(Limit)];
    }

    private static GoToItem ItemOf(RoutineInfo r, int? location) => new(
        r.OwnerIsAoi ? "Add-On" : "Routine",
        r.QualifiedName + (location is { } at ? $"  {(r.Language == RoutineLanguage.StructuredText ? "line" : "rung")} {at.ToString(CultureInfo.InvariantCulture)}" : string.Empty),
        r.Language == RoutineLanguage.StructuredText ? $"{r.StructuredText.Count} lines" : $"{r.Rungs.Count} rungs")
    { Routine = r, Location = location };

    private static bool Has(RoutineInfo r, int location) =>
        r.Language == RoutineLanguage.StructuredText ? location < r.StructuredText.Count : r.Rungs.Any(x => x.Number == location);

    /// <summary>0 the name itself, 1 it starts so, 2 it contains it, 3 only the longer text does; -1 no match.</summary>
    private static int Rank(string query, string name, string more) =>
        string.Equals(name, query, StringComparison.OrdinalIgnoreCase) ? 0
        : name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1
        : name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 2
        : more.Contains(query, StringComparison.OrdinalIgnoreCase) ? 3
        : -1;
}

/// <summary>Somewhere to go: a routine (at a rung), or a tag to cross-reference.</summary>
public sealed record GoToItem(string Kind, string Title, string Detail)
{
    public RoutineInfo? Routine { get; init; }

    public int? Location { get; init; }

    public TagInfo? Tag { get; init; }

    /// <summary>The member typed after the tag's name: <c>.Ready</c>.</summary>
    public string Rest { get; init; } = string.Empty;
}
