using System.Net.Http.Headers;
using DailyWire.Api.Streaming.Configuration;

namespace DailyWire.Api.Streaming.Services;

public interface IDailyWireStreamApi
{
    public Task<HttpResponseMessage> GetMediaStream(string audioStreamUrl, CancellationToken cancellationToken);
    public Task<HttpResponseMessage> GetMediaStream(string audioStreamUrl, Action<HttpRequestHeaders>? configureHeaders, CancellationToken cancellationToken);

    // [REQUIREMENT] Hosting servers must support HTTP HEAD requests for media assets.
    // Docs: https://podcasters.apple.com/support/823-podcast-requirements
    public Task<HttpResponseMessage> SendMediaRequest(
        HttpMethod method,
        string mediaStreamUrl,
        Action<HttpRequestHeaders>? configureHeaders,
        CancellationToken cancellationToken);
}

public class DailyWireStreamApi(
    IHttpClientFactory httpClientFactory,
    DwStreamingConfiguration configuration
) : IDailyWireStreamApi
{
    public Task<HttpResponseMessage> GetMediaStream(string audioStreamUrl, CancellationToken cancellationToken) =>
        GetMediaStream(audioStreamUrl, null, cancellationToken);

    public Task<HttpResponseMessage> GetMediaStream(
        string audioStreamUrl,
        Action<HttpRequestHeaders>? configureHeaders,
        CancellationToken cancellationToken) =>
        SendMediaRequest(HttpMethod.Get, audioStreamUrl, configureHeaders, cancellationToken);

    public async Task<HttpResponseMessage> SendMediaRequest(
        HttpMethod method,
        string mediaStreamUrl,
        Action<HttpRequestHeaders>? configureHeaders,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(DwStreamingConstants.HttpClientStreamProxy);
        var requestUrl = mediaStreamUrl.Replace(configuration.BaseUrl, string.Empty);
        var request = new HttpRequestMessage(method, requestUrl);
        configureHeaders?.Invoke(request.Headers);

        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}