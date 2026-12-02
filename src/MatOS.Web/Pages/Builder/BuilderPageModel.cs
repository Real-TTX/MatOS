using MatOS.Core.Builder;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Builder;

/// <summary>What the live card of the conversation shows: the app, what the AI works on (a version or an answer), its job once it started, and the words of the wait.</summary>
public sealed record BuilderLiveCard(long AppId, int? Version, long? JobId, bool Started, string Waiting);

/// <summary>A version as its card shows it (the conversation, the page Versions): the app, the version, and whether something can be done with it now.</summary>
public sealed record BuilderVersionCard(BuiltApp App, BuiltVersion Version, bool Busy, bool Installed, bool Prompt = false);

/// <summary>
/// The pages of one app of the builder (its workspace: Conversation, Files, Versions, Settings, Entry) share its head (<c>_BuilderHead</c>): the app, the installed app it
/// runs as, what the AI works on now, the job of the installed app, and the tabs. The actions of the head post to the page Conversation (<see cref="AppModel"/>).
/// </summary>
public abstract class BuilderPageModel : PageModel
{
    protected BuilderPageModel(BuilderService builder, JobService jobs)
    {
        Builder = builder;
        Jobs = jobs;
    }

    protected BuilderService Builder { get; }

    protected JobService Jobs { get; }

    public BuiltApp App { get; private set; } = default!;

    /// <summary>The installed app it runs as, or null.</summary>
    public InstalledApp? Installed { get; private set; }

    /// <summary>The version being written, built or tried now (or waiting for its turn).</summary>
    public BuiltVersion? Working { get; private set; }

    /// <summary>The answer the AI writes now (or that waits for its turn).</summary>
    public BuiltMessage? Talking { get; private set; }

    /// <summary>A job of the installed app in the main lane (its install or update), or null.</summary>
    public Job? AppJob { get; private set; }

    /// <summary>The manifest of the version the app is on with the person's words over it (Settings), or null before one was built.</summary>
    public BuilderManifest? Manifest { get; private set; }

    /// <summary>The same as the AI wrote it.</summary>
    public BuilderManifest? AiManifest { get; private set; }

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public bool IsError { get; set; }

    /// <summary>The tab of the page: conversation, files, versions, settings or entry.</summary>
    public abstract string ActiveTab { get; }

    /// <summary>A job of the builder works on the app or waits for it that the database does not show (a version taken back).</summary>
    public bool Engaged { get; private set; }

    public bool Busy => Working is not null || Talking is not null || Engaged;

    public bool Built => App.CurrentVersion > 0;

    public bool IsInstalled => Installed is { Lifecycle: AppLifecycle.Installed };

    /// <summary>A newer version waits for the person to apply it to the installed app.</summary>
    public bool Waits => IsInstalled && Built && App.AppliedVersion != App.CurrentVersion;

    public string? IconUrl => App.IconSvg is null ? null : BuiltEntry.IconUrl(App.Slug, App.CurrentVersion);

    public TabBarModel Tabs => new()
    {
        Tabs =
        [
            new() { Title = "Conversation", Href = $"/Builder/App?id={App.Id}", Icon = "message-square", Active = ActiveTab == "conversation" },
            new() { Title = "Files", Href = $"/Builder/Files?id={App.Id}", Icon = "code", Active = ActiveTab == "files" },
            new() { Title = "Versions", Href = $"/Builder/Versions?id={App.Id}", Icon = "layers", Active = ActiveTab == "versions", Badge = App.Versions.Count > 0 ? App.Versions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : null },
            new() { Title = "Settings", Href = $"/Builder/Settings?id={App.Id}", Icon = "sliders", Active = ActiveTab == "settings" },
            new() { Title = "Entry", Href = $"/Builder/Entry?id={App.Id}", Icon = "file-text", Active = ActiveTab == "entry" },
        ],
    };

    protected async Task<bool> LoadAsync(long id)
    {
        var ct = HttpContext.RequestAborted;
        if (await Builder.GetAsync(id, ct) is not { } app)
        {
            return false;
        }

        App = app;
        Installed = await Builder.InstalledOfAsync(app, ct);
        Working = app.Versions.Where(v => v.State is BuildState.Queued or BuildState.Writing or BuildState.Building).OrderByDescending(v => v.Number).FirstOrDefault();
        Talking = app.Messages.Where(m => m.State is BuilderMessageState.Waiting or BuilderMessageState.Writing).OrderByDescending(m => m.Id).FirstOrDefault();
        AppJob = Installed is null ? null : await Jobs.GetActiveAsync(Installed.Id, ct);
        Engaged = Builder.Engaged(id);
        AiManifest = BuilderManifest.FromJson(app.ManifestJson);
        Manifest = BuilderManifest.FromJson(app.ManifestJson);
        if (Manifest is not null)
        {
            BuilderLocks.FromJson(app.LocksJson).Apply(Manifest);
        }
        return true;
    }

    /// <summary>The state of a version in a word, and the tone of its pill.</summary>
    public static (string Text, string Pill) StateOf(BuiltVersion version) => version.State switch
    {
        BuildState.Queued => ("Waiting", "mat-pill--busy"),
        BuildState.Writing => ("Writing", "mat-pill--busy"),
        BuildState.Building => ("Building", "mat-pill--busy"),
        BuildState.Built => ("Built", "mat-pill--ok"),
        _ => ("Failed", "mat-pill--error"),
    };

    /// <summary>Back to a page of the app with the message of what happened (an error as an alert).</summary>
    protected IActionResult Done(long id, string? error, string? message, string page = "/Builder/App")
    {
        if (error is not null)
        {
            StatusMessage = error;
            IsError = true;
        }
        else if (message is not null)
        {
            StatusMessage = message;
        }

        return RedirectToPage(page, new { id });
    }
}
