using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Volumes;

namespace MatOS.Web.Support;

/// <summary>The check of the storage of a form (_DataFolders): the install form and the app's page Data folders.</summary>
public static class VolumeForm
{
    /// <summary>
    /// Checks where the volumes of <paramref name="app"/> go and puts the further folders into <paramref name="values"/> (<see cref="AppMounts.Key"/>): a data folder
    /// or a further folder only on a volume of <paramref name="choices"/>; "A new network share…" is made in its dialog first. The rows that are empty are dropped from
    /// <paramref name="mounts"/>. Returns the reasons it was refused.
    /// </summary>
    public static List<string> Check(CatalogApp app, Dictionary<string, string?> values, List<MountInput> mounts, IReadOnlyList<VolumeView> choices)
    {
        var errors = new List<string>();
        foreach (var folder in app.Folders)
        {
            var chosen = values.GetValueOrDefault(folder.Key);
            if (DataFoldersView.IsNew(chosen))
            {
                errors.Add($"{folder.Name}: make the new {(chosen == DataFoldersView.NewFolder ? "folder" : "network share")} first (on the page Volumes), then choose it.");
                values[folder.Key] = string.Empty;
            }
            else if (!string.IsNullOrEmpty(chosen) && choices.All(v => v.Name != chosen))
            {
                errors.Add($"{folder.Name}: the volume {chosen} cannot be chosen (any more).");
            }
        }

        mounts.RemoveAll(m => m.IsEmpty);
        var (value, problems) = MountInput.Format(mounts, app.Ui?.Service ?? app.ServiceNames.FirstOrDefault());
        errors.AddRange(problems);
        foreach (var mount in AppMounts.Parse(value).Where(m => choices.All(v => v.Name != m.Volume)))
        {
            errors.Add($"Further folder {mount.Path}: the volume {mount.Volume} cannot be chosen (any more).");
        }

        values[AppMounts.Key] = value;
        return errors;
    }
}
