using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.System;

namespace VoiceWink.Services.Http;

/// <summary>What one address answered (NET-16).</summary>
internal enum ConnectionResult { Reachable, MayBeBlocked, NoAnswer, NotTested }

/// <summary>NET-16: Settings' Check connection. One bare request per address, only when the user asks for it.</summary>
public sealed class ConnectionCheck(IHttpClientFactory httpFactory, SettingsService settings, ApiKeyManager apiKeys)
{
    private const int MaxAtOnce = 4;

    private static ILogger Logger => Log.ForContext<ConnectionCheck>();

    internal IReadOnlyList<ConnectionTarget> Targets() => ConnectionTargets.For(settings, apiKeys.HasApiKey);

    /// <summary>Checks every address that is tested and reports each as it answers, on any thread.</summary>
    internal Task RunAsync(IEnumerable<ConnectionTarget> targets, Action<ConnectionTarget, ConnectionResult> report, CancellationToken ct)
        => Parallel.ForEachAsync(targets.Where(t => t.Tested),
            new ParallelOptions { MaxDegreeOfParallelism = MaxAtOnce, CancellationToken = ct },
            async (target, token) => report(target, await CheckAsync(target, token).ConfigureAwait(false)));

    internal static string Label(ConnectionResult? result) => result switch
    {
        null => "Checking…",
        ConnectionResult.Reachable => "Reachable",
        ConnectionResult.MayBeBlocked => "May be blocked",
        ConnectionResult.NoAnswer => "No answer",
        _ => "Backup, not tested",
    };

    /// <summary>The line above the list once every tested address has a result.</summary>
    internal static string Summary(IReadOnlyCollection<ConnectionResult> results)
        => results.Contains(ConnectionResult.MayBeBlocked) ? "A proxy or filter may be blocking VoiceWink. Send this list to your IT team."
            : results.Contains(ConnectionResult.NoAnswer) ? "Not every address answered."
            : "All tested addresses answered.";

    /// <summary>What the Copy button copies: addresses and results, nothing about the user or this PC.</summary>
    internal static string CopyText(IEnumerable<(ConnectionTarget Target, ConnectionResult Result)> rows)
        => string.Join(Environment.NewLine,
            rows.Select(r => $"{r.Target.Address}: {Label(r.Result)}").Prepend("Addresses VoiceWink connects to over HTTPS:"));

    private async Task<ConnectionResult> CheckAsync(ConnectionTarget target, CancellationToken ct)
    {
        try
        {
            using var client = httpFactory.CreateClient(VoiceWinkHttpClients.ConnectionCheck);
            // HEAD of the root: no key, no text, and no server of ours counts it as a visit.
            using var request = new HttpRequestMessage(HttpMethod.Head, $"https://{target.Address}/");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            return LeadsElsewhere(response, request.RequestUri!) ? ConnectionResult.MayBeBlocked : ConnectionResult.Reachable;
        }
        catch (NetworkFilterException)
        {
            return ConnectionResult.MayBeBlocked;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Logger.Information("Connection check: no answer from {Host} ({ErrorType})", target.Address, ex.GetType().Name);
            return ConnectionResult.NoAnswer;
        }
    }

    /// <summary>A filter often answers with a redirect to its own page, which this client does not follow.</summary>
    private static bool LeadsElsewhere(HttpResponseMessage response, Uri asked)
        => (int)response.StatusCode is >= 300 and < 400
           && response.Headers.Location is { IsAbsoluteUri: true } to
           && !to.Host.Equals(asked.Host, StringComparison.OrdinalIgnoreCase)
           && !NetworkFilterException.HasServiceEdgeMark(response);
}
