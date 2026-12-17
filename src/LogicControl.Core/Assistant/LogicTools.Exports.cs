using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogicControl.Core.Analysis;
using LogicControl.Core.Authoring.History;

namespace LogicControl.Core.Assistant;

/// <summary>
/// The tools over more than one export: the workspace folder (lines in subfolders, a zone
/// controller per export), the System view's controllers and the comparison, beside the open
/// project. Read tools take <c>export</c> to read any of them; compare_exports compares any two;
/// compare_lines pairs the zones of two lines and says how each pair differs; search_exports
/// searches them all. Nothing here writes - drafts go into the open project only.
/// </summary>
public sealed partial class LogicTools
{
    /// <summary>The read tools that take <c>export</c>.</summary>
    private static readonly HashSet<string> ExportReadTools = new(StringComparer.Ordinal)
    {
        "project_overview", "list_routines", "read_routine", "find_tags", "tag_references", "get_data_type",
        "list_findings", "list_alarms", "list_communications", "list_hardware",
    };

    /// <summary>Most exports search_exports reads in one call, so one question cannot read a whole plant at once.</summary>
    internal const int MaxSearchExports = 40;

    /// <summary>The export a read tool is reading instead of the open project, while it runs.</summary>
    private ProjectAnalysis? _reading;

    /// <summary>An export Claude can name: where it comes from, and how to get it analysed.</summary>
    private sealed record Known(string Reference, string Line, string Controller, string File, string? Path, string Where, Func<ProjectAnalysis> Get);

    private static IEnumerable<ToolDefinition> ExportDefinitions() =>
    [
        new("list_exports", "Every export Claude can read besides the open project: the workspace folder the user opened (each subfolder is a line, each export in it a zone controller), the System view's controllers and the comparison. Pass a name it shows as export= to the read tools (project_overview, read_routine, find_tags, tag_references, list_alarms ...) to read that export.",
            Schema(("filter", "string", "Text in a line, controller or file name", false)), Writes: false),
        new("compare_exports", "Compare any two exports: every difference item by item, or the full difference for one item. Read as from -> to; Added = only in 'to'.",
            Schema(
                ("to", "string", "The export to compare with (a name from list_exports)", true),
                ("from", "string", "The export to compare from; omit for the open project", false),
                ("scope", "string", "A program name, '(controller)' for controller scope, or omit for everything", false),
                ("kind", "string", "With name: one item's full difference - Data type, Add-On, Module, Task, Program, Routine or Tag", false),
                ("name", "string", "With kind: the item, a routine as Program/Routine", false)), Writes: false),
        new("compare_lines", "Compare one line with another, zone by zone: pairs each zone controller of line A with the matching one of line B (by name, or as given in pairs), says how many differences each pair has and of what kind, and lists zones with no partner. A line may have more zones than the other. Then use compare_exports on a pair for the detail.",
            Schema(
                ("line_a", "string", "Line A: a subfolder name from list_exports", false),
                ("line_b", "string", "Line B: a subfolder name from list_exports", false),
                ("exports_a", "array:string", "Instead of line_a: the exports that make up line A", false),
                ("exports_b", "array:string", "Instead of line_b: the exports that make up line B", false),
                ("pairs", "array:string", "Pairs to use instead of matching by name, each 'A export = B export'", false),
                ("scope", "string", "Compare only this program in each pair", false)), Writes: false),
        new("search_exports", $"Search the logic of several exports at once - rungs, comments and ST - for text or a tag: 'which zones write Robot1_Start', 'where is the jam timer used on each line'. Reads at most {MaxSearchExports} exports a call.",
            Schema(
                ("text", "string", "Text, or a tag name with whole_tag", true),
                ("whole_tag", "boolean", "Match operands whose tag is exactly this (Motor finds Motor.Run, not Motor2); default false", false),
                ("line", "string", "Only this line (subfolder)", false),
                ("exports", "array:string", "Only these exports; default every export Claude can read, the open project included", false),
                ("limit", "integer", "Hits per export, default 15, max 100", false)), Writes: false),
    ];

    /// <summary>Runs a read tool against another export, and says on the answer which one it read.</summary>
    private ToolResult ReadingExport(string reference, Func<ToolResult> read)
    {
        Known known = Resolve(reference);
        ProjectAnalysis analysis = known.Get();
        ProjectAnalysis? before = _reading;
        _reading = analysis;
        try
        {
            ToolResult result = read();
            return result with { Text = $"[Export {known.Reference} ({known.File}) - read only; drafts go to the open project]\n{result.Text}" };
        }
        finally
        {
            _reading = before;
        }
    }

    /// <summary>The input without one property - a read tool given export= runs as if it had not been.</summary>
    private static JsonElement Without(JsonElement input, string name)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return input;
        }

        var copy = new JsonObject();
        foreach (JsonProperty p in input.EnumerateObject())
        {
            if (p.Name != name)
            {
                copy[p.Name] = JsonNode.Parse(p.Value.GetRawText());
            }
        }

        return JsonSerializer.SerializeToElement(copy);
    }

    // ------------------------------------------------------------------ what can be read

    /// <summary>
    /// Every export Claude can name: the workspace folder's, then whatever is open in the window
    /// that is not in the folder. One entry per file - the open project in the folder is the folder's
    /// entry, marked open.
    /// </summary>
    private List<Known> KnownExports()
    {
        var known = new List<Known>();
        var opened = new List<(ProjectAnalysis Analysis, string Where)>();
        if (Host.Analysis is { } open)
        {
            opened.Add((open, "open project"));
        }

        if (Host.Comparison is { } other)
        {
            opened.Add((other, "comparison"));
        }

        foreach (ProjectAnalysis a in Host.OtherExports)
        {
            opened.Add((a, "System view"));
        }

        if (Host.Workspace is { } workspace)
        {
            foreach (WorkspaceExport e in workspace.Exports())
            {
                (ProjectAnalysis Analysis, string Where)? match = opened.FirstOrDefault(o => SamePath(o.Analysis.Project.SourcePath, e.Path));
                if (match is { Analysis: { } inWindow } m)
                {
                    known.Add(new Known(e.Reference, e.Line, inWindow.Project.Controller.Name, e.File, e.Path, m.Where, () => inWindow));
                    opened.Remove(m);
                }
                else
                {
                    WorkspaceExport entry = e;
                    known.Add(new Known(e.Reference, e.Line, e.Controller, e.File, e.Path, workspace.IsLoaded(e.Path) ? "read" : string.Empty, () => workspace.Load(entry.Path)));
                }
            }
        }

        foreach ((ProjectAnalysis a, string where) in opened)
        {
            if (known.Any(k => SamePath(k.Path, a.Project.SourcePath)))
            {
                continue;
            }

            string file = System.IO.Path.GetFileName(a.Project.SourcePath);
            known.Add(new Known(a.Project.Controller.Name, string.Empty, a.Project.Controller.Name, file, a.Project.SourcePath, where, () => a));
        }

        return known;
    }

    private static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return false;
        }

        try
        {
            return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// The export a name means: Line/Controller, Line/File, a controller name, a file name (with or
    /// without .L5X), or a full path. Ambiguous names - the same controller name on two lines - fail
    /// with the names to use instead.
    /// </summary>
    private Known Resolve(string reference)
    {
        string r = reference.Trim().Replace('\\', '/');
        List<Known> all = KnownExports();
        if (all.Count == 0)
        {
            throw new InvalidOperationException("There are no other exports to read. Ask the user to open a folder of exports for Claude (File > Open folder for Claude...).");
        }

        static string Stem(string file) => System.IO.Path.GetFileNameWithoutExtension(file);
        string Qualified(Known k, string name) => k.Line.Length == 0 ? name : $"{k.Line}/{name}";

        Func<Known, bool>[] tiers =
        [
            k => Same(k.Reference, r),
            k => Same(Qualified(k, k.File), r) || Same(Qualified(k, Stem(k.File)), r),
            k => Same(k.Controller, r),
            k => Same(k.File, r) || Same(Stem(k.File), r),
            k => k.Path is not null && Same(k.Path.Replace('\\', '/'), r),
        ];

        foreach (Func<Known, bool> tier in tiers)
        {
            List<Known> hits = [.. all.Where(tier)];
            if (hits.Count == 1)
            {
                return hits[0];
            }

            if (hits.Count > 1)
            {
                throw new ArgumentException($"'{reference}' could be {string.Join(", ", hits.Select(h => h.Reference + " (" + h.File + ")"))}. Use the line too, e.g. {hits[0].Reference}.");
            }
        }

        throw new ArgumentException($"No export '{reference}'. list_exports shows what Claude can read.");
    }

    private ToolResult ListExports(JsonElement input)
    {
        string? filter = Optional(input, "filter");
        List<Known> all = KnownExports();
        var sb = new StringBuilder();
        if (Host.Analysis is { } open)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Open project: {open.Project.Controller.Name} ({System.IO.Path.GetFileName(open.Project.SourcePath)}) - read tools read it when export is omitted, and drafts always go into it.");
        }

        ExportWorkspace? workspace = Host.Workspace;
        if (workspace?.Folder is { } folder)
        {
            int lines = all.Where(k => k.Path is not null && k.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)).Select(k => k.Line).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Workspace folder: {folder} - each subfolder is a line, each export a zone controller ({lines} line(s)).{(workspace.Truncated ? $" Only the first {ExportWorkspace.MaxExports} exports are listed." : string.Empty)}");
        }
        else
        {
            sb.AppendLine("No workspace folder is open. The user can open one with File > Open folder for Claude... (a folder per line, an export per zone).");
        }

        IEnumerable<Known> shown = filter is null
            ? all
            : all.Where(k => k.Reference.Contains(filter, StringComparison.OrdinalIgnoreCase) || k.File.Contains(filter, StringComparison.OrdinalIgnoreCase));
        foreach (IGrouping<string, Known> line in shown.GroupBy(k => k.Line, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"{(line.Key.Length == 0 ? "(top of the folder, or open in the window)" : "Line " + line.Key)} - {line.Count()} export(s):");
            foreach (Known k in line)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {k.Reference}  {k.File}{(k.Where.Length > 0 ? "  [" + k.Where + "]" : string.Empty)}");
            }
        }

        if (all.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Name one as export= on a read tool, in compare_exports, or in compare_lines (whole lines by their subfolder).");
        }

        return ToolResult.Ok(sb.ToString());
    }

    // ------------------------------------------------------------------ comparing

    private ProjectAnalysis OpenOrNamed(string? reference) =>
        reference is null ? Analysis() : Resolve(reference).Get();

    private static string NameOf(ProjectAnalysis a) => $"{a.Project.Controller.Name} ({System.IO.Path.GetFileName(a.Project.SourcePath)})";

    private ToolResult CompareExports(JsonElement input)
    {
        string? fromName = Optional(input, "from");
        string toName = Required(input, "to");
        ProjectAnalysis from = OpenOrNamed(fromName);
        ProjectAnalysis to = Resolve(toName).Get();
        string scope = Optional(input, "scope") ?? ProjectComparison.All;
        ChangeSet changes = ProjectComparison.Compare(from.Project, to.Project, scope);

        if (Optional(input, "name") is { } name)
        {
            string? what = Optional(input, "kind");
            ItemChange? change = changes.Items.FirstOrDefault(c => (what is null || Same(c.What, what)) && Same(c.Name, name))
                ?? changes.Items.FirstOrDefault(c => Same(c.Name, name));
            return change is null
                ? ToolResult.Fail($"No difference for {what} {name} between {NameOf(from)} and {NameOf(to)}: it is the same in both, or in neither.")
                : ToolResult.Ok($"{NameOf(from)} -> {NameOf(to)}\n{ProjectComparison.Describe(change)}");
        }

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"From {NameOf(from)} to {NameOf(to)}. Added = only in {to.Project.Controller.Name}; Removed = only in {from.Project.Controller.Name}.");
        sb.AppendLine(CultureInfo.InvariantCulture, $"{changes.Items.Count} differences{(scope.Length > 0 ? " in " + scope : string.Empty)}:");
        foreach (ItemChange c in changes.Items)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {c.What} {c.Name}: {ChangeSet.Verb(c.Kind)}{(c.Summary.Length > 0 ? " - " + c.Summary : string.Empty)}");
        }

        return ToolResult.Ok(sb.ToString());
    }

    private ToolResult CompareLines(JsonElement input)
    {
        List<Known> all = KnownExports();
        List<Known> a = Side(input, all, "line_a", "exports_a");
        List<Known> b = Side(input, all, "line_b", "exports_b");
        string scope = Optional(input, "scope") ?? ProjectComparison.All;

        var pairs = new List<(Known A, Known B)>();
        List<string> given = [.. Array(input, "pairs").Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? string.Empty)];
        if (given.Count > 0)
        {
            foreach (string pair in given)
            {
                string[] sides = pair.Split('=', 2, StringSplitOptions.TrimEntries);
                if (sides.Length != 2 || sides[0].Length == 0 || sides[1].Length == 0)
                {
                    throw new ArgumentException($"Pair '{pair}' should be 'A export = B export'.");
                }

                pairs.Add((Resolve(sides[0]), Resolve(sides[1])));
            }
        }
        else
        {
            pairs = PairZones(a, b);
        }

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Line A: {SideText(a)}. Line B: {SideText(b)}.");
        sb.AppendLine(given.Count > 0 ? "Pairs as given:" : "Pairs, matched by name (pass pairs to change them):");
        foreach ((Known za, Known zb) in pairs)
        {
            string result;
            try
            {
                ChangeSet changes = ProjectComparison.Compare(za.Get().Project, zb.Get().Project, scope);
                result = changes.Items.Count == 0
                    ? "no differences"
                    : $"{changes.Items.Count} differences ({string.Join(", ", changes.Items.GroupBy(c => c.What).Select(g => $"{g.Key} {g.Count()}"))})";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or L5x.L5xFormatException)
            {
                result = $"could not be read: {ex.Message}";
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"- {za.Reference} -> {zb.Reference}: {result}");
        }

        List<Known> onlyA = [.. a.Where(k => !pairs.Any(p => Same(p.A.Reference, k.Reference)))];
        List<Known> onlyB = [.. b.Where(k => !pairs.Any(p => Same(p.B.Reference, k.Reference)))];
        if (onlyA.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Only in line A (no partner): {string.Join(", ", onlyA.Select(k => k.Reference))}");
        }

        if (onlyB.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Only in line B (no partner): {string.Join(", ", onlyB.Select(k => k.Reference))}");
        }

        sb.AppendLine("compare_exports with from and to gives a pair's differences; a zone with no partner can be compared with any zone of the other line the same way.");
        return ToolResult.Ok(sb.ToString());

        static string SideText(List<Known> side) =>
            $"{(side.Select(k => k.Line).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [string one] && one.Length > 0 ? one + " - " : string.Empty)}{side.Count} zone(s): {string.Join(", ", side.Select(k => k.Controller))}";
    }

    /// <summary>A side of compare_lines: a line (subfolder) by name, or a list of exports.</summary>
    private List<Known> Side(JsonElement input, List<Known> all, string lineKey, string exportsKey)
    {
        List<string> named = [.. Array(input, exportsKey).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? string.Empty).Where(s => s.Length > 0)];
        if (named.Count > 0)
        {
            return [.. named.Select(Resolve).Distinct()];
        }

        string line = Optional(input, lineKey)?.Trim().Trim('/', '\\').Replace('\\', '/')
            ?? throw new ArgumentException($"Give {lineKey} (a line from list_exports) or {exportsKey}.");
        List<Known> zones = [.. all.Where(k => Same(k.Line, line))];
        if (zones.Count == 0)
        {
            // A line given by its last folder name ("LineB" for "Plant2/LineB") is fine when it is the only one.
            List<string> lines = [.. all.Select(k => k.Line).Distinct(StringComparer.OrdinalIgnoreCase).Where(l => Same(l.Split('/')[^1], line))];
            zones = lines.Count == 1 ? [.. all.Where(k => Same(k.Line, lines[0]))] : [];
        }

        return zones.Count > 0
            ? zones
            : throw new ArgumentException($"No line '{line}'. Lines are the workspace folder's subfolders: {string.Join(", ", all.Select(k => k.Line).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))}.");
    }

    /// <summary>
    /// Pairs the zones of two lines by their names: the words and numbers they share, leaving out
    /// the ones every export has ("PLC") and the ones that only name the line. Best matches first;
    /// a zone nothing on the other line resembles stays unpaired.
    /// </summary>
    internal static List<(T A, T B)> PairByName<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, string> name)
    {
        List<HashSet<string>> ta = [.. a.Select(x => Tokens(name(x)))];
        List<HashSet<string>> tb = [.. b.Select(x => Tokens(name(x)))];

        // Words in every name of a side say which line it is, or nothing; they cannot tell zones apart.
        var common = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ta.Count > 1)
        {
            common.UnionWith(ta.Skip(1).Aggregate(new HashSet<string>(ta[0], StringComparer.OrdinalIgnoreCase), (acc, t) => { acc.IntersectWith(t); return acc; }));
        }

        if (tb.Count > 1)
        {
            common.UnionWith(tb.Skip(1).Aggregate(new HashSet<string>(tb[0], StringComparer.OrdinalIgnoreCase), (acc, t) => { acc.IntersectWith(t); return acc; }));
        }

        var scored = new List<(int I, int J, double Score)>();
        for (int i = 0; i < a.Count; i++)
        {
            for (int j = 0; j < b.Count; j++)
            {
                var x = new HashSet<string>(ta[i].Except(common, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
                var y = new HashSet<string>(tb[j].Except(common, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
                int shared = x.Count(y.Contains);
                bool sameName = string.Equals(name(a[i]), name(b[j]), StringComparison.OrdinalIgnoreCase);
                if (shared > 0 || sameName || (a.Count == 1 && b.Count == 1))
                {
                    double union = Math.Max(1, x.Union(y, StringComparer.OrdinalIgnoreCase).Count());
                    scored.Add((i, j, (sameName ? 10 : 0) + shared / union));
                }
            }
        }

        var usedA = new HashSet<int>();
        var usedB = new HashSet<int>();
        var pairs = new List<(T A, T B)>();
        foreach ((int i, int j, double _) in scored.OrderByDescending(s => s.Score).ThenBy(s => s.I).ThenBy(s => s.J))
        {
            if (usedA.Add(i))
            {
                if (usedB.Add(j))
                {
                    pairs.Add((a[i], b[j]));
                }
                else
                {
                    usedA.Remove(i);
                }
            }
        }

        return [.. pairs.OrderBy(p => a.ToList().IndexOf(p.A))];
    }

    private static List<(Known A, Known B)> PairZones(List<Known> a, List<Known> b) =>
        PairByName(a, b, k => k.Controller + " " + System.IO.Path.GetFileNameWithoutExtension(k.File));

    /// <summary>
    /// The words of a controller or file name, so zones match however they are written:
    /// "Line3_Zone01_PLC" gives line3, zone1, plc and their parts (line, 3, zone, 1), and "Zone_1"
    /// gives zone1 too. Numbers lose their leading zeros. Whole runs like zone1 keep a line's number
    /// apart from a zone's.
    /// </summary>
    internal static HashSet<string> Tokens(string name)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> runs = [.. System.Text.RegularExpressions.Regex.Split(name ?? string.Empty, "[^A-Za-z0-9]+")
            .Where(r => r.Length > 0)
            .Select(r => System.Text.RegularExpressions.Regex.Replace(r.ToLowerInvariant(), "[0-9]+", m => m.Value.TrimStart('0') is { Length: > 0 } n ? n : "0"))];

        for (int i = 0; i < runs.Count; i++)
        {
            string run = runs[i];
            tokens.Add(run);

            // Letters and numbers inside a run: zone12 -> zone, 12.
            List<string> pieces = [.. System.Text.RegularExpressions.Regex.Matches(run, "[a-z]+|[0-9]+").Select(m => m.Value)];
            if (pieces.Count > 1)
            {
                tokens.UnionWith(pieces);
            }

            // A word then a number in the next run: Zone_1 -> zone1.
            if (i + 1 < runs.Count && run.All(char.IsLetter) && runs[i + 1].All(char.IsDigit))
            {
                tokens.Add(run + runs[i + 1]);
            }
        }

        return tokens;
    }

    // ------------------------------------------------------------------ searching

    private ToolResult SearchExports(JsonElement input)
    {
        string text = Required(input, "text");
        bool wholeTag = OptionalBool(input, "whole_tag") ?? false;
        int limit = Math.Clamp(OptionalInt(input, "limit") ?? 15, 1, 100);
        string? line = Optional(input, "line")?.Trim().Trim('/', '\\').Replace('\\', '/');

        List<Known> all = KnownExports();
        List<string> named = [.. Array(input, "exports").Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? string.Empty).Where(s => s.Length > 0)];
        List<Known> targets = named.Count > 0
            ? [.. named.Select(Resolve).Distinct()]
            : [.. all.Where(k => line is null || Same(k.Line, line) || Same(k.Line.Split('/')[^1], line))];
        if (targets.Count == 0)
        {
            return ToolResult.Fail(line is null ? "There are no exports to search. list_exports says what Claude can read." : $"No exports on line '{line}'.");
        }

        var sb = new StringBuilder();
        int searched = 0;
        int withHits = 0;
        foreach (Known k in targets.Take(MaxSearchExports))
        {
            searched++;
            IReadOnlyList<SearchHit> hits;
            try
            {
                hits = LogicSearch.Find(k.Get().Project, text, wholeTag, limit + 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or L5x.L5xFormatException)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"{k.Reference}: could not be read - {ex.Message}");
                continue;
            }

            if (hits.Count == 0)
            {
                continue;
            }

            withHits++;
            sb.AppendLine(CultureInfo.InvariantCulture, $"{k.Reference} ({k.File}): {(hits.Count > limit ? $"more than {limit}" : hits.Count.ToString(CultureInfo.InvariantCulture))} hit(s)");
            foreach (SearchHit hit in hits.Take(limit))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {hit.Where}: {hit.Text}");
            }
        }

        string head = $"'{text}'{(wholeTag ? " as a tag" : string.Empty)} found in {withHits} of {searched} export(s) searched.";
        if (targets.Count > searched)
        {
            head += $" {targets.Count - searched} more were not searched - narrow it with line or exports.";
        }

        return ToolResult.Ok(head + "\n" + sb);
    }
}
