using System.Globalization;
using LogicControl.App.Composition;
using LogicControl.Core.Analysis;
using LogicControl.Core.Reports;

namespace LogicControl.App.ViewModels;

/// <summary>
/// The Alarms tab: every alarm the project raises - the GUI's alarm table and the diagnostic
/// calls - with its text, how it behaves, what has to be true for it to come on and what resets
/// it. A row opens the rung that raises it.
///
/// <para>Programs whose alarms are identical (four robots from one template) are shown once, with
/// the others named in "Same as", unless <see cref="ShowEveryProgram"/> is on. Unassigned slots
/// that nothing sets are hidden unless <see cref="ShowPlaceholders"/> is on.</para>
/// </summary>
public sealed class AlarmsViewModel : ObservableObject
{
    /// <summary>"All", "GUI table", "Diagnostics" - the source picker's choices, in order.</summary>
    public static IReadOnlyList<string> SourceChoices { get; } = ["All alarms", "GUI alarm table", "Diagnostic calls"];

    private readonly Func<ProjectAnalysis?> _analysis;
    private IReadOnlyList<AlarmRowViewModel> _all = [];
    private IReadOnlyList<AlarmRowViewModel> _rows = [];
    private string _query = string.Empty;
    private int _source;
    private bool _onlyProblems;
    private bool _showPlaceholders;
    private bool _showEveryProgram;

    public AlarmsViewModel(Func<ProjectAnalysis?> analysis)
    {
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
        ClearQueryCommand = new RelayCommand(() => Query = string.Empty);
    }

    public IReadOnlyList<AlarmRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>Text, number, program, condition or tag - matched anywhere in the row.</summary>
    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                Apply();
            }
        }
    }

    /// <summary>Index into <see cref="SourceChoices"/>.</summary>
    public int Source
    {
        get => _source;
        set
        {
            if (SetProperty(ref _source, Math.Clamp(value, 0, SourceChoices.Count - 1)))
            {
                Apply();
            }
        }
    }

    /// <summary>Only alarms worth a look: no text, text but nothing sets it, or switched off.</summary>
    public bool OnlyProblems
    {
        get => _onlyProblems;
        set
        {
            if (SetProperty(ref _onlyProblems, value))
            {
                Apply();
            }
        }
    }

    public bool ShowPlaceholders
    {
        get => _showPlaceholders;
        set
        {
            if (SetProperty(ref _showPlaceholders, value))
            {
                Apply();
            }
        }
    }

    public bool ShowEveryProgram
    {
        get => _showEveryProgram;
        set
        {
            if (SetProperty(ref _showEveryProgram, value))
            {
                Apply();
            }
        }
    }

    public RelayCommand ClearQueryCommand { get; }

    /// <summary>The tab's header: "Alarms  412" - the alarms there are, not the rows on screen.</summary>
    public string Header => _all.Count == 0 ? "Alarms" : $"Alarms  {Count(_all.Count(r => !r.Entry.IsPlaceholder))}";

    public bool HasAlarms => _all.Count > 0;

    public string Summary
    {
        get
        {
            if (_analysis() is null)
            {
                return string.Empty;
            }

            if (_all.Count == 0)
            {
                return "No alarms found. LogicControl looks for an AlarmActive table (16 alarms a word, text in the bit descriptions) "
                    + "and JSR(zZ999_Diagnostics,...,kAlarm[N],...) calls with <Alarm[N]: text> in the rung comment.";
            }

            int table = _all.Count(r => r.Entry.Source == AlarmSource.Table && !r.Entry.IsPlaceholder);
            int diag = _all.Count(r => r.Entry.Source == AlarmSource.Diagnostic);
            int problems = _all.Count(r => r.IsProblem);
            return $"{Count(table)} GUI table alarm{Plural(table)} and {Count(diag)} diagnostic call{Plural(diag)}; "
                + $"{Count(problems)} worth a look. Showing {Count(_rows.Count)}. Double-click a row to open the rung that raises it.";
        }
    }

    /// <summary>A project was opened or closed.</summary>
    public void Refresh()
    {
        ProjectAnalysis? analysis = _analysis();
        _all = analysis is null
            ? []
            : analysis.Alarms.Entries.Select(e => new AlarmRowViewModel(e, AlarmReport.SameAs(analysis.Alarms, e.Program))).ToList();
        Apply();
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(HasAlarms));
    }

    private void Apply()
    {
        ProjectAnalysis? analysis = _analysis();
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!_showEveryProgram && analysis is not null)
        {
            // Show the first program of each identical group; the rows name the others.
            foreach (IReadOnlyList<string> group in analysis.Alarms.IdenticalPrograms)
            {
                hidden.UnionWith(group.Skip(1));
            }
        }

        string q = _query.Trim();
        Rows = _all
            .Where(r => _showPlaceholders || !(r.Entry.IsPlaceholder && r.Entry.Behaviour == AlarmBehaviour.NotDriven))
            .Where(r => !hidden.Contains(r.Program))
            .Where(r => _source switch
            {
                1 => r.Entry.Source == AlarmSource.Table,
                2 => r.Entry.Source == AlarmSource.Diagnostic,
                _ => true,
            })
            .Where(r => !_onlyProblems || r.IsProblem)
            .Where(r => q.Length == 0 || r.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        OnPropertyChanged(nameof(Summary));
    }

    private static string Count(int n) => n.ToString("N0", CultureInfo.CurrentCulture);

    private static string Plural(int n) => n == 1 ? string.Empty : "s";
}

/// <summary>One alarm on the Alarms tab.</summary>
public sealed class AlarmRowViewModel
{
    public AlarmRowViewModel(AlarmEntry entry, string sameAs)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        SameAs = sameAs ?? string.Empty;
        SearchText = string.Join(
            ' ', entry.Program, Number, entry.Address, entry.Text, entry.Remedy, entry.Category, entry.BehaviourText, entry.Conditions, ResetBy, SameAs);
    }

    public AlarmEntry Entry { get; }

    public string Program => Entry.Program;

    public string Source => Entry.SourceText;

    public int Number => Entry.Number;

    public string Address => Entry.Address;

    public string Text => Entry.Text ?? "(no text)";

    public string Remedy => Entry.Remedy ?? string.Empty;

    public string Category => Entry.Category ?? string.Empty;

    public string Behaviour => Entry.BehaviourText;

    public string Conditions => Entry.Conditions ?? string.Empty;

    public string ResetBy => string.Join(", ", Entry.ResetBy);

    public string SameAs { get; }

    public IReadOnlyList<FindingSite> Sites => Entry.Sites;

    /// <summary>"Cell/M015_Alarm Rung 14" - where it is raised.</summary>
    public string Where => string.Join("; ", Entry.Sites.Select(s => s.Text));

    /// <summary>
    /// Worth a look: set but with no text, text that nothing sets, or switched off. A spare slot
    /// nothing sets is not a problem.
    /// </summary>
    public bool IsProblem =>
        (Entry.Behaviour == AlarmBehaviour.Disabled && !Entry.IsPlaceholder)
        || (Entry.Behaviour == AlarmBehaviour.NotDriven && Entry.Text is not null && !Entry.IsPlaceholder)
        || (Entry.Behaviour != AlarmBehaviour.NotDriven && (Entry.Text is null || Entry.IsPlaceholder));

    public string SearchText { get; }
}
