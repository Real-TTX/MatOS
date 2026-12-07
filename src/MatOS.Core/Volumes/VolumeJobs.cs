using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Engines;
using MatOS.Core.Jobs;
using MatOS.Core.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Volumes;

/// <summary>Where a volume goes for an app: one of its data folders (the compose volume), or an extra mount at a path of one of its services.</summary>
public sealed record VolumeTarget(long AppId, string? Folder, AppMount? Mount);

/// <summary>
/// The jobs of the volumes (docs/ARCHITECTURE.md "Volumes and the file explorer"): a volume copied into a new one of MatOS (MatDock copies what it holds), and a volume
/// given to an app (its choice saved, the app deployed again). A volume of another app is copied first, so removing that app never takes it along.
/// </summary>
public static class VolumeJobs
{
    /// <summary>The log of these jobs (the job's scope names the job).</summary>
    private static ILogger LoggerOf(JobContext ctx)
        => ctx.Services.GetService<ILoggerFactory>()?.CreateLogger(typeof(VolumeJobs)) ?? NullLogger.Instance;

    /// <summary>
    /// Copies <paramref name="from"/> into the new volume <paramref name="name"/> and, with <paramref name="target"/>, gives the copy to that app. Both are on one
    /// computer (<paramref name="node"/>, null: this machine): the copy is made where the volume is, and only an app there gets it.
    /// </summary>
    public static Func<JobContext, Task> Copy(string from, string name, string? description, VolumeTarget? target, long? node = null)
        => async ctx =>
        {
            var volumes = ctx.Services.GetRequiredService<VolumeService>();
            ctx.Log($"Making the volume {name} ...");
            if (await volumes.CreateAsync(new VolumeInput { Name = name, Kind = VolumeKind.Local, Description = description ?? $"Copy of {from}" }, ctx.Cancellation, node) is { } refused)
            {
                throw new InvalidOperationException(refused);
            }

            ctx.Log($"Copying what {from} holds into {name} (this takes as long as the files are large) ...");
            await ctx.Services.GetRequiredService<MatDockClient>().TransferAsync(from, string.Empty, name, string.Empty, move: false, ctx.Cancellation, node);
            ctx.Log("The copy is complete.");
            LoggerOf(ctx).LogInformation("Copied the volume {From} into the new volume {Volume}", from, name);
            if (target is not null)
            {
                await AssignAsync(ctx, name, target, node);
            }
        };

    /// <summary>Gives <paramref name="volume"/> (of <paramref name="node"/>) to an app on the same computer (a data folder or an extra mount) and deploys the app again.</summary>
    public static Func<JobContext, Task> Assign(string volume, VolumeTarget target, long? node = null) => ctx => AssignAsync(ctx, volume, target, node);

    private static async Task AssignAsync(JobContext ctx, string volume, VolumeTarget target, long? node)
    {
        var apps = ctx.Services.GetRequiredService<AppService>();
        var app = await apps.GetAsync(target.AppId, ctx.Cancellation) ?? throw new InvalidOperationException("The app does not exist any more.");
        if (app.NodeId != node)
        {
            throw new InvalidOperationException($"{app.Name} runs on another computer than {volume}: an app gets only a volume of its own computer.");
        }

        var catalog = ctx.Services.GetRequiredService<CatalogService>().Get(app.CatalogId) ?? throw new InvalidOperationException("The catalog entry of the app no longer exists.");
        var variables = AppVariables.Deserialize(catalog, app.VariablesJson, ctx.Services.GetRequiredService<ISecretProtector>());
        var choices = Choices(catalog, variables, volume, target);
        ctx.Log(target.Mount is { } mount ? $"{app.Name} gets {volume} at {mount.Service}:{mount.Path}." : $"{app.Name} keeps its {catalog.Folders.First(f => f.Volume == target.Folder).Name} on {volume}.");
        var errors = await apps.SetFoldersAsync(app.Id, choices, ctx.Cancellation);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        await apps.RunRedeployAsync(app.Id, ctx.Log, ctx.Cancellation);
        LoggerOf(ctx).LogInformation("Gave the volume {Volume} to {App} ({Place})", volume, app.Slug,
            target.Mount is { } at ? $"{at.Service}:{at.Path}" : "data folder " + target.Folder);
    }

    /// <summary>
    /// The choices of an app after <paramref name="volume"/> is given to it: the data folders as they are with the one named set to the volume, or the extra mounts
    /// with the new one added (one at the same place is replaced).
    /// </summary>
    public static Dictionary<string, string?> Choices(CatalogApp catalog, IReadOnlyDictionary<string, string> variables, string volume, VolumeTarget target)
    {
        var choices = catalog.Folders.ToDictionary(f => f.Key, f => (string?)variables.GetValueOrDefault(f.Key));
        if (target.Mount is { } mount)
        {
            var mounts = AppVariables.Mounts(variables).Where(m => !(m.Service == mount.Service && AppMounts.NormalizePath(m.Path) == AppMounts.NormalizePath(mount.Path))).ToList();
            mounts.Add(mount with { Volume = volume });
            choices[AppMounts.Key] = AppMounts.Format(mounts);
        }
        else if (catalog.Folders.FirstOrDefault(f => f.Volume == target.Folder) is { } folder)
        {
            choices[folder.Key] = volume;
        }
        else
        {
            throw new InvalidOperationException($"{catalog.Name} has no data folder {target.Folder}.");
        }

        return choices;
    }
}
