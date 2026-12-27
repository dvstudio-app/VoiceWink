using Microsoft.Extensions.DependencyInjection;
using VoiceWink.Helpers;

namespace VoiceWink.Services.Http;

/// <summary>
/// Named-HttpClient registration table, extracted from <c>App.ConfigureServices</c>
/// so the per-client policy (Timeout / ConnectTimeout / handler pipeline) is
/// unit-pinnable (<c>VoiceWinkHttpClientsTests</c>). Policy summary:
/// <list type="bullet">
/// <item><c>ai</c> — 5 min Timeout, retried (small JSON bodies safe to resend),
/// connect-bounded, connect-timeouts translated below the retry handler so they are
/// retried like any other network error.</item>
/// <item><c>images</c> — 5 min Timeout (measured, 2026-09-16 — see the registration
/// comment), otherwise identical policy to <c>ai</c>.</item>
/// <item><c>transcription</c> — 5 min Timeout, NO retry handler (audio uploads are
/// consumed streams that cannot be replayed), connect-bounded + translated so a dead
/// network fails as an honest HttpRequestException instead of an OCE the transcribe
/// path would mislabel "cancelled by user". NET-1 did NOT change this pipeline: its
/// one automatic retry lives at the OPERATION level (<c>TranscriptionConnectRetry</c>),
/// where re-invoking <c>TranscribeAsync</c> yields a fresh stream by construction —
/// which is exactly what a handler-level retry cannot do.</item>
/// <item><c>local-ai</c> (LAI-1) — the user's own AI server: 2 min Timeout, NO retry
/// handler, connect-bounded + translated, no proxy, no redirects. Its one retry — once, on an
/// HTTP 5xx — lives in <c>LocalServerClient.EnhanceAsync</c>, not in this pipeline.</item>
/// <item><c>downloads</c> — 10 min Timeout, no retry: ModelDownloadManager owns its
/// bounded-retry + HTTP-Range-resume + stall machinery.</item>
/// <item><c>licensing</c> — 30 s Timeout, retry handler attached but disabled
/// per-request by LicenseService (the user-facing error must reflect the LATEST
/// server state — do not re-enable, see CLAUDE.md); connect-bounded + translated,
/// no redirects (LIC-34).</item>
/// <item><c>connection-check</c> (NET-16) — 10 s Timeout, no retry, no redirects, no cookies: one bare HEAD per address.</item>
/// </list>
/// <c>ai</c>, <c>images</c>, <c>transcription</c>, <c>downloads</c> and <c>connection-check</c> also carry <see cref="NetworkFilterHandler"/> (NET-16).
/// </summary>
internal static class VoiceWinkHttpClients
{
    /// <summary>
    /// Connection-establishment budget (DNS + TCP + TLS) for provider-facing clients
    /// (ENH-3). A connect that cannot finish in 10 s means the network is down or
    /// flapping — the 2026-07-07 incident spent 11–70 s per attempt in this phase.
    /// Response streaming is unaffected, so long LLM/image responses keep their
    /// full Timeout budget.
    /// </summary>
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>LAI-1: the named client for a user-run AI server (see its registration).</summary>
    internal const string LocalAi = "local-ai";

    /// <summary>LAI-2: the named client for the bundled llama-server (see its registration).</summary>
    internal const string LlamaLocal = "llama-local";

    /// <summary>NET-16: the named client of Settings' Check connection (see its registration).</summary>
    internal const string ConnectionCheck = "connection-check";

    /// <summary>PRV-7: innermost on every client that carries content; GetRequiredService so a container without settings cannot build one.</summary>
    private static LocalOnlyHandler LocalOnly(IServiceProvider sp, bool allowThisPc)
        => new(sp.GetRequiredService<Services.System.SettingsService>(), allowThisPc);

    /// <summary>NET-15: a proxy that asks for the Windows login gets it, on every client that uses the default proxy.</summary>
    internal static void AnswerProxyWithWindowsLogin(Action<string> log)
    {
        try
        {
            // Only when unset: HTTP_PROXY can carry its own user name and password.
            HttpClient.DefaultProxy.Credentials ??= global::System.Net.CredentialCache.DefaultCredentials;
        }
        catch (Exception ex)
        {
            // Reading the Windows proxy settings can throw, and this runs before the app can show an error.
            log($"proxy login not set: {ex.GetType().Name}");
        }
    }

    internal static void Register(IServiceCollection services)
    {
        services.AddTransient<RetryingHandler>();
        services.AddTransient<ConnectTimeoutTranslatingHandler>();
        services.AddTransient<NetworkFilterHandler>();

        services.AddHttpClient("ai", c =>
            {
                c.Timeout = TimeSpan.FromMinutes(5);
                c.MaxResponseContentBufferSize = HttpResponseExtensions.MaxTextResponseBytes;
            })
            .AddHttpMessageHandler<RetryingHandler>()
            .AddHttpMessageHandler<ConnectTimeoutTranslatingHandler>()
            .AddHttpMessageHandler<NetworkFilterHandler>()
            .AddHttpMessageHandler(sp => LocalOnly(sp, allowThisPc: false))
            .UseSocketsHttpHandler((h, _) => h.ConnectTimeout = ConnectTimeout);
        // 5 min, cut from 10 on 2026-09-16 and set by MEASUREMENT plus the retry arithmetic
        // below — not by headroom guessing, and not by the observed maximum alone.
        //
        // MEASUREMENT. Over a 14-day local corpus (196 COMPLETED image jobs, 17 models,
        // 4 providers) the slowest successful job was 189 s and p99 was 183 s; nothing completed
        // past 190 s, including the case the 2026-07-13 raise to 10 min was made for (OpenAI
        // high-quality gpt-image topped out at 155 s). What the 600 s wall actually bought was
        // dead waiting: 25 timeouts all at exactly 600 s, plus 6 jobs the owner cancelled by hand
        // at a median of 357 s. The models that hang (riverflow / seedream via OpenRouter) DO
        // complete when they work, inside that same ~190 s — they hang or they finish, so no
        // budget between 4 and 10 min rescues one.
        //
        // ARITHMETIC, and it is why this is 300 s and not the 240 s a first pass chose.
        // HttpClient.Timeout is a WHOLE-OPERATION budget: RetryingHandler's attempts and its
        // sleeps run inside it. With MaxAttempts = 4, at most THREE attempts fail before the one
        // that generates, so the fixed-schedule worst case is 3 x 10 s ConnectTimeout + (1+3+6) s
        // = 40 s of overhead BEFORE that attempt, plus its own connect (<= 10 s) = 50 s of connect
        // and sleep across all four. Against the slowest observed generation that is 239 s, and
        // slightly conservative at that: the 189 s corpus figure is measured end to end, so it
        // already contains the final attempt's connect. At 240 s that is ONE SECOND of margin; at
        // 300 s it is ~61 s. Redo this sum before moving this value, MaxAttempts, BackoffSchedule
        // or ConnectTimeout — the same warning http-policy.md carries for the ai client's 60 s
        // enhancement deadline. (Both diff reviewers independently corrected the first wording,
        // which read as though all four attempts burn a connect ahead of the generating one.)
        //
        // STATED RESIDUAL: ComputeDelay PREFERS a Retry-After header, clamped at MaxDelay = 60 s,
        // so three such sleeps could burn 180 s of this budget and leave a slow generation unable
        // to finish. Not observed — all 39 retries in the corpus (12 of them on 429) took a
        // fixed-schedule delay, none honoured a Retry-After — and no budget under ~6.5 min
        // survives that chain, so it is recorded rather than designed around.
        //
        // The user-facing timeout message derives from this value
        // (SendWithImageTimeoutTranslationAsync), so it follows with no copy change.
        services.AddHttpClient("images", c => c.Timeout = TimeSpan.FromMinutes(5))
            .AddHttpMessageHandler<RetryingHandler>()
            .AddHttpMessageHandler<ConnectTimeoutTranslatingHandler>()
            .AddHttpMessageHandler<NetworkFilterHandler>()
            .AddHttpMessageHandler(sp => LocalOnly(sp, allowThisPc: false))
            .UseSocketsHttpHandler((h, _) => h.ConnectTimeout = ConnectTimeout);
        services.AddHttpClient("transcription", c =>
            {
                c.Timeout = TimeSpan.FromMinutes(5);
                c.MaxResponseContentBufferSize = HttpResponseExtensions.MaxTextResponseBytes;
            })
            .AddHttpMessageHandler<ConnectTimeoutTranslatingHandler>()
            .AddHttpMessageHandler<NetworkFilterHandler>()
            .AddHttpMessageHandler(sp => LocalOnly(sp, allowThisPc: false))
            .UseSocketsHttpHandler((h, _) => h.ConnectTimeout = ConnectTimeout);
        // TRN-29: the resident parakeet-server on loopback. NEITHER handler, on purpose: no
        // RetryingHandler (a local failure is a PROCESS event, never a network blip), and no
        // ConnectTimeoutTranslatingHandler — without the translator no ConnectTimeoutException
        // exists on this path, so TranscriptionConnectRetry (which callers wrap around every
        // transcription) structurally cannot retry it. No proxy and no redirects: localhost
        // must never route through an egress proxy or follow a redirect off the loopback.
        services.AddHttpClient("parakeet-local", c => c.Timeout = TimeSpan.FromMinutes(5))
            .UseSocketsHttpHandler((h, _) => { h.UseProxy = false; h.AllowAutoRedirect = false; });
        // LAI-2: the bundled llama-server on loopback - the parakeet-local row's reasoning,
        // unchanged: no retry (a local failure is a process event), no translator, no proxy, no
        // redirects. Callers bound each request themselves (health probe, self-test).
        services.AddHttpClient(LlamaLocal, c => c.Timeout = TimeSpan.FromMinutes(5))
            .UseSocketsHttpHandler((h, _) => { h.UseProxy = false; h.AllowAutoRedirect = false; });
        // LAI-1: the user's own AI server (Ollama, LM Studio, any OpenAI-compatible endpoint).
        // NO RetryingHandler: a slow local completion is a model at work, not a flaky WAN call,
        // and a replay would queue a second generation behind the first on a one-slot server.
        // The translator stays so a dead remote host fails as an HttpRequestException rather than
        // an OCE the enhancement path would read as "cancelled". No proxy and no redirects: text
        // meant for 127.0.0.1 must never route through an egress proxy or be redirected off the
        // machine. The Local server enhancement deadline (110 s, LAI-8) bounds a dictation and must
        // stay below this Timeout; this Timeout bounds the model-list fetch and the preload.
        services.AddHttpClient(LocalAi, c =>
            {
                c.Timeout = TimeSpan.FromMinutes(2);
                c.MaxResponseContentBufferSize = HttpResponseExtensions.MaxTextResponseBytes;
            })
            .AddHttpMessageHandler<ConnectTimeoutTranslatingHandler>()
            .AddHttpMessageHandler(sp => LocalOnly(sp, allowThisPc: true))
            .UseSocketsHttpHandler((h, _) =>
            {
                h.ConnectTimeout = ConnectTimeout;
                h.UseProxy = false;
                h.AllowAutoRedirect = false;
            });
        services.AddHttpClient("downloads", c => c.Timeout = TimeSpan.FromMinutes(10))
            .AddHttpMessageHandler<NetworkFilterHandler>();
        // LIC-34: a connect timeout means this connection carried nothing; no redirects, so it is never a hop after a POST that arrived.
        services.AddHttpClient("licensing", c => c.Timeout = TimeSpan.FromSeconds(30))
            .AddHttpMessageHandler<RetryingHandler>()
            .AddHttpMessageHandler<ConnectTimeoutTranslatingHandler>()
            .UseSocketsHttpHandler((h, _) =>
            {
                h.ConnectTimeout = ConnectTimeout;
                h.AllowAutoRedirect = false;
            });
        // NET-16: the default proxy on purpose, the way the real requests go; the install reports' no-redirect, no-cookie policy.
        services.AddHttpClient(ConnectionCheck, c => c.Timeout = ConnectTimeout)
            .AddHttpMessageHandler<NetworkFilterHandler>()
            .UseSocketsHttpHandler((h, _) => ConfigureInstallReportHandler(h, ConnectTimeout));
        // dvstudio-metrics #85: the one-time first-check report (Privacy §4.5). One GET to
        // updates.voicewink.app whose ANY response ends it. No retry handler — InstallSourceReporter
        // owns the three-attempt budget and counts each attempt before sending, so a handler replay
        // would be an uncounted duplicate report. Socket policy: ConfigureInstallReportHandler.
        services.AddHttpClient(Services.Updates.InstallSourceReporter.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
            .UseSocketsHttpHandler((h, _) => ConfigureInstallReportHandler(h, ConnectTimeout));
    }

    /// <summary>
    /// The socket policy of the install reports (Privacy §4): the first-check report's named client
    /// above and the installation report the app sends after the privacy policy is accepted
    /// (<c>WebsiteInstallReport</c>, A42 D1 and A45), which reuses it — one source, so they cannot drift. No redirects: a 3xx
    /// must never carry the request (and the user's IP) to another host. No cookies: nothing may make
    /// a report linkable. Connect-bounded by <paramref name="connectTimeout"/>.
    /// </summary>
    internal static SocketsHttpHandler ConfigureInstallReportHandler(SocketsHttpHandler handler, TimeSpan connectTimeout)
    {
        handler.ConnectTimeout = connectTimeout;
        handler.AllowAutoRedirect = false;
        handler.UseCookies = false;
        return handler;
    }
}
