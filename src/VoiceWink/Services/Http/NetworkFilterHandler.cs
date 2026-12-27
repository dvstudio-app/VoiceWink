using Serilog;

namespace VoiceWink.Services.Http;

/// <summary>NET-16: turns a proxy's or web filter's refusal into <see cref="NetworkFilterException"/> before any caller reads its status.</summary>
internal sealed class NetworkFilterHandler : DelegatingHandler
{
    private static ILogger Logger => Log.ForContext<NetworkFilterHandler>();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Read first: a redirect to the filter's own page replaces RequestUri.
        var host = request.RequestUri?.Host;
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (NetworkFilterException.FromFailure(ex, request.RequestUri) is { } failure)
        {
            throw failure;
        }

        if (NetworkFilterException.FromResponse(response, host) is not { } page)
            return response;
        response.Dispose();
        Logger.Warning("{ErrorMessage}", page.Message);
        throw page;
    }
}
