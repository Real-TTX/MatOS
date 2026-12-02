using MatOS.Core.Builder;
using MatOS.Core.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Pages.Builder;

/// <summary>The source of a version of a built app: its files by folder, one of them shown, the zip to download, and a question about a file to the AI.</summary>
public class FilesModel : BuilderPageModel
{
    public FilesModel(BuilderService builder, JobService jobs) : base(builder, jobs)
    {
    }

    public override string ActiveTab => "files";

    /// <summary>The version shown.</summary>
    public int Number { get; private set; }

    /// <summary>The files of the version by folder (the top first), with their size in lines.</summary>
    public IReadOnlyList<(string Folder, IReadOnlyList<(string Path, string Name, int Lines)> Files)> Folders { get; private set; } = [];

    public string? Path { get; private set; }

    public string? FileText { get; private set; }

    public string? Problem { get; private set; }

    public IReadOnlyList<int> BuiltNumbers { get; private set; } = [];

    public int FileCount { get; private set; }

    /// <summary>The longest file shown in full; a longer one is cut.</summary>
    public const int MaxShown = 200_000;

    public async Task<IActionResult> OnGetAsync(long id, int? n, string? file)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        BuiltNumbers = App.Versions.Where(v => v.State == BuildState.Built).Select(v => v.Number).OrderByDescending(v => v).ToList();
        Number = n is { } wanted && BuiltNumbers.Contains(wanted) ? wanted : App.CurrentVersion;
        if (Number == 0)
        {
            return Page();
        }

        Dictionary<string, string> tree;
        try
        {
            tree = await Builder.ReadTreeAsync(App, Number, HttpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            Problem = "The source could not be read from the volume of the app: " + ex.Message;
            return Page();
        }

        FileCount = tree.Count;
        Folders = tree.Keys
            .Select(p => (Path: p, Folder: p.Contains('/') ? p[..p.LastIndexOf('/')] : string.Empty, Name: p.Contains('/') ? p[(p.LastIndexOf('/') + 1)..] : p))
            .GroupBy(f => f.Folder)
            .OrderBy(g => g.Key.Length == 0 ? 0 : 1).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, (IReadOnlyList<(string, string, int)>)g.OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => (f.Path, f.Name, tree[f.Path].Count(c => c == '\n'))).ToList()))
            .ToList();

        Path = file is not null && tree.ContainsKey(file) ? file
            : tree.ContainsKey("README.md") ? "README.md"
            : tree.Keys.Order(StringComparer.Ordinal).FirstOrDefault();
        if (Path is not null)
        {
            var content = tree[Path];
            FileText = content.Length > MaxShown ? content[..MaxShown] + "\n… (cut: download the source for the whole file)" : content;
        }

        return Page();
    }
}
