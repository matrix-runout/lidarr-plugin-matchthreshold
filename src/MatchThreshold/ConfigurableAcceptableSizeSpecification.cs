using System;
using System.Collections.Concurrent;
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
        if (!_settings.Current().AcceptUnknownLengthWhenMissing)
        {
            return _builtIn.IsSatisfiedBy(subject, searchCriteria);
        }

        // Per album, not the total: in a discography, one album's length would hide another's missing one.
        var unknown = subject.Albums.Where(LengthIsUnknown).ToList();
        if (unknown.Count == 0)
        {
            return _builtIn.IsSatisfiedBy(subject, searchCriteria);
        }

        // Any album in the release counts, because its size can't be checked as a whole.
        var files = FindExistingFiles(subject);
        if (files != ExistingFiles.None)
        {
            var reason = files == ExistingFiles.Found ? "album already has files" : "could not check for existing files";
            return Decision.Reject($"{UnknownLengthRejection} ({reason}). Add track lengths in MusicBrainz, then refresh the artist: {string.Join(", ", unknown.Select(MusicBrainzUrl))}");
        }

        foreach (var album in unknown.Where(a => _warnedAlbums.TryAdd(a.Id, true)))
        {
            _logger.Warn("Match Threshold: {0} has no track lengths, so the size check is skipped for its releases. Add track lengths in MusicBrainz, then refresh the artist: {1}", album.Title, MusicBrainzUrl(album));
        }

        return Decision.Accept();
    }

    /// <summary>No candidate release has a length, by the same arithmetic as Lidarr's check.</summary>
    private static bool LengthIsUnknown(Album album)
    {
        return album.AlbumReleases.Value
            .Where(r => r.Monitored || album.AnyReleaseOk)
            .Select(r => r.Duration)
            .DefaultIfEmpty()
            .Max() / 1000 == 0;
    }

    private ExistingFiles FindExistingFiles(RemoteAlbum subject)
    {
        try
        {
            if (subject.Albums.Any(a => _mediaFileService.GetFilesByAlbum(a.Id).Count > 0))
            {
                return ExistingFiles.Found;
            }

            // GetFilesByAlbum returns only files linked to a track. Changing an album's release unlinks its
            // files until the next rescan, so also look for the album's files in the artist folder.
            var artistPath = subject.Artist?.Path;
            if (string.IsNullOrEmpty(artistPath))
            {
                return ExistingFiles.None;
            }

            var albumIds = subject.Albums.Select(a => a.Id).ToHashSet();
            return _mediaFileService.GetFilesWithBasePath(artistPath).Any(f => albumIds.Contains(f.AlbumId))
                ? ExistingFiles.Found
                : ExistingFiles.None;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Match Threshold: could not check the album's existing files, so the release is rejected");
            return ExistingFiles.Unknown;
        }
    }

    private enum ExistingFiles
    {
        None,
        Found,
        Unknown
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
