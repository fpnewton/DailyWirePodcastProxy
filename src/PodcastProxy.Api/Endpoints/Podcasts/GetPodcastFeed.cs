using System.Net;
using System.Text;
using System.Xml;
using Ardalis.Result;
using FastEndpoints;
using Flurl;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using PodcastProxy.Api.Extensions;
using PodcastProxy.Application.Commands.Podcasts;
using PodcastProxy.Application.Queries.Podcasts;
using PodcastProxy.Application.Queries.Shows;

namespace PodcastProxy.Api.Endpoints.Podcasts;

public class GetPodcastFeedRequest
{
    public required string PodcastId { get; set; }
}

public class GetPodcastFeedEndpoint(IConfiguration configuration) : Endpoint<GetPodcastFeedRequest>
{
    public override void Configure()
    {
        // [REQUIREMENT] RSS feed URLs must support HTTP HEAD requests in addition to GET.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        Verbs(Http.GET, Http.HEAD);
        Routes("podcasts/{PodcastId}/feed");
    }

    public override async Task HandleAsync(GetPodcastFeedRequest req, CancellationToken ct)
    {
        var podcast = await new GetPodcastByIdQuery { PodcastId = req.PodcastId }.ExecuteAsync(ct);

        if (!podcast.IsSuccess)
        {
            var shows = await new GetShowsQuery().ExecuteAsync(ct);

            if (!shows.IsSuccess)
            {
                await this.SendResult(shows.Map(), ct);
                return;
            }

            var show = shows.Value.FirstOrDefault(s => string.Equals(s.Show.Id, req.PodcastId, StringComparison.Ordinal));

            if (show is null)
            {
                await Send.NotFoundAsync(ct);
                return;
            }

            podcast = await new EnsurePodcastExistsCommand { PodcastSlug = show.Show.Slug }.ExecuteAsync(ct);

            if (!podcast.IsSuccess)
            {
                await this.SendResult(shows.Map(), ct);
                return;
            }
        }

        var feedUrl = $"{HttpContext.Request.Scheme}://{HttpContext.Request.Host}"
            .AppendPathSegment(HttpContext.Request.PathBase)
            .AppendPathSegment(HttpContext.Request.Path);

        const string streamUrlSlug = "{Slug}";

        // [REQUIREMENT] Specify the full file extension (.m4a) in the <enclosure url> path.
        // Docs: https://help.apple.com/itc/podcasts_connect/#/itcb54353390
        var streamUrl = $"{HttpContext.Request.Scheme}://{HttpContext.Request.Host}"
            .AppendPathSegment(HttpContext.Request.PathBase)
            .AppendPathSegments("daily-wire", "podcasts", "episodes", streamUrlSlug, "streams", "audio.m4a")
            .SetQueryParam("auth", configuration["Authentication:AccessKey"]);

        var document = await new GetPodcastFeedQuery
        {
            PodcastSlug = podcast.Value.Slug,
            FeedUrl = HttpContext.Request.Query.Aggregate(feedUrl, (url, pair) => url.SetQueryParam(pair.Key, pair.Value)),
            StreamUrl = streamUrl,
            StreamUrlSlug = WebUtility.UrlEncode(streamUrlSlug)
        }.ExecuteAsync(ct);

        if (!document.IsSuccess)
        {
            await this.SendResult(document, ct);
            return;
        }

        // [REQUIREMENT] Serialize as UTF-8 without a BOM so strict XML/RSS parsers accept the XML declaration cleanly.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        await using var stream = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Async = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        await using (var writer = XmlWriter.Create(stream, settings))
        {
            await document.Value.WriteToAsync(writer, ct);
        }

        var xmlBytes = stream.ToArray();

        // [REQUIREMENT] Include charset=utf-8 on the Content-Type header to match public feed and explicitly advertise UTF-8.
        HttpContext.Response.ContentType = "application/xml; charset=utf-8";
        HttpContext.Response.ContentLength = xmlBytes.Length;

        // [REQUIREMENT] HTTP HEAD responses must return headers only with no response body.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        if (!HttpMethods.IsHead(HttpContext.Request.Method))
        {
            await HttpContext.Response.Body.WriteAsync(xmlBytes, ct);
        }
    }
}
