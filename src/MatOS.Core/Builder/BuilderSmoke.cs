using MatOS.Core.Apps;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using Microsoft.Extensions.Options;

namespace MatOS.Core.Builder;

/// <summary>How the smoke test of a version ended: whether it passed, the lines of the checklist it adds, what failed in a sentence, and the app's log.</summary>
public sealed record SmokeResult(bool Passed, IReadOnlyList<BuildCheck> Checks, string? Problem, string Log);

/// <summary>
/// The smoke test of a version (docs/ARCHITECTURE.md "The App Builder", "Tried before it counts"): the image just built is started once in a throwaway container on
/// MatOS's shared network, with its companions, volumes of its own and the defaults of its options, and asked its health path and <c>/</c>. A version whose app
/// stops, does not answer within <see cref="MaxStart"/> or answers <c>/</c> with an error goes back to the AI with its log, like a failed build. Everything it
/// started is removed again, whatever happened. Runs inside a job of the builder's lane (Docker directly, as the build does).
/// </summary>
public sealed class BuilderSmoke
{
    public const string HttpClientName = "builder-try";

    /// <summary>The label of every container and volume of a smoke test (so a leftover is recognised).</summary>
    public const string Label = "matos.builder.try";

    public static readonly TimeSpan MaxStart = TimeSpan.FromSeconds(75);

    /// <summary>How long the health path may refuse (4xx) before the smoke test gives up early.</summary>
    public static readonly TimeSpan SteadyRefusal = TimeSpan.FromSeconds(10);

    private readonly DockerCli _cli;
    private readonly DockerService _docker;
    private readonly IHttpClientFactory _http;
    private readonly string _network;

    public BuilderSmoke(DockerCli cli, DockerService docker, IHttpClientFactory http, IOptions<MatOSOptions> options)
    {
        _cli = cli;
        _docker = docker;
        _http = http;
        _network = options.Value.NetworkName;
    }

    /// <summary>The name of the container of a smoke test (the companions add their name).</summary>
    public static string NameOf(string slug, int number) => $"matos-try-{slug}-{number}";

    /// <summary>
    /// The environment the app gets in its smoke test: the time zone, the defaults of its options (a secret made up), its companions at their containers. No binding:
    /// a built app starts without them (Instructions/container.md).
    /// </summary>
    public static Dictionary<string, string> Environment(BuilderManifest manifest, string name, string postgresPassword)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["TZ"] = "UTC" };
        foreach (var option in manifest.OptionList)
        {
            if (option.IsSecret)
            {
                env[option.Key] = AppVariables.GenerateSecret();
            }
            else if (option.Default is { Length: > 0 } value)
            {
                env[option.Key] = value;
            }
        }

        foreach (var (key, value) in BuilderCompanions.Environment(manifest.CompanionList, companion => $"{name}-{companion}", postgresPassword))
        {
            env[key] = value;
        }

        return env;
    }

    /// <summary>Whether a status of <c>/</c> is an app that works: anything below 500 (a sign-in may redirect or refuse).</summary>
    public static bool StartPageWorks(int status) => status is > 0 and < 500;

    public async Task<SmokeResult> RunAsync(string slug, int number, string image, BuilderManifest manifest, Action<string> log, CancellationToken ct)
    {
        var name = NameOf(slug, number);
        var containers = new List<string>();
        var volumes = new List<string>();
        var checks = new List<BuildCheck>();
        var reachable = !string.IsNullOrEmpty(await _docker.GetSelfContainerNameAsync(ct));
        var password = AppVariables.GenerateSecret();
        try
        {
            await RemoveAsync([name, .. manifest.CompanionList.Select(c => $"{name}-{c}")], [], CancellationToken.None);
            await _docker.EnsureNetworkAsync(ct);
            log($"Trying {image} in a container of its own ({name}) ...");

            foreach (var companion in manifest.CompanionList)
            {
                var container = $"{name}-{companion}";
                var volume = $"{container}-data";
                var args = new List<string> { "run", "-d", "--name", container, "--network", _network, "--label", $"{Label}={slug}", "-v", $"{volume}:{BuilderCompanions.DataPath(companion)}" };
                if (companion == BuilderCompanions.Postgres)
                {
                    args.AddRange(["-e", $"POSTGRES_DB={BuilderCompanions.PostgresDatabase}", "-e", $"POSTGRES_USER={BuilderCompanions.PostgresDatabase}", "-e", $"POSTGRES_PASSWORD={password}"]);
                }

                args.Add(BuilderCompanions.Image(companion));
                containers.Add(container);
                volumes.Add(volume);
                var started = await _cli.RunAsync(args, ct: ct);
                if (!started.Success)
                {
                    checks.Add(new BuildCheck("It starts", BuildCheck.Failed, $"{BuilderCompanions.Label(companion)} did not start."));
                    return new SmokeResult(false, checks, $"{BuilderCompanions.Label(companion)} could not be started beside the app: {Short(started.Message)}", string.Empty);
                }
            }

            var run = new List<string> { "run", "-d", "--name", name, "--network", _network, "--label", $"{Label}={slug}" };
            foreach (var (path, volume) in new[] { (manifest.DataPath, $"{name}-data") }.Concat(manifest.VolumeList.Select(v => (v.Path, $"{name}-{v.Name}"))))
            {
                run.AddRange(["-v", $"{volume}:{path}"]);
                volumes.Add(volume);
            }

            foreach (var (key, value) in Environment(manifest, name, password))
            {
                run.AddRange(["-e", $"{key}={value}"]);
            }

            run.Add(image);
            containers.Add(name);
            var app = await _cli.RunAsync(run, ct: ct);
            if (!app.Success)
            {
                checks.Add(new BuildCheck("It starts", BuildCheck.Failed, "Docker could not start the image."));
                return new SmokeResult(false, checks, "Docker could not start the image: " + Short(app.Message), string.Empty);
            }

            return await WatchAsync(name, manifest, reachable, checks, log, ct);
        }
        finally
        {
            await RemoveAsync(containers, volumes, CancellationToken.None);
        }
    }

    /// <summary>Waits until the app answers its health path (or stops, or the time is up), then asks <c>/</c>, and reads its log.</summary>
    private async Task<SmokeResult> WatchAsync(string name, BuilderManifest manifest, bool reachable, List<BuildCheck> checks, Action<string> log, CancellationToken ct)
    {
        var client = _http.CreateClient(HttpClientName);
        var deadline = DateTime.UtcNow + MaxStart;
        var health = 0;
        string? stopped = null;
        var quiet = TimeSpan.FromSeconds(8);
        DateTime? refused = null;

        // A manifest of before the health path asks / only: an app that answers it below 500 is up.
        var asked = manifest.HealthPath.Length > 0;
        var path = asked ? manifest.HealthPath : "/";
        bool Healthy(int status) => asked ? status is >= 200 and < 300 : StartPageWorks(status);
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            var state = await _cli.RunAsync(["inspect", "--format", "{{.State.Status}} {{.State.ExitCode}}", name], ct: ct);
            var parts = state.StdOut.Trim().Split(' ');
            if (!state.Success || parts[0] is "exited" or "dead")
            {
                stopped = parts.Length > 1 ? parts[1] : "?";
                break;
            }

            if (!reachable)
            {
                // MatOS does not run in Docker (development): it cannot reach the shared network, so a container that keeps running is enough.
                if (DateTime.UtcNow - start >= quiet)
                {
                    break;
                }

                continue;
            }

            health = await StatusAsync(client, name, manifest.Port, path, ct);
            if (Healthy(health))
            {
                break;
            }

            // A server that answers, but not its health path (404, 401 ...), is not going to: a few seconds of that are enough.
            refused = asked && health is >= 400 and < 500 ? refused ?? DateTime.UtcNow : null;
            if (refused is { } since && DateTime.UtcNow - since >= SteadyRefusal)
            {
                break;
            }
        }

        var appLog = await LogAsync(name, ct);
        if (stopped is not null)
        {
            checks.Add(new BuildCheck("It starts", BuildCheck.Failed, $"It stopped right after it started (exit code {stopped})."));
            return new SmokeResult(false, checks, $"The app stopped right after it started (exit code {stopped}). Its log says why.", appLog);
        }

        checks.Add(new BuildCheck("It starts", BuildCheck.Ok, $"In {(int)(DateTime.UtcNow - start).TotalSeconds} s."));
        if (!reachable)
        {
            checks.Add(new BuildCheck($"It answers {path}", BuildCheck.Skipped, "MatOS does not run in Docker here, so it cannot ask."));
            return new SmokeResult(true, checks, null, appLog);
        }

        if (!Healthy(health))
        {
            checks.Add(new BuildCheck($"It answers {path}", BuildCheck.Failed, health == 0 ? $"No answer within {MaxStart.TotalSeconds:0} s." : $"It answered {health}."));
            return new SmokeResult(false, checks, health == 0 ? $"The app did not answer GET {path} (port {manifest.Port}) within {MaxStart.TotalSeconds:0} seconds." : $"The app answered {health} at GET {path} (port {manifest.Port}): the health path must answer ok.", appLog);
        }

        checks.Add(new BuildCheck($"It answers {path}", BuildCheck.Ok, null));
        var home = await StatusAsync(client, name, manifest.Port, "/", ct);
        if (!StartPageWorks(home))
        {
            appLog = await LogAsync(name, ct);
            var said = home == 0 ? "did not answer" : $"answered {home}";
            checks.Add(new BuildCheck("The start page works", BuildCheck.Failed, $"/ {said}."));
            return new SmokeResult(false, checks, $"The start page GET / {said}. Its log says why.", appLog);
        }

        checks.Add(new BuildCheck("The start page works", BuildCheck.Ok, $"/ answered {home}."));
        log(asked ? $"It started and answered ({path} and /)." : "It started and answered /.");
        return new SmokeResult(true, checks, null, appLog);
    }

    private static async Task<int> StatusAsync(HttpClient client, string host, int port, string path, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await client.GetAsync($"http://{host}:{port}{path}", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return (int)response.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return 0;
        }
    }

    private async Task<string> LogAsync(string name, CancellationToken ct)
    {
        var logs = await _cli.RunAsync(["logs", "--tail", BuilderPrompts.MaxLogLines.ToString(System.Globalization.CultureInfo.InvariantCulture), name], ct: ct);
        return (logs.StdOut + logs.StdErr).Trim();
    }

    private async Task RemoveAsync(IReadOnlyList<string> containers, IReadOnlyList<string> volumes, CancellationToken ct)
    {
        if (containers.Count > 0)
        {
            await _cli.RunAsync(["rm", "-f", "-v", .. containers], ct: ct);
        }

        if (volumes.Count > 0)
        {
            await _cli.RunAsync(["volume", "rm", "-f", .. volumes], ct: ct);
        }
    }

    private static string Short(string text) => text.Length <= 400 ? text : text[..400] + " …";
}
