using MatOS.Core.Volumes;

namespace MatOS.Core.Backups;

/// <summary>Restoring volumes of a backup as copies (new volumes beside the old ones): their names and what is wrong with them.</summary>
public static class BackupCopies
{
    /// <summary>The name a copy gets by default: <c>&lt;volume&gt;-copy-&lt;yyyyMMdd-HHmm&gt;</c> (the time of the backup), at most 255 characters.</summary>
    public static string CopyName(string volume, DateTime createdUtc)
    {
        var suffix = $"-copy-{createdUtc.ToLocalTime():yyyyMMdd-HHmm}";
        return (volume.Length + suffix.Length > 255 ? volume[..(255 - suffix.Length)] : volume) + suffix;
    }

    /// <summary>What is wrong with the copies, or null: at least one, each a volume name of its own that does not exist yet.</summary>
    public static string? CopyProblem(IReadOnlyList<VolumeCopy> copies, IReadOnlySet<string> existing)
    {
        if (copies.Count == 0)
        {
            return "Tick at least one volume to restore as a copy.";
        }

        foreach (var copy in copies)
        {
            if (!VolumePaths.IsVolumeName(copy.NewName))
            {
                return $"“{copy.NewName}” is not a volume name: letters, digits, _ . and -, starting with a letter or digit.";
            }

            if (existing.Contains(copy.NewName))
            {
                return $"A volume {copy.NewName} exists already: choose another name.";
            }
        }

        return copies.Select(c => c.NewName).Distinct(StringComparer.Ordinal).Count() == copies.Count ? null : "Give each copy a name of its own.";
    }
}
