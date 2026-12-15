using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Plugins.MatchThreshold;

/// <summary>
/// Lidarr's AcceptableSizeSpecification, with different handling for albums whose length is unknown.
/// Size limits are per second of music, so Lidarr rejects every release of an album that has no track
/// lengths in MusicBrainz, even when the quality has no limit to enforce.
///
/// With the option on, an album with no files is accepted without a size check, and an album that has
/// files is always rejected. Both say that MusicBrainz needs the track lengths. Every other album, and
/// every album while the option is off, goes through Lidarr's own check.
/// </summary>
public class ConfigurableAcceptableSizeSpecification : IDecisionEngineSpecification
{
    internal const string UnknownLengthRejection = "Album duration is 0, unable to validate size until it is available";

    private readonly IMatchThresholdSettingsReader _settings;
    private readonly IMediaFileService _mediaFileService;
    private readonly AcceptableSizeSpecification _builtIn;
    private readonly Logger _logger;

    // A search evaluates every result for the same album; warn once per album until Lidarr restarts.
    private readonly ConcurrentDictionary<int, bool> _warnedAlbums = new();

    public ConfigurableAcceptableSizeSpecification(IMatchThresholdSettingsReader settings, IMediaFileService mediaFileService, IQualityDefinitionService qualityDefinitionService, Logger logger)
    {
        _settings = settings;
        _mediaFileService = mediaFileService;
        _builtIn = new AcceptableSizeSpecification(qualityDefinitionService, logger);
        _logger = logger;
    }

    public SpecificationPriority Priority => _builtIn.Priority;
    public RejectionType Type => _builtIn.Type;

    public Decision IsSatisfiedBy(RemoteAlbum subject, SearchCriteriaBase searchCriteria)
    {
        if (!LengthIsUnknown(subject.Albums) || !_settings.Current().AcceptUnknownLengthWhenMissing)
        {
            return _builtIn.IsSatisfiedBy(subject, searchCriteria);
        }

        var fix = $"Add track lengths in MusicBrainz, then refresh the artist: {string.Join(", ", subject.Albums.Select(MusicBrainzUrl))}";

        if (AnyAlbumHasFiles(subject.Albums))
        {
            return Decision.Reject($"{UnknownLengthRejection} (album already has files). {fix}");
        }

        foreach (var album in subject.Albums.Where(a => _warnedAlbums.TryAdd(a.Id, true)))
        {
            _logger.Warn("Match Threshold: {0} has no track lengths, so releases are accepted without a size check. Add track lengths in MusicBrainz, then refresh the artist: {1}", album.Title, MusicBrainzUrl(album));
        }

        return Decision.Accept();
    }

    /// <summary>The same condition Lidarr's check uses: no candidate release of any album has a length.</summary>
    private static bool LengthIsUnknown(List<Album> albums)
    {
        return albums.Count > 0 &&
               albums.Select(a => a.AlbumReleases.Value
                   .Where(r => r.Monitored || a.AnyReleaseOk)
                   .Select(r => r.Duration)
                   .DefaultIfEmpty()
                   .Max()).Sum() / 1000 == 0;
    }

    private bool AnyAlbumHasFiles(List<Album> albums)
    {
        try
        {
            return albums.Any(a => _mediaFileService.GetFilesByAlbum(a.Id).Count > 0);
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Match Threshold: could not check the album's existing files, treating it as an album that has files");
            return true;
        }
    }

    // Lengths belong to a release, so link the one Lidarr monitors when there is one.
    private static string MusicBrainzUrl(Album album)
    {
        var release = album.AlbumReleases.Value.FirstOrDefault(r => r.Monitored);
        return string.IsNullOrEmpty(release?.ForeignReleaseId)
            ? $"https://musicbrainz.org/release-group/{album.ForeignAlbumId}"
            : $"https://musicbrainz.org/release/{release.ForeignReleaseId}";
    }
}
