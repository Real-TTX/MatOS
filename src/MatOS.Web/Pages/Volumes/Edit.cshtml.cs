using MatOS.Web.Infrastructure;
using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Entities;
using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Volumes;

/// <summary>
/// Makes a volume of MatOS (on this machine, an SMB share or an NFS share), changes a share, tests it and removes it. A share is tested before it is saved; its
/// password is never shown again (a blank field keeps it). A volume on this machine keeps its settings: its data lies in it.
/// </summary>
public class EditModel : PageModel
{
    private readonly VolumeService _volumes;

    public EditModel(VolumeService volumes)
    {
        _volumes = volumes;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    /// <summary>The name of the saved volume on an edit (from the address); null for a new one.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Name { get; set; }

    public bool IsEdit => !string.IsNullOrEmpty(Name);

    /// <summary>The computer the volume is made on or is on (<c>?node=</c>, docs/ARCHITECTURE.md "Nodes"); null is this machine.</summary>
    [BindProperty(SupportsGet = true)]
    public long? Node { get; set; }

    /// <summary>That computer in a sentence: <c>this machine</c> or the name of the node.</summary>
    public string Here { get; private set; } = "this machine";

    /// <summary>A link with the computer of this page.</summary>
    public string WithNode(string path) => MatOS.Web.Support.NodeQuery.With(path, Node);

    /// <summary>The computer of the page (its name); the reason when a node cannot be asked now.</summary>
    private async Task<string?> ComputerAsync()
    {
        Here = VolumeView.Computer(await _volumes.NodeNameAsync(Node, HttpContext.RequestAborted));
        return await _volumes.NodeProblemAsync(Node, HttpContext.RequestAborted);
    }

    /// <summary>The saved volume on an edit: whether a password is stored, who uses it, how big it is.</summary>
    public VolumeView? Stored { get; private set; }

    /// <summary>MatDock makes a volume of a folder of this machine (apiVersion 13): the kind is offered.</summary>
    public bool CanMakeFolders { get; private set; }

    /// <summary>The apps that keep a data folder on it.</summary>
    public List<InstalledApp> Choosing { get; private set; } = [];

    public string? TestMessage { get; private set; }

    public bool TestOk { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public class InputModel
    {
        [StringLength(63, ErrorMessage = "The name is at most 63 characters.")]
        public string? Name { get; set; }

        public VolumeKind Kind { get; set; } = VolumeKind.Local;

        [StringLength(200, ErrorMessage = "The description is at most 200 characters.")]
        public string? Description { get; set; }

        public string? Host { get; set; }

        public string? Share { get; set; }

        public string? Path { get; set; }

        public string? Username { get; set; }

        [DataType(DataType.Password)]
        public string? Password { get; set; }

        public string? Domain { get; set; }

        public string? Version { get; set; }

        public bool ReadOnly { get; set; }

        public string? Options { get; set; }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await _volumes.IsAvailableAsync(HttpContext.RequestAborted))
        {
            StatusMessage = "Volumes cannot be used right now: MatDock does not answer or is not up to date.";
            IsError = true;
            return RedirectToPage("/Volumes/Index", new { node = Node });
        }

        if (await ComputerAsync() is { } offline)
        {
            StatusMessage = offline;
            IsError = true;
            return RedirectToPage("/Volumes/Index", new { node = Node });
        }

        CanMakeFolders = await _volumes.CanMakeFoldersAsync(HttpContext.RequestAborted);
        if (IsEdit)
        {
            if (!await LoadAsync())
            {
                return NotFound();
            }

            var s = Stored!;
            Input = new InputModel
            {
                Name = s.Name,
                Kind = s.Kind,
                Description = s.Description,
                Host = s.Host,
                Share = s.Share,
                Path = s.Path,
                Username = s.Username,
                Domain = s.Domain,
                Version = s.Version,
                ReadOnly = s.ReadOnly,
                Options = s.Options,
            };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await CheckAsync())
        {
            return Page();
        }

        var ct = HttpContext.RequestAborted;
        if (IsEdit)
        {
            if (!Stored!.IsShare)
            {
                ModelState.AddModelError(string.Empty, $"A volume on {Here} keeps its settings: its data lies in it.");
                return Page();
            }

            // The share is tested as it will be, before the old one goes.
            var (works, why) = await _volumes.TestAsync(ToInput(), isEdit: true, ct, Node);
            if (!works)
            {
                (TestOk, TestMessage) = (false, why);
                return Page();
            }

            var error = await _volumes.ChangeAsync(ToInput(), ct, Node);
            if (error is not null)
            {
                ModelState.AddModelError(string.Empty, error);
                return Page();
            }

            this.Audit("volume.change", Name);
            StatusMessage = $"The share {Name} was changed. {why}";
            return RedirectToPage("/Volumes/Index", new { node = Node });
        }

        if (Input.Kind != VolumeKind.Local)
        {
            var (works, why) = await _volumes.TestAsync(ToInput(), isEdit: false, ct, Node);
            if (!works)
            {
                (TestOk, TestMessage) = (false, why);
                return Page();
            }

            StatusMessage = $"The volume {Input.Name!.Trim()} was made. {why}";
        }
        else
        {
            StatusMessage = $"The volume {Input.Name!.Trim()} was made on {Here}.";
        }

        var created = await _volumes.CreateAsync(ToInput(), ct, Node);
        if (created is not null)
        {
            StatusMessage = null;
            ModelState.AddModelError(string.Empty, created);
            return Page();
        }

        this.Audit("volume.create", Input.Name!.Trim(), Input.Kind.ToString());
        return RedirectToPage("/Volumes/Index", new { node = Node });
    }

    /// <summary>
    /// A new network share made from a dialog where a volume is chosen (_NewShareDialog, js/volumes.js): tested first, then made with the mark of MatOS. Answers JSON:
    /// <c>{ok, name, label}</c>, or <c>{ok: false, message}</c>.
    /// </summary>
    public async Task<IActionResult> OnPostQuickAsync([Bind(Prefix = "ns")] VolumeInput ns)
    {
        var ct = HttpContext.RequestAborted;
        if (!await _volumes.IsAvailableAsync(ct))
        {
            return new JsonResult(new { ok = false, message = "Volumes cannot be used right now: MatDock does not answer or is not up to date." });
        }

        if (await ComputerAsync() is { } offline)
        {
            return new JsonResult(new { ok = false, message = offline });
        }

        ns.Name = ns.Name?.Trim() ?? string.Empty;
        if (ns.Kind is not (VolumeKind.Smb or VolumeKind.Nfs or VolumeKind.Folder))
        {
            return new JsonResult(new { ok = false, message = "Choose SMB, NFS or a folder of this machine." });
        }

        if (ns.Kind == VolumeKind.Folder && !await _volumes.CanMakeFoldersAsync(ct))
        {
            return new JsonResult(new { ok = false, message = "MatDock cannot make a volume of a folder yet: update MatDock first (Settings, Updates)." });
        }

        if (ns.Kind == VolumeKind.Folder)
        {
            ns.Host = null;
            ns.Share = null;
            ns.ReadOnly = false;
        }

        if (ns.Kind == VolumeKind.Nfs && string.IsNullOrWhiteSpace(ns.Share) is false)
        {
            ns.Share = null;
        }

        var (ok, message) = await _volumes.TestAsync(ns, isEdit: false, ct, Node);
        if (!ok)
        {
            return new JsonResult(new { ok = false, message = (ns.Kind == VolumeKind.Folder ? "The folder cannot be used: " : "The share does not work: ") + message });
        }

        if (await _volumes.CreateAsync(ns, ct, Node) is { } refused)
        {
            return new JsonResult(new { ok = false, message = refused });
        }

        var made = await _volumes.GetAsync(ns.Name, size: false, ct, Node);
        return new JsonResult(new { ok = true, name = ns.Name, label = made is null ? ns.Name : MatOS.Web.Support.DataFoldersView.Label(made) });
    }

    public async Task<IActionResult> OnPostTestAsync()
    {
        if (!await CheckAsync())
        {
            return Page();
        }

        (TestOk, TestMessage) = await _volumes.TestAsync(ToInput(), IsEdit, HttpContext.RequestAborted, Node);
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!IsEdit)
        {
            return RedirectToPage("/Volumes/Index", new { node = Node });
        }

        var error = await ComputerAsync() ?? await _volumes.DeleteAsync(Name!, HttpContext.RequestAborted, Node);
        HttpContext.Audit("volume.delete", Name, error, error is null ? AuditOutcome.Succeeded : AuditOutcome.Failed);
        StatusMessage = error is null ? $"The volume {Name} was removed." : $"The volume {Name} was not removed: {error}";
        IsError = error is not null;
        return error is null ? RedirectToPage("/Volumes/Index", new { node = Node }) : RedirectToPage(new { name = Name, node = Node });
    }

    /// <summary>The saved volume of an edit (only one of MatOS's own) and the apps that chose it.</summary>
    private async Task<bool> LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        try
        {
            Stored = await _volumes.GetAsync(Name!, size: true, ct, Node);
        }
        catch (InvalidOperationException)
        {
            Stored = null;
        }

        if (Stored is null || !Stored.Ours)
        {
            return false;
        }

        Choosing = await _volumes.AppsChoosingAsync(Stored.Name, ct, Node);
        return true;
    }

    /// <summary>The attributes, then what the kind needs; an edit loads what is stored (the name and the kind stay).</summary>
    private async Task<bool> CheckAsync()
    {
        if (await ComputerAsync() is { } offline)
        {
            ModelState.AddModelError(string.Empty, offline);
            return false;
        }

        if (IsEdit)
        {
            if (!await LoadAsync())
            {
                ModelState.AddModelError(string.Empty, "The volume does not exist any more.");
                return false;
            }

            Input.Name = Stored!.Name;
            Input.Kind = Stored.Kind;
        }
        else if (string.IsNullOrWhiteSpace(Input.Name))
        {
            ModelState.AddModelError("Input.Name", "Please enter a name.");
        }

        CanMakeFolders = await _volumes.CanMakeFoldersAsync(HttpContext.RequestAborted);
        if (!Enum.IsDefined(Input.Kind) || Input.Kind == VolumeKind.Other || (Input.Kind == VolumeKind.Folder && !IsEdit && !CanMakeFolders))
        {
            ModelState.AddModelError("Input.Kind", "Choose this machine, a folder of this machine, an SMB share or an NFS share.");
        }

        if (ModelState.IsValid && VolumeService.Validate(ToInput(), IsEdit) is { } problem)
        {
            ModelState.AddModelError(string.Empty, problem);
        }

        return ModelState.IsValid;
    }

    private VolumeInput ToInput() => new()
    {
        Name = (IsEdit ? Name : Input.Name)?.Trim() ?? string.Empty,
        Kind = Input.Kind,
        Description = Input.Description,
        Host = Input.Host,
        Share = Input.Share,
        Path = Input.Path,
        Username = Input.Username,
        Password = Input.Password,
        Domain = Input.Domain,
        Version = Input.Version,
        ReadOnly = Input.ReadOnly,
        Options = Input.Options,
    };
}
