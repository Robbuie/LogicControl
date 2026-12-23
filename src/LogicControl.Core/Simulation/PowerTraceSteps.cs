using System.Globalization;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>What a line of a trace is about.</summary>
public enum TraceKind
{
    /// <summary>A bit and what it is.</summary>
    Bit,

    /// <summary>A comparison, or a number in one.</summary>
    Value,

    /// <summary>A rung, or a line of structured text, that writes what is above it.</summary>
    Rung,

    /// <summary>Several steps that count together: parallel branches, or all of one branch.</summary>
    Group,

    /// <summary>Something said about the step above, with nowhere to go.</summary>
    Note,
}

/// <summary>One line of a trace: a bit, a rung that decides it, or what is in the way on that rung.</summary>
public sealed class TraceStep
{
    private readonly List<TraceStep> _children = [];

    public required TraceKind Kind { get; init; }

    /// <summary>What it is: "Stop_PB is on", "Rung 3 of MainProgram/Motors".</summary>
    public required string Text { get; init; }

    /// <summary>What that does here: "has to be off", "its coil follows the rung".</summary>
    public string Detail { get; internal set; } = string.Empty;

    /// <summary>The operand as the rung names it, or null.</summary>
    public string? Operand { get; init; }

    /// <summary>The routine it is in, and the row of the rung or line there.</summary>
    public RoutineInfo? Routine { get; init; }

    public int Location { get; init; } = -1;

    /// <summary>The call the values are of, when the routine is an Add-On's.</summary>
    public string? Instance { get; init; }

    /// <summary>For a bit, that it is on; for a rung, that power reaches what it writes with. Null when it cannot be told.</summary>
    public bool? IsOn { get; internal set; }

    /// <summary>The trail ends here: an input, a value, a timer still running, something not traced.</summary>
    public bool IsCause { get; internal set; }

    public IReadOnlyList<TraceStep> Children => _children;

    /// <summary>This step and everything under it.</summary>
    public IEnumerable<TraceStep> All => _children.SelectMany(c => c.All).Prepend(this);

    internal void Add(TraceStep step) => _children.Add(step);

    internal void Add(IEnumerable<TraceStep> steps) => _children.AddRange(steps);
}

/// <summary>Why a bit is off or on, back to where the trail ends.</summary>
/// <param name="Root">The bit asked about; what decides it is under it.</param>
/// <param name="Causes">Where the trail ends, nearest first, each said once.</param>
/// <param name="IsWhole">False when there was more to follow than is listed.</param>
public sealed record TraceResult(TraceStep Root, IReadOnlyList<TraceStep> Causes, bool IsWhole)
{
    private const int MostNamed = 5;

    /// <summary>The answer in one line. The tree under it has the reasons.</summary>
    public string Summary
    {
        get
        {
            List<TraceStep> named = [.. Causes.Where(c => !ReferenceEquals(c, Root)).Take(MostNamed)];
            if (named.Count == 0)
            {
                return Root.Detail.Length > 0 ? $"{Root.Text}: {Root.Detail}." : $"{Root.Text}.";
            }

            int more = Causes.Count - named.Count;
            return $"{Root.Text}. It comes down to: {string.Join("; ", named.Select(Said))}{(more > 0 ? $"; and {more.ToString(CultureInfo.InvariantCulture)} more" : string.Empty)}.";
        }
    }

    /// <summary>A bit says itself; a rung only makes sense with what it does.</summary>
    private static string Said(TraceStep s) =>
        (s.Kind == TraceKind.Rung && s.Detail.Length > 0 ? $"{s.Text}, {s.Detail}" : s.Text) + (s.Instance is { } i ? $" (in {i})" : string.Empty);
}
