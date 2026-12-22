using LogicControl.Core.Authoring;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>The project as it would be with the drafts written into it, in memory only: what a test runs.</summary>
public static class DraftedProject
{
    public static PlcProject Of(PlcProject project, DevelopmentSet? drafts)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (drafts is null || drafts.IsEmpty)
        {
            return project;
        }

        List<AoiInfo> aois = Over(project.AddOnInstructions, drafts.AddOnInstructions, a => a.Name, d => d.Name, Aoi);
        List<ProgramInfo> programs = Over(project.Programs, drafts.Programs, p => p.Name, d => d.Name,
            (d, was) => (was ?? new ProgramInfo { Name = d.Name }) with { MainRoutineName = d.MainRoutineName ?? was?.MainRoutineName });

        for (int i = 0; i < programs.Count; i++)
        {
            ProgramInfo p = programs[i];
            List<RoutineInfo> routines = Over(p.Routines, drafts.Routines.Where(r => Same(r.Program, p.Name)), r => r.Name, d => d.Name,
                (d, was) => Routine(d.Name, p.Name, ownerIsAoi: false, d.Rungs));
            programs[i] = p with
            {
                Tags = Over(p.Tags, drafts.Tags.Where(t => Same(t.Program, p.Name)), t => t.Name, d => d.Name, Tag),
                Routines = routines,
                MainRoutineName = p.MainRoutineName ?? routines.FirstOrDefault()?.Name,
            };
        }

        return project with
        {
            DataTypes = Over(project.DataTypes, drafts.DataTypes, t => t.Name, d => d.Name, (d, _) => new DataTypeInfo
            {
                Name = d.Name,
                Members = [.. d.Members.Select(m => new DataTypeMember(m.Name, m.DataType, m.Dimension, m.Description))],
            }),
            AddOnInstructions = aois,
            Tags = Over(project.Tags, drafts.Tags.Where(t => t.Program is null), t => t.Name, d => d.Name, Tag),
            Programs = programs,
            Tasks = [.. project.Tasks.Select(t => t with
            {
                ScheduledPrograms = [.. t.ScheduledPrograms, .. drafts.Programs
                    .Where(d => Same(d.Task, t.Name) && !t.ScheduledPrograms.Contains(d.Name, StringComparer.OrdinalIgnoreCase)).Select(d => d.Name)],
            })],
        };
    }

    private static AoiInfo Aoi(AoiDraft d, AoiInfo? was)
    {
        TagInfo Always(string name, string usage) => new() { Name = name, Scope = d.Name, DataType = "BOOL", Usage = usage };
        List<TagInfo> parameters =
        [
            Always("EnableIn", "Input"), Always("EnableOut", "Output"),
            .. d.Parameters.Select(p => new TagInfo { Name = p.Name, Scope = d.Name, DataType = p.DataType, Usage = p.Usage, Required = p.IsRequired }),
        ];

        // A draft has no aliases or array sizes for parameters; what the project says of one it kept still holds.
        for (int i = 2; i < parameters.Count; i++)
        {
            if (was?.Parameters.FirstOrDefault(p => Same(p.Name, parameters[i].Name) && Same(p.DataType, parameters[i].DataType)) is { } original)
            {
                parameters[i] = parameters[i] with { Kind = original.Kind, AliasFor = original.AliasFor, Dimensions = original.Dimensions };
            }
        }

        return (was ?? new AoiInfo { Name = d.Name }) with
        {
            Parameters = parameters,
            CallParameters = [.. parameters.Skip(2).Where(p => p.Required)],
            LocalTags = [.. d.LocalTags.Select(l => new TagInfo
            {
                Name = l.Name, Scope = d.Name, DataType = l.DataType,
                Dimensions = l.Dimension > 0 ? l.Dimension.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : was?.LocalTags.FirstOrDefault(t => Same(t.Name, l.Name))?.Dimensions,
            })],
            Routines = [Routine("Logic", d.Name, ownerIsAoi: true, d.Logic), .. was?.Routines.Where(r => !Same(r.Name, "Logic")) ?? []],
        };
    }

    private static TagInfo Tag(TagDraft d, TagInfo? was) => new()
    {
        Name = d.Name,
        Scope = d.Program,
        DataType = d.AliasFor is null ? d.DataType : null,
        Dimensions = d.Dimensions,
        Kind = d.AliasFor is null ? TagKind.Base : TagKind.Alias,
        AliasFor = d.AliasFor,
        Constant = d.Constant,
        Description = d.Description ?? was?.Description,
    };

    private static RoutineInfo Routine(string name, string owner, bool ownerIsAoi, IEnumerable<RungDraft> rungs) => new()
    {
        Name = name,
        Owner = owner,
        OwnerIsAoi = ownerIsAoi,
        Language = RoutineLanguage.Ladder,
        Rungs = [.. rungs.Select((r, i) => new RungInfo(i, r.Text, r.Comment, null))],
    };

    private static List<T> Over<T, TDraft>(IEnumerable<T> project, IEnumerable<TDraft> drafts, Func<T, string> name, Func<TDraft, string> draftName, Func<TDraft, T?, T> make)
        where T : class
    {
        List<T> result = [.. project];
        foreach (TDraft d in drafts)
        {
            int at = result.FindIndex(x => Same(name(x), draftName(d)));
            if (at >= 0)
            {
                result[at] = make(d, result[at]);
            }
            else
            {
                result.Add(make(d, null));
            }
        }

        return result;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
