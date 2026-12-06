using System.Globalization;
using System.Security.Cryptography;

namespace LogicControl.Core.Authoring;

/// <summary>A copy of an export taken before it was changed.</summary>
/// <param name="Path">Where the copy is.</param>
/// <param name="Taken">When - also in the file name, so the folder sorts by it.</param>
/// <param name="Reason">What was about to happen, e.g. "before applying 3 drafts".</param>
public sealed record ProjectBackup(string Path, DateTime Taken, string Reason, long Bytes);

/// <summary>
/// Copies of an export, taken before LogicControl writes into it, under
/// <c>%LOCALAPPDATA%\LogicControl\backups\&lt;file name&gt;\</c>. Each copy is checked against the
/// original byte for byte before anything is changed. A backup that cannot be made or does not
/// match stops the write.
///
/// <para>Nothing is pruned: an L5X is a few megabytes and a lost afternoon costs more than the
/// disk. The folder is local, never next to the export, so a backup is still there if the
/// export's folder is the one that goes wrong.</para>
/// </summary>
public sealed class ProjectBackups(string folder)
{
    private const string StampFormat = "yyyyMMdd-HHmmss-fff";

    public string Folder { get; } = folder ?? throw new ArgumentNullException(nameof(folder));

    /// <summary>%LOCALAPPDATA%\LogicControl\backups.</summary>
    public static string DefaultFolder { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LogicControl",
        "backups");

    /// <summary>Copies <paramref name="exportPath"/> and checks the copy. Throws <see cref="IOException"/> if it cannot.</summary>
    public ProjectBackup Take(string exportPath, string reason, DateTime? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);
        DateTime taken = now ?? DateTime.Now;
        string dir = FolderFor(exportPath);
        Directory.CreateDirectory(dir);

        string name = System.IO.Path.GetFileNameWithoutExtension(exportPath);
        string ext = System.IO.Path.GetExtension(exportPath);
        string copy = System.IO.Path.Combine(dir, $"{taken.ToString(StampFormat, CultureInfo.InvariantCulture)}_{name}{ext}");
        for (int i = 2; File.Exists(copy); i++)
        {
            copy = System.IO.Path.Combine(dir, $"{taken.ToString(StampFormat, CultureInfo.InvariantCulture)}-{i}_{name}{ext}");
        }

        File.Copy(exportPath, copy);
        if (!SameBytes(exportPath, copy))
        {
            throw new IOException($"The backup of {System.IO.Path.GetFileName(exportPath)} did not match the original, so nothing was changed.");
        }

        File.WriteAllText(copy + ".why", reason);
        return new ProjectBackup(copy, taken, reason, new FileInfo(copy).Length);
    }

    /// <summary>The backups of <paramref name="exportPath"/>, newest first.</summary>
    public IReadOnlyList<ProjectBackup> List(string exportPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);
        string dir = FolderFor(exportPath);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        string ext = System.IO.Path.GetExtension(exportPath);
        return Directory.EnumerateFiles(dir, "*" + ext)
            .Where(f => !f.EndsWith(".why", StringComparison.OrdinalIgnoreCase))
            .Select(f =>
            {
                string file = System.IO.Path.GetFileName(f);
                string stamp = file.Length >= StampFormat.Length ? file[..StampFormat.Length] : string.Empty;
                DateTime taken = DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime t) ? t : File.GetLastWriteTime(f);
                string reason = File.Exists(f + ".why") ? File.ReadAllText(f + ".why") : string.Empty;
                return new ProjectBackup(f, taken, reason, new FileInfo(f).Length);
            })
            .OrderByDescending(b => b.Taken)
            .ThenByDescending(b => b.Path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Puts <paramref name="backup"/> back over <paramref name="exportPath"/> - after backing up
    /// what is there now, so a restore can itself be undone.
    /// </summary>
    public ProjectBackup Restore(string exportPath, ProjectBackup backup, DateTime? now = null)
    {
        ArgumentNullException.ThrowIfNull(backup);
        if (ProjectWriter.IsNetworkLocation(exportPath))
        {
            throw new InvalidOperationException($"{exportPath} is on a network location, and LogicControl does not write to network file servers.");
        }

        ProjectBackup before = Take(exportPath, $"before restoring {System.IO.Path.GetFileName(backup.Path)}", now);
        string temp = exportPath + ".lcrestore";
        File.Copy(backup.Path, temp, overwrite: true);
        File.Move(temp, exportPath, overwrite: true);
        return before;
    }

    /// <summary>One folder per export file name: Line3.L5X's backups are in backups\Line3.L5X\.</summary>
    private string FolderFor(string exportPath) => System.IO.Path.Combine(Folder, System.IO.Path.GetFileName(exportPath));

    private static bool SameBytes(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length)
        {
            return false;
        }

        using FileStream fa = File.OpenRead(a);
        using FileStream fb = File.OpenRead(b);
        return SHA256.HashData(fa).AsSpan().SequenceEqual(SHA256.HashData(fb));
    }
}
