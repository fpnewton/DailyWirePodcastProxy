using System.Net;
using System.Net.Http.Headers;
using DailyWire.Api.Middleware.Enums;
using DailyWire.Api.Middleware.Services;
using DailyWire.Api.Streaming.Services;
using FastEndpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using PodcastProxy.Api.Extensions;

namespace PodcastProxy.Api.Endpoints.DailyWire;

public class GetPodcastEpisodeAudioStreamRequest
{
    public required string Slug { get; set; }
}

public class GetPodcastEpisodeAudioStreamEndpoint(
    IDailyWireMiddlewareApi dwApiService,
    IDailyWireStreamApi dwStreamService
) : Endpoint<GetPodcastEpisodeAudioStreamRequest>
{
    private static readonly HashSet<string> HopByHopHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection",
        "Keep-Alive",
        "Proxy-Authenticate",
        "Proxy-Authorization",
        "TE",
        "Trailers",
        "Transfer-Encoding",
        "Upgrade"
    };

    public override void Configure()
    {
        // [REQUIREMENT] Media endpoints must support HTTP HEAD requests in addition to GET and byte-range requests.
        // Include a ".m4a" route so enclosure URLs can specify the file extension per Apple Podcasts RSS guidelines.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        // Docs: https://podcasters.apple.com/support/829-validate-your-podcast
        Verbs(Http.GET, Http.HEAD);
        Routes(
            "daily-wire/podcasts/episodes/{Slug}/streams/audio",
            "daily-wire/podcasts/episodes/{Slug}/streams/audio.m4a"
        );
    }

    public override async Task HandleAsync(GetPodcastEpisodeAudioStreamRequest req, CancellationToken ct)
    {
        var episode = await dwApiService.GetEpisode(req.Slug, ct);

        if (!episode.IsSuccess)
        {
            await this.SendResult(episode, ct);
            return;
        }

        if (episode.Value.Status != DwStatus.Published)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        if (string.IsNullOrEmpty(episode.Value.AudioUrl))
        {
            AddError("Episode audio url is not valid.");

            await Send.ErrorsAsync(StatusCodes.Status422UnprocessableEntity, ct);
            return;
        }

        var isHead = HttpMethods.IsHead(HttpContext.Request.Method);
        var upstreamMethod = isHead
            ? System.Net.Http.HttpMethod.Head
            : System.Net.Http.HttpMethod.Get;


        // [REQUIREMENT] Forward HEAD and byte-range headers upstream for Apple Podcasts preflight and streaming.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        using var upstream = await dwStreamService.SendMediaRequest(upstreamMethod, episode.Value.AudioUrl, headers =>
        {
            CopyHeaderIfPresent(HttpContext.Request.Headers, headers, "Range");
            CopyHeaderIfPresent(HttpContext.Request.Headers, headers, "If-None-Match");
            CopyHeaderIfPresent(HttpContext.Request.Headers, headers, "If-Modified-Since");
            CopyHeaderIfPresent(HttpContext.Request.Headers, headers, "If-Range");
        }, ct);

        HttpContext.Response.StatusCode = (int)upstream.StatusCode;

        Copy(outgoing: HttpContext.Response.Headers, incoming: upstream.Headers);
        Copy(outgoing: HttpContext.Response.Headers, incoming: upstream.Content.Headers);

        // [REQUIREMENT] Normalize non-standard "audio/m4a" to Apple's supported "audio/x-m4a" MIME type if returned upstream.
        // Docs: https://help.apple.com/itc/podcasts_connect/#/itcb54353390
        if (string.Equals(HttpContext.Response.ContentType, "audio/m4a", StringComparison.OrdinalIgnoreCase))
        {
            HttpContext.Response.ContentType = "audio/x-m4a";
        }

        HttpContext.Response.Headers["X-Accel-Buffering"] = "no";

        // [REQUIREMENT] HTTP HEAD responses must return headers only with no response body.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        if (!isHead && upstream.StatusCode != HttpStatusCode.NotModified)
        {
            await using var stream = await upstream.Content.ReadAsStreamAsync(ct);
            await stream.CopyToAsync(HttpContext.Response.Body, ct);
        }
    }

    private static void CopyHeaderIfPresent(IHeaderDictionary from, HttpRequestHeaders to, string name)
    {
        if (from.TryGetValue(name, out StringValues values) && values.Count > 0)
        {
            to.TryAddWithoutValidation(name, values.ToArray());
        }
    }

    private static void Copy(IHeaderDictionary outgoing, HttpHeaders incoming)
    {
        foreach (var (key, vals) in incoming)
        {
            if (HopByHopHeaders.Contains(key))
            {
                continue;
            }

            outgoing[key] = vals.ToArray();
        }
    }
}