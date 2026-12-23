using VoiceWink.Helpers;
using SettingsService = VoiceWink.Services.System.SettingsService;

namespace VoiceWink.Services.Http;

/// <summary>PRV-7: the last stop before the socket, so no feature can send content past the Local only switch; read again on every retry attempt.</summary>
internal sealed class LocalOnlyHandler(SettingsService settings, bool allowThisPc) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => LocalOnlyMode.IsOn(settings) && !(allowThisPc && LocalOnlyMode.IsThisPc(request.RequestUri))
            ? Task.FromException<HttpResponseMessage>(new LocalOnlyException())
            : base.SendAsync(request, cancellationToken);
}
