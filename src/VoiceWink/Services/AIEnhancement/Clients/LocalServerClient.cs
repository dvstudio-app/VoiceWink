using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.AIEnhancement.Providers;

namespace VoiceWink.Services.AIEnhancement.Clients;

/// <summary>
/// LAI-1: talks to a user-run AI server — Ollama through its native API, anything else through the
/// OpenAI-compatible surface (<see cref="LocalServerApi"/> says why the two differ).
/// </summary>
internal sealed class LocalServerClient
{
    private static ILogger Logger => Log.ForContext<LocalServerClient>();

    /// <summary>
    /// The context window asked of Ollama. Its default (4096 on current releases, 2048 on older
    /// ones) truncates the prompt FROM THE FRONT once the ~1,000-token system envelope plus the
    /// dictation exceed it, so the cleanup rules are what gets cut. 8192 holds the envelope and
    /// ~4,000 words of dictation with room for the answer — the same figure the plan picks for the
    /// bundled engine (LAI-4).
    /// </summary>
    internal const int OllamaContextTokens = 8192;

    /// <summary>
    /// LAI-8: how long Ollama keeps the model loaded after a request. Its default is 5 minutes,
    /// after which the next dictation pays the whole model load (21 s on an Intel Arc 140V,
    /// owner UAT 233). Sent on every request rather than asked of the user as an environment
    /// variable; a request value overrides OLLAMA_KEEP_ALIVE.
    /// </summary>
    internal const string OllamaKeepAlive = "30m";

    private readonly HttpClient _http;
    private readonly AIProviderConfig _config;

    public LocalServerClient(HttpClient http, AIProviderConfig config)
    {
        _http = http;
        _config = config;
    }

    /// <summary>
    /// One automatic retry on a server error (HTTP 5xx). The incident (2026-09-29): a graphics
    /// driver update mid-session killed Ollama's model process, the next dictation got HTTP 500
    /// ("connection forcibly closed"), and Ollama starts a fresh model process on the next request.
    /// Safe to repeat because the server is the user's own — nothing is billed. Once only, inside the
    /// caller's deadline; a refused connection, a 4xx and a malformed reply are not retried.
    /// </summary>
    public async Task<string> EnhanceAsync(string systemPrompt, string userText, CancellationToken ct)
    {
        try
        {
            return await EnhanceOnceAsync(systemPrompt, userText, ct).ConfigureAwait(false);
        }
        // Caught UNCONDITIONALLY, cancellation checked inside: a stop-to-skip or supersede that lands
        // with the 5xx must surface as the cancellation it is, never as an enhancement failure.
        catch (ProviderApiException ex) when ((int?)ex.StatusCode is >= 500 and <= 599)
        {
            ct.ThrowIfCancellationRequested();
            Logger.Warning("Local server answered HTTP {Status} - retrying once", (int)ex.StatusCode!);
        }
        ct.ThrowIfCancellationRequested();
        return await EnhanceOnceAsync(systemPrompt, userText, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// LAI-15: both protocols stream, so a stuck model fails within its stall window
    /// (<see cref="LocalReplyStream"/>). The status arrives before any of the body, so the retry above
    /// still means "nothing was received": a stall (<see cref="LocalReplyStalledException"/>) or a
    /// connection lost mid-reply is never retried.
    /// </summary>
    private async Task<string> EnhanceOnceAsync(string systemPrompt, string userText, CancellationToken ct)
    {
        await EnsureStaysOnThisPcAsync(ct).ConfigureAwait(false);
        return await (_config.LocalApi == LocalServerApi.Ollama
            ? OllamaChatAsync(systemPrompt, userText, ct)
            // The OpenAI-compatible body is the generic one OpenAICompatibleClient already builds
            // for every non-OpenAI provider, streamed; only the HttpClient differs.
            : OpenAICompatibleClient.StreamLocalChatAsync(_http, _config, systemPrompt, userText,
                (why, body) => MalformedStream(LocalServerApi.OpenAICompatible, why, body),
                StreamReportedError, ct)).ConfigureAwait(false);
    }

    /// <summary>PRV-7: while Local only is on, asks Ollama whether it forwards this model to another computer; a renamed cloud model shows only there.</summary>
    // shortcut: another server on this PC that relays to a cloud (LiteLLM) cannot be detected, upgrade when such servers report it
    private async Task EnsureStaysOnThisPcAsync(CancellationToken ct)
    {
        if (_config.LocalOnly?.Invoke() != true)
            return;
        if (LocalOnlyMode.IsForwardedName(_config.ModelName))
            throw new LocalOnlyException();

        var isOllama = _config.LocalApi == LocalServerApi.Ollama;
        var baseUrl = _config.GetBaseUrl().TrimEnd('/');
        // Ollama also serves the OpenAI-compatible API, with /api beside /v1.
        var root = !isOllama && baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? baseUrl[..^3] : baseUrl;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{root}/api/show");
        AddAuthorization(request, _config);
        request.Content = new StringContent(JsonSerializer.Serialize(new { model = _config.ModelName }), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        // Another server has no such page; any other failure leaves the question open, so nothing is sent.
        if (!isOllama && response.StatusCode is global::System.Net.HttpStatusCode.NotFound
                or global::System.Net.HttpStatusCode.MethodNotAllowed or global::System.Net.HttpStatusCode.NotImplemented)
            return;
        await response.EnsureSuccessOrLogAndThrowAsync("Local server model details", Logger, ct).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringLimitedAsync(ct).ConfigureAwait(false);
        if (ForwardsElsewhere(json) ?? isOllama)
            throw new LocalOnlyException();
    }

    /// <summary>True when an <c>/api/show</c> reply names another host or model behind this one; null when it is not that reply.</summary>
    internal static bool? ForwardsElsewhere(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            return Names("remote_host") || Names("remote_model");

            bool Names(string field) => doc.RootElement.TryGetProperty(field, out var value)
                && value.ValueKind != JsonValueKind.Null
                && !(value.ValueKind == JsonValueKind.String && value.GetString() is "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The Ollama <c>/api/chat</c> request body. <c>think:false</c> turns reasoning off on a
    /// thinking model (Ollama only REQUIRES the thinking capability when think is true, so a
    /// non-thinking model accepts it); <c>num_predict</c> is the output cap. The dictation's chat
    /// streams (LAI-15, one JSON object per line); <c>stream:false</c> returns one JSON object.
    /// </summary>
    internal static string BuildOllamaChatBody(AIProviderConfig config, string systemPrompt, string userText, bool stream = false)
    {
        var json = JsonSerializer.Serialize(new
        {
            model = config.ModelName,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userText }
            },
            stream,
            think = false,
            keep_alive = OllamaKeepAlive,
            options = new
            {
                temperature = config.Temperature,
                num_ctx = OllamaContextTokens,
                num_predict = config.MaxTokens
            }
        });
        if (!config.RefuseIfTooLong)
            return json;
        // TRN-115: an error instead of a prompt cut at the front; an Ollama that does not know these is caught by ThrowIfOverContext.
        var body = global::System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        body["truncate"] = false;
        body["shift"] = false;
        return body.ToJsonString();
    }

    /// <summary>TRN-115: a prompt and reply that filled the context were cut to fit it.</summary>
    // shortcut: Ollama only, another local server that cuts a long prompt silently is not noticed, upgrade when such servers report it
    private static void ThrowIfOverContext(OllamaReplyStats stats, bool refuseIfTooLong)
    {
        if (refuseIfTooLong && stats.PromptTokens + (stats.EvalTokens ?? 0) >= OllamaContextTokens)
            throw new InvalidOperationException(LocalEngine.OnThisPcEngine.TooLongMessage);
    }

    private async Task<string> OllamaChatAsync(string systemPrompt, string userText, CancellationToken ct)
    {
        var endpoint = $"{_config.GetBaseUrl().TrimEnd('/')}/api/chat";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        AddAuthorization(request, _config);
        request.Content = new StringContent(BuildOllamaChatBody(_config, systemPrompt, userText, stream: true), Encoding.UTF8, "application/json");

        var result = await LocalReplyStream.SendAsync(
            _http, request, LocalStreamFraming.Ndjson, _config.ReplyWindows, systemPrompt.Length + userText.Length, _config.ReplyProgress,
            (response, token) => response.EnsureSuccessOrLogAndThrowAsync("Local server", Logger, token),
            (why, body) => MalformedStream(LocalServerApi.Ollama, why, body),
            StreamReportedError, ct).ConfigureAwait(false);
        return result.WholeBody is { } json
            ? ParseOllamaChat(json, _config.ModelName, _config.RefuseIfTooLong)
            : ResolveStreamedOllama(result.Streamed!, _config.ModelName, _config.RefuseIfTooLong);
    }

    /// <summary>
    /// LAI-15: an assembled Ollama stream → today's outcomes. LAI-14's accounting comes from the final
    /// <c>done:true</c> object (where Ollama puts its durations), with the thinking length summed over
    /// every chunk, and is logged BEFORE the length refusal, as the one-object path does.
    /// </summary>
    internal static string ResolveStreamedOllama(LocalStreamedReply reply, string model, bool refuseIfTooLong = false)
    {
        var stats = reply.FinalObject is { } final
            ? OllamaReplyStats.Read(final, reply.ThinkingRawChars > 0 ? reply.ThinkingRawChars : null)
            : default;
        LogReplyStats(model, stats);
        ThrowIfOverContext(stats, refuseIfTooLong);
        if (reply.FinishReason == "length")
        {
            Logger.Warning("Enhancement output truncated at num_predict (done_reason=length, model={Model})", model);
            throw new InvalidOperationException(OpenAICompatibleClient.TruncatedReason);
        }
        // A stream that ends without any message.content is not a chat reply — the one-object path's
        // wrong-server outcome, never an empty reply that pastes the raw text silently (diff r1, both seats).
        if (!reply.ContentSeen)
            throw NotThisKindOfServer(LocalServerApi.Ollama, "message", "(streamed)");
        return reply.Content;
    }

    /// <summary>A stream that is not the reply we expect: the user's configuration, so Warning, with
    /// the same message as a malformed one-object reply.</summary>
    private static InvalidOperationException MalformedStream(LocalServerApi api, string why, string body)
    {
        Logger.Warning("Local server stream {Why}; Body={Body}", why, body.TruncateForLog());
        return new InvalidOperationException(NoServerMessage(api));
    }

    /// <summary>The server reported an error inside the stream. Its text goes to the local log only,
    /// under the redacted <c>{Body}</c> name.</summary>
    private static InvalidOperationException StreamReportedError(string body)
    {
        Logger.Warning("Local server reported an error during the reply; Body={Body}", body.TruncateForLog());
        return new InvalidOperationException(LocalReplyStream.StreamErrorReason);
    }

    /// <summary>
    /// Reads an Ollama <c>/api/chat</c> reply. A cleanup cut off at <c>num_predict</c>
    /// (<c>done_reason:"length"</c>) is REFUSED with the shared ENH-27 reason, like every other
    /// provider, so the raw transcript pastes instead of a sentence that stops mid-word — decided
    /// OUTSIDE the guard, because inside it that throw would read as contract drift.
    /// </summary>
    internal static string ParseOllamaChat(string json, string model, bool refuseIfTooLong = false)
    {
        // Warning, never Error, for every malformed reply, and deliberately NOT through
        // ProviderResponseGuard (which logs Error so contract drift reaches Sentry): a user-run
        // server answering in the wrong shape — an address aimed at a different server, a web
        // page — is the user's configuration, and would otherwise file a Sentry event per dictation.
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw NotThisKindOfServer(LocalServerApi.Ollama, "message", json);
        }

        using var _ = doc;
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object)
        {
            // LAI-14: where the time went - counts and durations only, never the reply's text.
            // Before the length refusal, so a reply that ran out of tokens (thinking that leaked
            // through think:false would) is accounted for too.
            var stats = OllamaReplyStats.Read(root);
            LogReplyStats(model, stats);
            ThrowIfOverContext(stats, refuseIfTooLong);
        }
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("done_reason", out var doneReason)
            && doneReason.ValueKind == JsonValueKind.String
            && doneReason.GetString() == "length")
        {
            Logger.Warning("Enhancement output truncated at num_predict (done_reason=length, model={Model})", model);
            throw new InvalidOperationException(OpenAICompatibleClient.TruncatedReason);
        }

        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("message", out var message)
            && message.ValueKind == JsonValueKind.Object
            && message.TryGetProperty("content", out var content)
            && content.ValueKind is JsonValueKind.String or JsonValueKind.Null)
            return content.GetString() ?? "";
        throw NotThisKindOfServer(LocalServerApi.Ollama, "message", json);
    }

    /// <summary>
    /// LAI-14: Ollama's own accounting of one <c>/api/chat</c> reply — tokens generated and the time
    /// spent generating, reading the prompt and loading the model (Ollama reports nanoseconds; these
    /// are milliseconds), plus how much thinking text came back despite <c>think:false</c>. Exists
    /// because a slow reply (18 s for a paragraph on an RTX 3080, Codex UAT 235.1) could be a large
    /// output, a slow prompt read, a reload or thinking, and nothing logged could tell them apart.
    /// Every field is null when absent or of the wrong kind — diagnostics never fail a good reply.
    /// </summary>
    internal readonly record struct OllamaReplyStats(
        long? EvalTokens, long? EvalMs, long? PromptTokens, long? PromptMs, long? LoadMs, int? ThinkingChars)
    {
        /// <summary><paramref name="thinkingChars"/>: a streamed reply's thinking, summed over its
        /// chunks (LAI-15) — the final object carries only its own.</summary>
        internal static OllamaReplyStats Read(JsonElement root, int? thinkingChars = null)
        {
            if (root.ValueKind != JsonValueKind.Object)
                return default;
            int? thinking = thinkingChars ?? (root.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.Object
                && message.TryGetProperty("thinking", out var t)
                && t.ValueKind == JsonValueKind.String
                // The raw (escaped) length: GetString() throws on a lone surrogate escape, and a
                // diagnostic must never fail a good reply. Includes the two quotes; close enough.
                ? t.GetRawText().Length
                : null);
            return new OllamaReplyStats(
                Number(root, "eval_count"),
                Millis(root, "eval_duration"),
                Number(root, "prompt_eval_count"),
                Millis(root, "prompt_eval_duration"),
                Millis(root, "load_duration"),
                thinking);
        }

        private static long? Number(JsonElement root, string name)
            => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

        private static long? Millis(JsonElement root, string name)
            => Number(root, name) is { } ns ? ns / 1_000_000 : null;
    }

    /// <summary>LAI-14's one line per reply: counts and durations only, never the reply's text.</summary>
    private static void LogReplyStats(string model, OllamaReplyStats stats)
        => Logger.Information(
            "Local server reply ({Model}): {EvalTokens} tokens in {EvalMs} ms, prompt {PromptTokens} tokens in {PromptMs} ms, load {LoadMs} ms, thinking {ThinkingChars} raw chars",
            model, stats.EvalTokens, stats.EvalMs, stats.PromptTokens, stats.PromptMs, stats.LoadMs, stats.ThinkingChars);

    /// <summary>
    /// LAI-8: an Ollama load-only request — <c>/api/generate</c> with no prompt loads the model and
    /// returns. <c>num_ctx</c> MUST equal the chat request's: Ollama reloads a model whose context
    /// changes, so a mismatched preload would make the dictation's own request load it again.
    /// </summary>
    internal static string BuildOllamaLoadBody(AIProviderConfig config)
        => JsonSerializer.Serialize(new
        {
            model = config.ModelName,
            stream = false,
            keep_alive = OllamaKeepAlive,
            options = new { num_ctx = OllamaContextTokens }
        });

    /// <summary>
    /// LAI-8: loads the model while the user is still speaking, then reads <c>/api/ps</c> to learn
    /// whether it runs on the processor. Returns that answer, or null when it cannot tell. Every
    /// failure is the caller's to swallow — a preload never affects the dictation it precedes.
    /// </summary>
    public async Task<bool?> PreloadOllamaModelAsync(CancellationToken ct)
    {
        await EnsureStaysOnThisPcAsync(ct).ConfigureAwait(false);
        var baseUrl = _config.GetBaseUrl().TrimEnd('/');
        using (var load = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/generate"))
        {
            AddAuthorization(load, _config);
            load.Content = new StringContent(BuildOllamaLoadBody(_config), Encoding.UTF8, "application/json");
            using var loaded = await _http.SendAsync(load, ct).ConfigureAwait(false);
            if (!loaded.IsSuccessStatusCode)
            {
                Logger.Debug("Local server preload refused: HTTP {Status}", (int)loaded.StatusCode);
                return null;
            }
        }

        using var ps = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/ps");
        AddAuthorization(ps, _config);
        using var running = await _http.SendAsync(ps, ct).ConfigureAwait(false);
        if (!running.IsSuccessStatusCode)
            return null;
        var json = await running.Content.ReadAsStringLimitedAsync(ct).ConfigureAwait(false);
        return ParseRunsOnCpu(json, _config.ModelName);
    }

    /// <summary>True when an Ollama server answers <c>/api/version</c> at the configured address.</summary>
    public async Task<bool> PingOllamaAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_config.GetBaseUrl().TrimEnd('/')}/api/version");
        AddAuthorization(request, _config);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Reads Ollama's <c>/api/ps</c>: true when the named model is loaded with nothing in video
    /// memory (<c>size_vram</c> 0), false when any of it is, null when the model is not listed or
    /// the reply has another shape. Matches <c>name</c> or <c>model</c>, case-insensitive.
    /// </summary>
    internal static bool? ParseRunsOnCpu(string json, string model)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("models", out var rows)
                || rows.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !NamesModel(row, model))
                    continue;
                if (!row.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number
                    || !row.TryGetProperty("size_vram", out var vram) || vram.ValueKind != JsonValueKind.Number)
                    return null;
                if (!size.TryGetInt64(out var total) || total <= 0 || !vram.TryGetInt64(out var inVram))
                    return null;
                return inVram == 0;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool NamesModel(JsonElement row, string model)
        => HasString(row, "name", model) || HasString(row, "model", model);

    private static bool HasString(JsonElement row, string property, string value)
        => row.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String
           && string.Equals(el.GetString(), value, StringComparison.OrdinalIgnoreCase);

    /// <summary>The server's model list: Ollama <c>/api/tags</c>, else <c>/models</c>.</summary>
    public async Task<ProviderModelList> FetchModelsAsync(bool unfiltered, CancellationToken ct)
    {
        var baseUrl = _config.GetBaseUrl().TrimEnd('/');
        var url = _config.LocalApi == LocalServerApi.Ollama ? $"{baseUrl}/api/tags" : $"{baseUrl}/models";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        AddAuthorization(request, _config);

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        await response.EnsureSuccessOrLogAndThrowAsync("Local server models", Logger, ct).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringLimitedAsync(ct).ConfigureAwait(false);
        var list = ParseModelList(json, _config.LocalApi, unfiltered);
        Logger.Information("Local server models ({Api}): total={Total} shown={Shown}",
            _config.LocalApi, list.RawCount, list.Models.Count);
        return list;
    }

    /// <summary>
    /// Parses a model list. Ollama: <c>models[].name</c>; OpenAI-compatible: <c>data[].id</c>.
    /// Hides embedding models unless <paramref name="unfiltered"/> (Show all models): they appear in
    /// both servers' lists and cannot answer a chat request. That is the ONLY rule — the cloud
    /// catalogs' display policy is not applied to a server the user chose to run. A malformed row
    /// is skipped rather than failing the list; <see cref="ProviderModelList.RawCount"/> is the
    /// array length before filtering.
    /// </summary>
    internal static ProviderModelList ParseModelList(string json, LocalServerApi api, bool unfiltered)
    {
        var (arrayName, idName) = api == LocalServerApi.Ollama ? ("models", "name") : ("data", "id");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw NotThisKindOfServer(api, arrayName, json);
        }

        using var _ = doc;
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty(arrayName, out var rows)
            || rows.ValueKind != JsonValueKind.Array)
            throw NotThisKindOfServer(api, arrayName, json);

        var models = new List<string>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object
                || !row.TryGetProperty(idName, out var idElement)
                || idElement.ValueKind != JsonValueKind.String)
                continue;
            var id = idElement.GetString();
            if (string.IsNullOrWhiteSpace(id))
                continue;
            if (!unfiltered && IsEmbeddingModel(id))
                continue;
            models.Add(id);
        }

        models.Sort(StringComparer.OrdinalIgnoreCase);
        return new ProviderModelList(models, rows.GetArrayLength(), Curated: true);
    }

    /// <summary>
    /// A reply that is not the expected model list almost always means the address points at a
    /// different server — an Ollama preset aimed at LM Studio's port, a web page — which is the
    /// user's configuration, not our contract drifting: Warning (no Sentry event), and a message
    /// that says what to check. The body goes only to the local log, under the redacted
    /// <c>{Body}</c> name.
    /// </summary>
    private static InvalidOperationException NotThisKindOfServer(LocalServerApi api, string arrayName, string json)
    {
        Logger.Warning("Local server reply has no '{Field}' of the expected shape; Body={Body}", arrayName, json.TruncateForLog());
        return new InvalidOperationException(NoServerMessage(api));
    }

    private static string NoServerMessage(LocalServerApi api)
        => api == LocalServerApi.Ollama
            ? "No Ollama server answered at this address"
            : "No OpenAI-compatible server answered at this address";

    /// <summary>
    /// "embed" anywhere in the id, case-insensitive: nomic-embed-text, mxbai-embed-large,
    /// text-embedding-nomic-embed-text-v1.5 (LM Studio); bge-m3 is a known miss. Display-only —
    /// Show all models still lists it, and a selected embedding model fails loudly with the
    /// server's own error rather than silently.
    /// </summary>
    internal static bool IsEmbeddingModel(string id) => id.Contains("embed", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A key is sent only when one is stored: LM Studio can require one, Ollama never does, and an
    /// empty "Bearer " header is a malformed credential some servers reject outright.
    /// </summary>
    internal static void AddAuthorization(HttpRequestMessage request, AIProviderConfig config)
    {
        if (!string.IsNullOrEmpty(config.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
    }
}
