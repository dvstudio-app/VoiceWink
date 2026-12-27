using System.Net.Sockets;

namespace VoiceWink.Services.Http;

/// <summary>NET-16: a proxy or web filter, not the user's connection, stopped a request to <see cref="Host"/>.</summary>
/// <remarks><c>StatusCode</c> stays null on purpose: a proxy's own 403 read as the provider's would refuse a good API key.</remarks>
internal sealed class NetworkFilterException : HttpRequestException
{
    private const int PillMaxCodeUnits = 55;

    /// <summary>For the pills with a 26-unit reason budget; worded like <c>ProviderApiException.UnreachableProviderMessage</c>.</summary>
    internal const string ShortMessage = "AI provider may be blocked";

    private NetworkFilterException(HttpRequestError error, string message, Exception? inner, string host, bool isPage)
        : base(error, message, inner)
    {
        Host = host;
        IsPage = isPage;
    }

    /// <summary>The blocked host name: never a path, query, port or user name.</summary>
    public string Host { get; }

    /// <summary>The filter answered in the host's place, so asking again gets the same answer.</summary>
    public bool IsPage { get; }

    /// <summary>One line for the recorder pill.</summary>
    public string PillMessage => Fit($"Network may block {Host}", "Network may block this address");

    /// <summary>The pill line when it was a speech model's download that failed.</summary>
    public string ModelDownloadPillMessage => Fit($"Model download may be blocked: {Host}", "Model download may be blocked by the network");

    /// <summary>The sentences a page shows.</summary>
    public string PageMessage => $"A proxy or filter may be blocking {Host}. Ask your IT team to allow it.";

    /// <summary>The failure as a filter's, or null when it proves nothing about one.</summary>
    internal static NetworkFilterException? FromFailure(HttpRequestException ex, Uri? uri)
    {
        var filtered = ex.HttpRequestError switch
        {
            // A proxy answers 5xx when it could not reach the host itself, which is not a block.
            HttpRequestError.ProxyTunnelError => ex.StatusCode is not { } status || (int)status < 500,
            // .NET reports only handshake failures this way: a refused certificate, a reset or an early close. A dropped network is neither.
            HttpRequestError.SecureConnectionError => SocketErrorOf(ex) is null or SocketError.ConnectionReset,
            _ => false,
        };
        return filtered && uri is not null
            ? new NetworkFilterException(ex.HttpRequestError, ex.Message, ex.InnerException, uri.Host, isPage: false)
            : null;
    }

    /// <summary>The answer as a filter's, or null when the service itself may have sent it. Reads the status and headers, never the page.</summary>
    internal static NetworkFilterException? FromResponse(HttpResponseMessage response, string? host)
    {
        var status = (int)response.StatusCode;
        var filtered = status is 407 or 511
            || (!HasServiceEdgeMark(response)
                && ((IsHtml(response) && status is (>= 200 and < 300) or 403)
                    // HttpClient does not follow https to http, so a block page there comes back as the redirect itself.
                    || (status is >= 300 and < 400 && response.Headers.Location is { IsAbsoluteUri: true, Scheme: "http" })));
        return filtered && !string.IsNullOrEmpty(host)
            ? new NetworkFilterException(HttpRequestError.Unknown,
                $"A proxy or filter answered instead of {host}: HTTP {status}", null, host, isPage: true)
            : null;
    }

    /// <summary>Cloudflare and CloudFront stamp these; several hosts the app uses answer with HTML of their own.</summary>
    internal static bool HasServiceEdgeMark(HttpResponseMessage response)
        => response.Headers.Contains("CF-RAY") || response.Headers.Contains("X-Amz-Cf-Id");

    private static bool IsHtml(HttpResponseMessage response)
        => response.Content.Headers.ContentType?.MediaType is { } type
           && (type.Equals("text/html", StringComparison.OrdinalIgnoreCase)
               || type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase));

    private static SocketError? SocketErrorOf(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is SocketException socket)
                return socket.SocketErrorCode;
        }
        return null;
    }

    private static string Fit(string text, string withoutHost) => text.Length <= PillMaxCodeUnits ? text : withoutHost;
}
