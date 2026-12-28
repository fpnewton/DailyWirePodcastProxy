using Ardalis.Result;
using FastEndpoints;
using PodcastProxy.Application.Queries.Shows;
using PodcastProxy.Database.Repositories;
using PodcastProxy.Domain.Specifications;
using Podcast = PodcastProxy.Domain.Entities.Podcast;

namespace PodcastProxy.Application.Commands.Podcasts;

public class FetchPodcastCommand : ICommand<Result<Podcast>>
{
    public required string PodcastSlug { get; set; }
}

public class FetchPodcastCommandHandler(IRepository<Podcast> repository) : ICommandHandler<FetchPodcastCommand, Result<Podcast>>
{
    public async Task<Result<Podcast>> ExecuteAsync(FetchPodcastCommand command, CancellationToken ct)
    {
        var result = await FetchPodcast(command, ct);

        if (!result.IsSuccess)
            return result;

        var spec = new PodcastBySlugSpec(result.Value.Slug);
        var podcast = await repository.FirstOrDefaultAsync(spec, ct);

        if (podcast is null)
        {
            await repository.AddAsync(result.Value, ct);
        }
        else
        {
            podcast.Id = result.Value.Id;
            podcast.Name = result.Value.Name;
            podcast.Description = result.Value.Description;
            podcast.Status = result.Value.Status;
            podcast.CoverImage = result.Value.CoverImage;
            podcast.BackgroundImage = result.Value.BackgroundImage;
            podcast.LogoImage = result.Value.LogoImage;
            podcast.BelongsTo = result.Value.BelongsTo;

            await repository.UpdateAsync(podcast, ct);
        }
        
        await new FetchPodcastSeasonsCommand { PodcastSlug = command.PodcastSlug }.ExecuteAsync(ct);

        return result;
    }

    private static async Task<Result<Podcast>> FetchPodcast(FetchPodcastCommand command, CancellationToken ct)
    {
        var showItem = await new GetShowBySlugQuery { Slug = command.PodcastSlug }.ExecuteAsync(ct);

        if (!showItem.IsSuccess)
            return showItem.Map();

        var show = showItem.Value.Show;

        // [REQUIREMENT] Apple Podcasts requires square (1:1, 1400x1400 to 3000x3000) show cover artwork.
        // Prefer Square over Landscape from DailyWire's thumbnail set.
        // Docs: https://podcasters.apple.com/support/5514-show-cover-template
        var coverUrl = !string.IsNullOrWhiteSpace(show.Images?.Thumbnail?.Square)
            ? show.Images.Thumbnail.Square
            : show.Images?.Thumbnail?.Landscape;

        var podcast = new Podcast
        {
            Id = show.Id,
            Slug = show.Slug,
            Name = show.Title,
            Description = show.Description,
            CoverImage = !string.IsNullOrWhiteSpace(coverUrl) ? new Uri(coverUrl) : null,
            BackgroundImage = new Uri(show.BackgroundImage),
            LogoImage = !string.IsNullOrEmpty(show.LogoImage) ? new Uri(show.LogoImage) : null
        };

        return Result.Success(podcast);
    }
}