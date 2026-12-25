using System.Globalization;
using System.Xml.Linq;
using Ardalis.Result;
using FastEndpoints;

namespace PodcastProxy.Application.Queries.Podcasts;

public class GetPodcastFeedQuery : ICommand<Result<XDocument>>
{
    public required string PodcastSlug { get; set; }
    public required string FeedUrl { get; set; }
    public required string StreamUrl { get; set; }
    public required string StreamUrlSlug { get; set; }
}

public class GetPodcastFeedQueryHandler : ICommandHandler<GetPodcastFeedQuery, Result<XDocument>>
{
    public async Task<Result<XDocument>> ExecuteAsync(GetPodcastFeedQuery command, CancellationToken ct)
    {
        var podcast = await new GetPodcastBySlugQuery { Slug = command.PodcastSlug }.ExecuteAsync(ct);

        if (!podcast.IsSuccess)
        {
            return podcast.Map();
        }

        XNamespace itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";
        XNamespace googlePlay = "http://www.google.com/schemas/play-podcasts/1.0";
        XNamespace atom = "http://www.w3.org/2005/Atom";
        XNamespace media = "http://search.yahoo.com/mrss/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";

        // [REQUIREMENT] Podcast RSS feeds must use UTF-8 encoding with a standard XML declaration.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null));

        var root = new XElement("rss",
            new XAttribute(XNamespace.Xmlns + "itunes", itunes.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "googleplay", googlePlay.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "atom", atom.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "media", media.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "content", content.NamespaceName),
            new XAttribute("version", "2.0")
        );

        document.Add(root);

        // [REQUIREMENT] Channel <title> and <description> are required and must be non-empty.
        // Docs: https://podcasters.apple.com/support/823-podcast-requirements
        var showTitle = !string.IsNullOrWhiteSpace(podcast.Value.Name)
            ? podcast.Value.Name
            : podcast.Value.Slug;

        var showDescription = !string.IsNullOrWhiteSpace(podcast.Value.Description)
            ? podcast.Value.Description
            : showTitle;

        var channel = new XElement("channel",
            new XElement(atom + "link",
                new XAttribute("href", command.FeedUrl),
                new XAttribute("rel", "self"),
                new XAttribute("type", "application/rss+xml")
            ),
            new XElement("link", $"https://www.dailywire.com/show/{podcast.Value.Slug}"),
            new XElement("title", showTitle),
            new XElement("description", showDescription),
            new XElement(itunes + "subtitle", showDescription),
            new XElement("language", "en"),
            new XElement("copyright", "All rights reserved"),
            new XElement(itunes + "author", "The Daily Wire"),
            // [REQUIREMENT] <itunes:explicit> must be lowercase "true" or "false" (not "yes"/"no").
            // Docs: https://podcasters.apple.com/support/829-validate-your-podcast
            new XElement(itunes + "explicit", "false"),
            // [REQUIREMENT] At least one valid, case-sensitive <itunes:category> from Apple's official list is required.
            // Docs: https://podcasters.apple.com/support/1691-apple-podcasts-categories
            new XElement(itunes + "category",
                new XAttribute("text", "News"),
                new XElement(itunes + "category",
                    new XAttribute("text", "News Commentary")
                )
            ),
            new XElement(itunes + "type", "episodic"),
            new XElement(itunes + "summary", showDescription),
            new XElement(content + "encoded", new XCData($"<p>{showDescription}</p>")),
            new XElement(
                itunes + "owner",
                new XElement(itunes + "name", showTitle),
                new XElement(itunes + "email", "podcasts@dailywire.com")
            )
        );

        if (podcast.Value.CoverImage is not null)
        {
            channel.Add(
                new XElement("image",
                    new XElement("url", podcast.Value.CoverImage),
                    new XElement("title", showTitle),
                    new XElement("link", $"https://www.dailywire.com/show/{podcast.Value.Slug}")
                ),
                new XElement(itunes + "image",
                    new XAttribute("href", podcast.Value.CoverImage)
                )
            );
        }

        var seasonsResult = await new GetPodcastSeasonsByPodcastSlugQuery { PodcastSlug = command.PodcastSlug }.ExecuteAsync(ct);

        if (!seasonsResult.IsSuccess)
            return seasonsResult.Map();

        var seasons = seasonsResult.Value.OrderByDescending(s => s.Name ?? s.Slug).ToList();

        foreach (var season in seasons)
        {
            var episodesResult = await new GetPodcastEpisodesBySeasonIdQuery { SeasonId = season.SeasonId }.ExecuteAsync(ct);

            if (!episodesResult.IsSuccess)
                return episodesResult.Map();

            var episodes = episodesResult.Value.OrderByDescending(s => s.PublishDate).ToList();

            foreach (var episode in episodes)
            {
                // [REQUIREMENT] Every <item> must have a non-empty <title>.
                // Docs: https://help.apple.com/itc/podcasts_connect/#/itcb54353390
                var episodeTitle = !string.IsNullOrWhiteSpace(episode.Title)
                    ? episode.Title
                    : episode.Slug;

                var item = new XElement("item",
                    // [REQUIREMENT] Every <item> must have a permanent, globally unique <guid> (isPermaLink="false" for non-URL IDs).
                    // Docs: https://podcasters.apple.com/support/823-podcast-requirements
                    // Docs: https://podcasters.apple.com/4115-technical-updates-for-hosting-providers
                    new XElement("guid",
                        new XAttribute("isPermaLink", "false"),
                        episode.EpisodeId
                    ),
                    new XElement("title", episodeTitle),
                    new XElement(itunes + "title", episodeTitle),
                    new XElement(itunes + "episodeType", "full"),
                    new XElement(itunes + "author", "The Daily Wire"),
                    new XElement(itunes + "summary", episode.Description),
                    new XElement(content + "encoded", new XCData($"<p>{episode.Description}</p>"))
                );

                // [REQUIREMENT] <itunes:episode> must be a non-zero positive integer when present; omit if unknown (never emit an empty tag).
                // Docs: https://help.apple.com/itc/podcasts_connect/#/itcb54353390
                if (episode.EpisodeNumber is > 0)
                {
                    item.Add(new XElement(itunes + "episode", episode.EpisodeNumber.Value));
                }

                // [REQUIREMENT] <itunes:duration> must be a positive integer (seconds) or HH:MM:SS; omit if unknown (never emit an empty tag).
                // Docs: https://help.apple.com/itc/podcasts_connect/#/itcb54353390
                if (episode.Duration is > 0)
                {
                    var durationSeconds = (long)Math.Round(episode.Duration.Value, MidpointRounding.AwayFromZero);
                    item.Add(new XElement(itunes + "duration", durationSeconds.ToString(CultureInfo.InvariantCulture)));
                }

                if (!string.IsNullOrEmpty(episode.Description))
                {
                    item.Add(new XElement("description", episode.Description));

                    // [REQUIREMENT] Emit <itunes:subtitle> for tag parity with public feeds (e.g., Megaphone) and legacy podcast clients.
                    item.Add(new XElement(itunes + "subtitle", episode.Description));
                }

                var episodeDate = episode.PublishDate ?? episode.ScheduleAt;

                if (episodeDate.HasValue)
                {
                    // [REQUIREMENT] <pubDate> must conform to RFC 2822 using English (InvariantCulture) day/month abbreviations.
                    // Docs: https://podcasters.apple.com/support/823-podcast-requirements
                    var timestamp = episodeDate.Value.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);

                    item.Add(new XElement("pubDate", timestamp));
                }

                var streamUrl = command.StreamUrl.Replace(command.StreamUrlSlug, episode.Slug);

                // [REQUIREMENT] <enclosure> must include url, length (file size in BYTES, not duration seconds), and a supported MIME type ("audio/x-m4a", not "audio/m4a").
                // Docs: https://help.apple.com/itc/podcasts_connect/#/itcb54353390
                // Docs: https://podcasters.apple.com/support/829-validate-your-podcast
                var enclosure = new XElement("enclosure",
                    new XAttribute("url", streamUrl),
                    new XAttribute("length", 0),
                    new XAttribute("type", "audio/x-m4a")
                );

                item.Add(enclosure);
                channel.Add(item);
            }
        }

        root.Add(channel);

        return document;
    }
}