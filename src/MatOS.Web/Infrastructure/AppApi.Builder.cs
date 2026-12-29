using MatOS.Core.Builder;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Web.Pages.Builder;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The App Builder for the app on a phone (docs/ARCHITECTURE.md "The App Builder"): the built apps, a new one, the conversation with the AI at work, the versions, and
/// installing, applying, backing up and removing. The files, the settings and the entry of an app stay in the browser.
/// </summary>
public static partial class AppApi
{
    public sealed record NewBuildBody(string? Name, string? Description, string? Stack, BuilderSwitches? Switches, bool? PlanFirst);

    /// <summary>A message to the AI: <c>build</c> a change, only <c>ask</c>, or <c>fix</c> what the log of the installed app says.</summary>
    public sealed record SendBody(string? Mode, string? Text);

    public sealed record AnswerBody(long Message, List<string?>? Answers, bool? Build);

    public sealed record ModelBody(string? Model);

    public sealed record InstallBuiltBody(Dictionary<string, string?>? Options);

    private static void MapBuilder(RouteGroupBuilder admin)
    {
        admin.MapGet("/builder", async (BuilderService builder, BuilderAi ai, CancellationToken ct) =>
        {
            var problem = await builder.ProblemAsync(ct);
            var provider = await ai.ProviderAsync(ct);
            var installed = await builder.InstalledIdsAsync(ct);
            return Answer(new
            {
                problem,
                ai = provider?.Name,
                apps = (await builder.ListAsync(ct)).Select(a => BuiltOf(a, a.InstalledAppId is { } id && installed.Contains(id))),
                templates = BuilderTemplates.All.Select(t => new { id = t.Id, name = t.Name, blurb = t.Blurb, description = t.Description, stack = t.Stack, switches = t.Switches }),
                stacks = BuilderStacks.All.Select(s => new { id = s, name = BuilderStacks.Label(s) }),
            });
        });

        admin.MapPost("/builder", async (NewBuildBody? body, BuilderService builder, CancellationToken ct) =>
        {
            var request = new NewAppRequest(body?.Name, body?.Description, body?.Stack ?? BuilderStacks.Auto, body?.Switches ?? new BuilderSwitches(true, true, false, false, false, false), body?.PlanFirst ?? true);
            var (app, _, errors) = await builder.CreateAsync(request, ct);
            return app is null ? Problem(StatusCodes.Status409Conflict, string.Join(" ", errors.Values)) : Answer(new { id = app.Id });
        });

        admin.MapGet("/builder/{id:long}", async (long id, BuilderService builder, BuilderLive live, JobService jobs, CancellationToken ct) =>
        {
            if (await builder.GetAsync(id, ct) is not { } app)
            {
                return NoBuilt();
            }

            var installed = await builder.InstalledOfAsync(app, ct);
            var runs = installed is { Lifecycle: AppLifecycle.Installed };
            var active = installed is null ? null : await jobs.GetActiveAsync(installed.Id, ct);
            var manifest = BuilderManifest.FromJson(app.ManifestJson);
            if (manifest is not null)
            {
                BuilderLocks.FromJson(app.LocksJson).Apply(manifest);
            }

            return Answer(new
            {
                app = BuiltOf(app, installed is not null),
                description = app.Description,
                tagline = manifest?.Tagline,
                uses = app.Switches.Labels(),
                model = app.Model,
                version = app.CurrentVersion,
                applied = runs ? app.AppliedVersion : 0,
                waits = runs && app.CurrentVersion > 0 && app.AppliedVersion != app.CurrentVersion,
                busy = BuilderService.Busy(app) || builder.Engaged(id),
                canFix = runs,
                canInstall = installed is null && app.CurrentVersion > 0,
                job = active is null ? null : JobView(active),
                options = installed is null ? manifest?.OptionList.Select(o => new { key = o.Key, label = o.Label, type = o.Type, @default = o.IsSecret ? null : o.Default, help = o.Help, required = o.Required }) : null,
                turns = BuilderConversation.Timeline(app.Versions, app.Messages).Select(t => TurnOf(t, app)),
                live = BuilderEndpoints.LiveOf(live.Get(id)),
            });
        });

        // What the AI does now: the app asks it every second while it works, the whole conversation only when it is done.
        admin.MapGet("/builder/{id:long}/live", async (long id, BuilderService builder, BuilderLive live, CancellationToken ct) =>
            live.Get(id) is { } work ? Answer(BuilderEndpoints.LiveOf(work)!)
            : await builder.GetAsync(id, ct) is { } app ? Answer(new { active = false, waiting = BuilderService.Busy(app) || builder.Engaged(id) })
            : NoBuilt());

        admin.MapGet("/builder/{id:long}/models", async (long id, BuilderService builder, BuilderAi ai, CancellationToken ct) =>
            await builder.GetAsync(id, ct) is { } app ? Answer(new { current = app.Model, models = await ai.ModelsAsync(ct) }) : NoBuilt());

        admin.MapGet("/builder/{id:long}/icon", async (long id, HttpContext http, BuilderService builder, CancellationToken ct) =>
        {
            if (await builder.GetAsync(id, ct) is not { IconSvg: { } svg } || SvgIcon.Problem(svg) is not null)
            {
                return Problem(StatusCodes.Status404NotFound, "There is no picture.");
            }

            http.Response.Headers.ContentSecurityPolicy = BuilderEndpoints.IconPolicy;
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Text(svg, "image/svg+xml; charset=utf-8");
        });

        admin.MapPost("/builder/{id:long}/send", async (long id, SendBody? body, BuilderService builder, CancellationToken ct) => Outcome(body?.Mode switch
        {
            "ask" => await builder.AskAsync(id, body.Text, ct),
            "fix" => await builder.FixFromLogAsync(id, body.Text, ct),
            "build" => await builder.PromptAsync(id, body.Text, ct),
            _ => BuilderOutcome.Refused("Choose what the AI should do."),
        }));

        admin.MapPost("/builder/{id:long}/answer", async (long id, AnswerBody body, BuilderService builder, CancellationToken ct) =>
            Outcome(await builder.AnswerAsync(id, body.Message, body.Answers ?? [], body.Build ?? true, ct)));

        admin.MapPost("/builder/{id:long}/model", async (long id, ModelBody? body, BuilderService builder, CancellationToken ct) => Outcome(await builder.SetModelAsync(id, body?.Model, ct)));

        admin.MapPost("/builder/{id:long}/use", async (long id, int? number, BuilderService builder, CancellationToken ct) => Outcome(await builder.UseVersionAsync(id, number ?? 0, ct)));

        admin.MapPost("/builder/{id:long}/install", async (long id, InstallBuiltBody? body, BuilderService builder, CancellationToken ct) => Outcome(await builder.InstallAsync(id, ct, body?.Options)));

        admin.MapPost("/builder/{id:long}/{command:regex(^(stop|apply|backup|remove)$)}", async (long id, string command, BuilderService builder, CancellationToken ct) => Outcome(command switch
        {
            "stop" => await builder.StopAsync(id, ct),
            "apply" => await builder.ApplyAsync(id, ct),
            "backup" => await builder.BackupAsync(id, ct),
            _ => await builder.RemoveAsync(id, ct),
        }));
    }

    private static IResult NoBuilt() => Problem(StatusCodes.Status404NotFound, "This app is not in the App Builder any more.");

    /// <summary>The job of a request, when it has one, or why it was refused.</summary>
    private static IResult Outcome(BuilderOutcome outcome) => outcome.Error is { } error ? Problem(StatusCodes.Status409Conflict, error) : Answer(new { job = outcome.JobId });

    private static object BuiltOf(BuiltApp app, bool installed)
    {
        var (text, pill) = IndexModel.StateOf(app, installed);
        return new
        {
            id = app.Id,
            slug = app.Slug,
            name = app.Name,
            icon = app.IconSvg is null ? null : $"{Root}/builder/{app.Id}/icon?v={app.CurrentVersion}",
            status = text,
            state = pill["mat-pill--".Length..],
            busy = BuilderService.Busy(app),
            last = IndexModel.LastLine(app),
            version = app.CurrentVersion,
            installed = installed ? app.InstalledAppId : null,
        };
    }

    /// <summary>One turn of the conversation: a version (what was asked, what the AI did), a question of the person, or an answer of the AI.</summary>
    private static object TurnOf(ConversationItem item, BuiltApp app)
    {
        if (item.Version is { } v)
        {
            return new
            {
                id = $"v{v.Number}",
                kind = "version",
                at = Utc(v.CreateDate),
                state = v.State.ToString().ToLowerInvariant(),
                text = v.Prompt,
                number = v.Number,
                summary = v.Summary,
                error = v.Error,
                restoredFrom = v.RestoredFrom,
                files = v.FileCount,
                changed = v.ChangedCount,
                current = v.Number == app.CurrentVersion,
                applied = v.Number == app.AppliedVersion && v.State == BuildState.Built,
                job = v.JobId,
                checks = BuildCheck.FromJson(v.ChecksJson).Select(c => new { name = c.Name, state = c.State, detail = c.Detail }),
            };
        }

        var m = item.Message!;
        var questions = BuilderQuestion.FromJson(m.QuestionsJson);
        return new
        {
            id = $"m{m.Id}",
            message = m.Id,
            kind = m.Kind.ToString().ToLowerInvariant(),
            at = Utc(m.CreateDate),
            state = m.State.ToString().ToLowerInvariant(),
            text = m.Text,
            error = m.Error,
            questions = questions.Select(q => new { text = q.Text, options = q.Options }),
            suggestions = BuilderQuestion.ListFromJson(m.SuggestionsJson),
            answers = m.Answers,
            // a plan waits to be built, questions wait for their answers
            open = m.State == BuilderMessageState.Done && m.Answers is null && (m.Kind == BuilderMessageKind.Plan ? m.BuiltAs is null : questions.Count > 0),
            builtAs = m.BuiltAs,
        };
    }
}
