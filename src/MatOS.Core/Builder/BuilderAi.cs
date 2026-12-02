using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Builder;

/// <summary>One message of a chat with the AI.</summary>
public sealed record ChatMessage(string Role, string Content);

/// <summary>What the AI answered: the text, the tokens it used (when MatAi said), and why it stopped (<c>stop</c>, <c>length</c>, ...).</summary>
public sealed record ChatAnswer(string Text, int Tokens, string? FinishReason);

/// <summary>
/// The App Builder's way to the AI (docs/ARCHITECTURE.md "The App Builder"): MatOS consumes <c>ai.openai</c> itself, as the consumer <see cref="Consumer"/>, from the
/// installed app that provides it (MatAi) — the same binding every app gets (<c>PUT /api/bindings/ai.openai/matos-builder</c>, <c>managedBy: matos</c>), whose values
/// (<c>MATAI_URL</c>, <c>MATAI_KEY</c>, <c>MATAI_MODEL</c>) MatOS keeps protected in <c>system.json</c>. MatOS never speaks to a provider of a model itself.
/// The answers are streamed (MatAi limits a call that is not streamed to its wait per provider, and a version takes minutes).
/// </summary>
public sealed class BuilderAi
{
    /// <summary>The id MatOS's builder has at MatAi (a client there, which its routing policies can name).</summary>
    public const string Consumer = "matos-builder";

    public const string SecretKey = "ai.openai";

    /// <summary>The tag of the requests (<c>X-MatAi-Tags</c>), for MatAi's routing policies.</summary>
    public const string Tag = "app-builder";

    /// <summary>The longest answer asked for (MatAi lowers it to what the model allows; without it some providers stop at 4096).</summary>
    public const int MaxTokens = 32000;

    /// <summary>The named HTTP client (no timeout of its own: a call ends by its cancellation).</summary>
    public const string HttpClientName = "builder-ai";

    /// <summary>How long one answer may take in all, and how long the stream may be silent.</summary>
    public static readonly TimeSpan MaxAnswer = TimeSpan.FromMinutes(20);

    public static readonly TimeSpan MaxSilence = TimeSpan.FromMinutes(3);

    private readonly MatOSDbContext _db;
    private readonly PlatformClient _platform;
    private readonly AppManifests _manifests;
    private readonly AppAddresses _addresses;
    private readonly SystemConfigService _config;
    private readonly DockerService _docker;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<BuilderAi> _logger;

    public BuilderAi(MatOSDbContext db, PlatformClient platform, AppManifests manifests, AppAddresses addresses, SystemConfigService config, DockerService docker, IHttpClientFactory http,
        ILogger<BuilderAi> logger)
    {
        _logger = logger;
        _db = db;
        _platform = platform;
        _manifests = manifests;
        _addresses = addresses;
        _config = config;
        _docker = docker;
        _http = http;
    }

    /// <summary>The installed app that provides <c>ai.openai</c> (the first by its order), or null: the builder then asks for MatAi.</summary>
    public async Task<InstalledApp?> ProviderAsync(CancellationToken ct)
    {
        var apps = await _db.InstalledApps.AsNoTracking().Where(a => a.Lifecycle == AppLifecycle.Installed).OrderBy(a => a.SortOrder).ThenBy(a => a.Id).ToListAsync(ct);
        foreach (var app in apps.Where(_manifests.Describes))
        {
            var definition = _manifests.LastKnown(app) ?? await _manifests.GetAsync(app, fresh: false, ct);
            if (definition?.Provides?.Any(p => p.Capability == Capabilities.AiOpenAi && p.Version >= 1) == true)
            {
                return app;
            }
        }

        return null;
    }

    /// <summary>
    /// The values of the binding, asked for when MatOS has none (or <paramref name="renew"/>: a new key, after MatAi refused the kept one). Throws with what to do when
    /// no app provides <c>ai.openai</c> or it refused.
    /// </summary>
    public async Task<AiSettings> ConnectAsync(Action<string> log, bool renew, CancellationToken ct)
    {
        var provider = await ProviderAsync(ct)
            ?? throw new InvalidOperationException("The App Builder writes with the AI of MatAi, and no installed app provides it (ai.openai). Install MatAi (Settings, Engines), give it a model, then try again.");

        var stored = renew ? new Dictionary<string, string>() : await StoredAsync(ct);
        if (!renew && AiSettings.Of(stored) is { } kept && stored.GetValueOrDefault(ProviderKey) == provider.Slug)
        {
            return kept;
        }

        var answer = await _platform.BindAsync(provider, Capabilities.AiOpenAi, Consumer, await BodyAsync(provider, renew, ct), ct);
        var variables = answer.Ok ? BindingBroker.Merge(answer.Variables, stored) : null;
        if (answer.Ok && variables is null)
        {
            // MatAi keeps a key MatOS does not have (any more): a new one.
            answer = await _platform.BindAsync(provider, Capabilities.AiOpenAi, Consumer, await BodyAsync(provider, true, ct), ct);
            variables = answer.Ok ? BindingBroker.Merge(answer.Variables, new Dictionary<string, string>()) : null;
        }

        if (!answer.Ok || variables is null || AiSettings.Of(variables) is not { } settings)
        {
            throw new InvalidOperationException($"{provider.Name} did not give the App Builder its AI (ai.openai): {answer.Error ?? "a value is missing"}.");
        }

        variables[ProviderKey] = provider.Slug;
        await _config.SetSecretAsync(SecretKey, JsonSerializer.Serialize(variables), ct);
        log($"The App Builder writes through {provider.Name} (model {settings.Model}).");
        return settings;
    }

    /// <summary>Forgets the binding (MatAi was removed): the next build asks again.</summary>
    public Task ForgetAsync(CancellationToken ct) => _config.SetSecretAsync(SecretKey, null, ct);

    /// <summary>
    /// One answer of the AI for <paramref name="messages"/>, streamed: <paramref name="onText"/> hears every piece of text as it comes (the page shows it live). The model
    /// is <paramref name="model"/> when the app chose one, else the binding's. A refused key (401) is renewed once.
    /// </summary>
    public async Task<ChatAnswer> ChatAsync(IReadOnlyList<ChatMessage> messages, Action<string> log, Action<string> onText, string? model, CancellationToken ct)
    {
        var settings = WithModel(await ConnectAsync(log, renew: false, ct), model);
        try
        {
            return await SendAsync(settings, messages, onText, ct);
        }
        catch (AiRefusedException ex) when (ex.Status == 401)
        {
            _logger.LogInformation(ex, "MatAi did not take the kept key of the App Builder: asking for a new one");
            log("MatAi did not take the kept key: asking for a new one.");
            settings = WithModel(await ConnectAsync(log, renew: true, ct), model);
            return await SendAsync(settings, messages, onText, ct);
        }
    }

    /// <summary>
    /// The models MatAi offers the App Builder (<c>GET /models</c> of the binding, OpenAI's list), for the choice per app; empty when MatAi is not there or does not
    /// list them. Never throws.
    /// </summary>
    public async Task<IReadOnlyList<string>> ModelsAsync(CancellationToken ct)
    {
        try
        {
            var settings = await ConnectAsync(_ => { }, renew: false, ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var request = new HttpRequestMessage(HttpMethod.Get, settings.Url.TrimEnd('/') + "/models");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Key);
            request.Headers.Add("X-MatAi-Tags", Tag);
            using var response = await _http.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return [settings.Model];
            }

            var models = ReadModels(await response.Content.ReadAsStringAsync(timeout.Token));
            return models.Contains(settings.Model) ? models : [settings.Model, .. models];
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException or JsonException)
        {
            _logger.LogDebug(ex, "MatAi did not list its models");
            return [];
        }
    }

    /// <summary>The ids of OpenAI's list of models (<c>{"data": [{"id": ...}]}</c>), sorted, at most 100.</summary>
    public static List<string> ReadModels(string body)
    {
        try
        {
            return JsonNode.Parse(body)?["data"] is JsonArray data
                ? data.OfType<JsonObject>().Select(m => m["id"]?.GetValue<string>()).OfType<string>().Where(id => id.Length is > 0 and <= 120)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(100).ToList()
                : [];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    private static AiSettings WithModel(AiSettings settings, string? model)
        => string.IsNullOrWhiteSpace(model) ? settings : settings with { Model = model.Trim() };

    private async Task<ChatAnswer> SendAsync(AiSettings settings, IReadOnlyList<ChatMessage> messages, Action<string> onText, CancellationToken ct)
    {
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(MaxAnswer);
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
        silence.CancelAfter(MaxSilence);

        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Url.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(RequestBody(settings.Model, messages), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Key);
        request.Headers.Add("X-MatAi-Tags", Tag);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        var client = _http.CreateClient(HttpClientName);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, silence.Token);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("MatAi could not be reached: " + ex.Message, ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("MatAi did not answer in time.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                throw new AiRefusedException((int)response.StatusCode, ErrorText((int)response.StatusCode, body));
            }

            var text = new StringBuilder();
            var tokens = 0;
            string? finish = null;
            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(silence.Token);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (await reader.ReadLineAsync(silence.Token) is { } line)
                {
                    silence.CancelAfter(MaxSilence);
                    var chunk = AiStream.Read(line);
                    if (chunk.Done)
                    {
                        break;
                    }

                    if (chunk.Error is { } error)
                    {
                        throw new InvalidOperationException("MatAi stopped the answer: " + error);
                    }

                    text.Append(chunk.Delta);
                    if (chunk.Delta.Length > 0)
                    {
                        onText(chunk.Delta);
                    }

                    tokens = chunk.Tokens ?? tokens;
                    finish = chunk.FinishReason ?? finish;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException(overall.IsCancellationRequested
                    ? $"The answer took longer than {MaxAnswer.TotalMinutes:0} minutes."
                    : $"MatAi was silent for {MaxSilence.TotalMinutes:0} minutes.");
            }

            return new ChatAnswer(text.ToString(), tokens, finish);
        }
    }

    /// <summary>The body of a request: the model of the binding, the messages, streamed with the usage at the end, a sober temperature and a long answer allowed.</summary>
    public static string RequestBody(string model, IReadOnlyList<ChatMessage> messages)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["temperature"] = 0.2,
            ["max_tokens"] = MaxTokens,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()),
        };
        return body.ToJsonString();
    }

    /// <summary>What an error of MatAi means, in words for the person (its body is OpenAI's <c>{"error": {"message", "code"}}</c>).</summary>
    public static string ErrorText(int status, string body)
    {
        string? message = null;
        string? code = null;
        try
        {
            if (JsonNode.Parse(body)?["error"] is JsonObject error)
            {
                message = error["message"]?.GetValue<string>();
                code = error["code"]?.GetValue<string>() ?? error["type"]?.GetValue<string>();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // Not JSON: the status says it.
        }

        var hint = code switch
        {
            "model_not_configured" => " Give the model a route in MatAi (Models), then try again.",
            "model_not_allowed" => " A routing policy of MatAi refuses the App Builder this model.",
            "insufficient_quota" or "rate_limit_exceeded" or "usage_limit_reached" => " The limit of MatAi or of its provider is reached: try again later.",
            _ => string.Empty,
        };
        return $"MatAi answered {status}{(message is { Length: > 0 } ? ": " + message.Trim() : string.Empty)}.{hint}";
    }

    private const string ProviderKey = "provider";

    private async Task<Dictionary<string, string>> StoredAsync(CancellationToken ct)
    {
        try
        {
            return await _config.GetSecretAsync(SecretKey, ct) is { } json
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>()
                : new Dictionary<string, string>();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "The kept connection of the App Builder to MatAi could not be read: it is made again");
            return new Dictionary<string, string>();
        }
    }

    private async Task<object> BodyAsync(InstalledApp provider, bool renew, CancellationToken ct)
    {
        var self = await _docker.GetSelfContainerNameAsync(ct);
        return new
        {
            version = 1,
            managedBy = Owner.Name,
            consumer = new
            {
                id = Consumer,
                name = "MatOS App Builder",
                internalUrl = string.IsNullOrEmpty(self) ? null : $"http://{self}:{ProxyPublisher.SelfPort()}",
            },
            provider = new { id = provider.Slug, name = provider.Name, url = await _addresses.PublicUrlAsync(provider, ct), internalUrl = _addresses.InternalUrl(provider) },
            @params = new Dictionary<string, string>(),
            renew,
        };
    }
}

/// <summary>The values of the binding as the builder uses them.</summary>
public sealed record AiSettings(string Url, string Key, string Model)
{
    public static AiSettings? Of(IReadOnlyDictionary<string, string> values)
    {
        var url = values.GetValueOrDefault("MATAI_URL");
        var key = values.GetValueOrDefault("MATAI_KEY");
        var model = values.GetValueOrDefault("MATAI_MODEL");
        return string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key) ? null : new AiSettings(url.Trim(), key.Trim(), string.IsNullOrWhiteSpace(model) ? "default" : model.Trim());
    }
}

/// <summary>MatAi answered with an error status.</summary>
public sealed class AiRefusedException(int status, string message) : InvalidOperationException(message)
{
    public int Status { get; } = status;
}

/// <summary>One line of a stream of chat completions (server-sent events), read.</summary>
public sealed record AiChunk(string Delta, int? Tokens, string? FinishReason, bool Done, string? Error);

/// <summary>Reads the lines of an OpenAI stream as MatAi sends it: <c>data: {json}</c>, <c>data: [DONE]</c>, an error event <c>data: {"error": ...}</c>.</summary>
public static class AiStream
{
    private static readonly AiChunk Nothing = new(string.Empty, null, null, false, null);

    public static AiChunk Read(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
        {
            return Nothing;
        }

        var data = line[5..].Trim();
        if (data == "[DONE]")
        {
            return Nothing with { Done = true };
        }

        try
        {
            if (JsonNode.Parse(data) is not JsonObject json)
            {
                return Nothing;
            }

            if (json["error"] is { } error)
            {
                return Nothing with { Error = error is JsonObject e ? e["message"]?.GetValue<string>() ?? e.ToJsonString() : error.ToString() };
            }

            var choice = json["choices"] is JsonArray { Count: > 0 } choices ? choices[0] as JsonObject : null;
            var delta = choice?["delta"]?["content"]?.GetValue<string>() ?? string.Empty;
            var finish = choice?["finish_reason"]?.GetValue<string>();
            var tokens = json["usage"]?["total_tokens"]?.GetValue<int>();
            return new AiChunk(delta, tokens, finish, false, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return Nothing;
        }
    }
}
