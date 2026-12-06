using System.Xml.Linq;
using LogicControl.Core.L5x;
using LogicControl.Core.Model;

namespace LogicControl.Core.Authoring;

/// <summary>What writing drafts into the open export did, and where the copy from before is.</summary>
public sealed record ApplyResult(MergeReport Report, ProjectBackup Backup, string Path);

/// <summary>
/// Writes drafts into the open whole-controller export itself - the step after
/// <see cref="ProjectMerger"/>'s "write into a copy", for when the engineer wants the change made.
///
/// <para>In this order, and stopping at the first thing that fails: refuse a file on a network
/// location (company policy: nothing is written to the internal file servers - merge into a local
/// copy instead); refuse anything that would change a GuardLogix safety program; take a backup and
/// check it byte for byte; merge into a temporary file beside the export; read that file back
/// with <see cref="L5xReader"/> and check every draft is in it; then replace the export. If the
/// replace fails part-way, the backup is put back. The export is only ever replaced by a file
/// that has already been read back successfully.</para>
///
/// <para>The same merge as the copy: the original XML is edited in place, so modules, safety
/// signatures and tag values the model does not understand are kept exactly.</para>
/// </summary>
public static class ProjectWriter
{
    public static ApplyResult Apply(string exportPath, DevelopmentSet set, ProjectBackups backups, DateTime? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(backups);

        if (set.IsEmpty)
        {
            throw new InvalidOperationException("There are no drafts to write into the project.");
        }

        // Checked as given and as resolved: GetFullPath can turn \\server\share into a local-looking path off Windows.
        string path = System.IO.Path.GetFullPath(exportPath);
        if (IsNetworkLocation(exportPath) || IsNetworkLocation(path))
        {
            throw new InvalidOperationException(
                $"{path} is on a network location, and LogicControl does not write to network file servers. "
                + "Copy the export to this computer and open that, or use Write into project copy to save the result locally.");
        }

        XDocument document = ProjectMerger.LoadPreservingFormat(path);
        if (SafetyProgramsTouched(document, set) is { Count: > 0 } safety)
        {
            throw new InvalidOperationException(
                $"The drafts change safety program(s) {string.Join(", ", safety)}. LogicControl does not write safety logic - "
                + "make that change in Studio 5000 under the site's safety process.");
        }

        MergeReport report = ProjectMerger.Merge(document, set, now);
        string what = $"before writing {Describe(set)} into it";
        ProjectBackup backup = backups.Take(path, what, now?.ToLocalTime());

        string temp = path + ".lcnew";
        try
        {
            L5xWriter.Save(document, temp);
            Verify(L5xReader.Load(temp), set);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or L5xFormatException or InvalidOperationException)
        {
            TryDelete(temp);
            if (!SameLength(path, backup.Path))
            {
                File.Copy(backup.Path, path, overwrite: true);
            }

            throw new InvalidOperationException($"Nothing was changed: {ex.Message} The export is as it was; a backup is at {backup.Path}.", ex);
        }

        return new ApplyResult(report, backup, path);
    }

    /// <summary>A UNC path, or a drive Windows says is a network drive.</summary>
    public static bool IsNetworkLocation(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            string? root = System.IO.Path.GetPathRoot(path);
            return OperatingSystem.IsWindows() && root is { Length: > 0 } && new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Cannot tell: treat it as a server, as the policy asks.
            return true;
        }
    }

    /// <summary>The safety programs (Class="Safety") a draft routine, program or tag would go into.</summary>
    internal static IReadOnlyList<string> SafetyProgramsTouched(XDocument document, DevelopmentSet set)
    {
        HashSet<string> safety = (document.Root?.Element("Controller")?.Element("Programs")?.Elements("Program") ?? [])
            .Where(p => string.Equals((string?)p.Attribute("Class"), "Safety", StringComparison.OrdinalIgnoreCase))
            .Select(p => (string?)p.Attribute("Name") ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return set.Routines.Select(r => r.Program)
            .Concat(set.Programs.Select(p => p.Name))
            .Concat(set.Tags.Select(t => t.Program).OfType<string>())
            .Where(safety.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Every draft has to be in the file that was written, or it does not replace the export.</summary>
    private static void Verify(PlcProject written, DevelopmentSet set)
    {
        var missing = new List<string>();
        missing.AddRange(set.DataTypes.Where(d => !written.DataTypes.Any(x => Same(x.Name, d.Name))).Select(d => "data type " + d.Name));
        missing.AddRange(set.AddOnInstructions.Where(d => !written.AddOnInstructions.Any(x => Same(x.Name, d.Name))).Select(d => "Add-On " + d.Name));
        missing.AddRange(set.Programs.Where(d => !written.Programs.Any(x => Same(x.Name, d.Name))).Select(d => "program " + d.Name));
        missing.AddRange(set.Routines
            .Where(d => !written.AllRoutines.Any(x => Same(x.Owner, d.Program) && Same(x.Name, d.Name)))
            .Select(d => $"routine {d.Program}/{d.Name}"));
        missing.AddRange(set.Tags
            .Where(d => !(d.Program is null ? written.Tags : written.Programs.FirstOrDefault(p => Same(p.Name, d.Program))?.Tags ?? []).Any(x => Same(x.Name, d.Name)))
            .Select(d => "tag " + (d.Program is null ? d.Name : $"{d.Program}/{d.Name}")));

        foreach (RoutineDraft draft in set.Routines)
        {
            if (written.AllRoutines.FirstOrDefault(x => Same(x.Owner, draft.Program) && Same(x.Name, draft.Name)) is { } routine
                && routine.Language == RoutineLanguage.Ladder && routine.Rungs.Count != draft.Rungs.Count)
            {
                missing.Add($"routine {draft.Program}/{draft.Name} read back with {routine.Rungs.Count} rungs, not {draft.Rungs.Count}");
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"The written file did not read back as drafted ({string.Join("; ", missing)}).");
        }
    }

    private static string Describe(DevelopmentSet set)
    {
        int count = set.DataTypes.Count + set.AddOnInstructions.Count + set.Programs.Count + set.Routines.Count + set.Tags.Count + set.Modules.Count;
        return count == 1 ? "1 draft" : $"{count} drafts";
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool SameLength(string a, string b) => File.Exists(a) && new FileInfo(a).Length == new FileInfo(b).Length;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left beside the export; the next apply overwrites it.
        }
    }
}
