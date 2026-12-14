using System;
using System.Linq;
using NLog;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Plugins.MatchThreshold;

/// <summary>
/// Copy of Lidarr's MoreTracksSpecification with one exception added. Lidarr rejects a download that
/// matched a different release than the monitored one when it has fewer tracks than the monitored
/// release has files, whatever the quality. With the fewer-tracks option on, such a download is
/// accepted when it is a quality upgrade and is short by no more tracks than the configured cap.
///
/// With the option off, or when anything needed for the exception can't be read, the result is the
/// same as Lidarr's check. BuiltInMatchSpecificationRemover takes the built-in one out at startup.
/// </summary>
public class ConfigurableMoreTracksSpecification : IImportDecisionEngineSpecification<LocalAlbumRelease>
{
    // Lidarr's own message, kept identical so the built-in behavior reads the same in the queue.
    internal const string BuiltInRejection = "Has fewer tracks than existing release";

    private readonly IMatchThresholdSettingsReader _settings;
    private readonly Logger _logger;

    public ConfigurableMoreTracksSpecification(IMatchThresholdSettingsReader settings, Logger logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public Decision IsSatisfiedBy(LocalAlbumRelease item, DownloadClientItem downloadClientItem)
    {
        var existingRelease = item.AlbumRelease.Album.Value.AlbumReleases.Value.Single(x => x.Monitored);
        var existingTrackCount = existingRelease.Tracks.Value.Count(x => x.HasFile);
        if (item.AlbumRelease.Id == existingRelease.Id || item.TrackCount >= existingTrackCount)
        {
            _logger.Trace("Accepting release {0}", item);
            return Decision.Accept();
        }

        _logger.Debug($"This release has fewer tracks ({item.TrackCount}) than existing {existingRelease} ({existingTrackCount}). Checking the fewer-tracks option for {item}");

        var policy = _settings.Current().FewerTracks;

        // Only a new download can be an upgrade. Files already in the library are the existing files.
        if (!policy.AllowForQualityUpgrade || !item.NewDownload)
        {
            return Decision.Reject(BuiltInRejection);
        }

        var tracksLost = existingTrackCount - item.TrackCount;
        if (tracksLost > policy.MaxTracksLost)
        {
            return Decision.Reject($"{BuiltInRejection} ({tracksLost} fewer, at most {policy.MaxTracksLost} allowed)");
        }

        if (!IsQualityUpgrade(item, existingRelease))
        {
            return Decision.Reject($"{BuiltInRejection} (not a quality upgrade)");
        }

        _logger.Info($"Match Threshold: accepting {item} with {tracksLost} fewer track(s) than {existingRelease} because it is a quality upgrade");
        return Decision.Accept();
    }

    /// <summary>
    /// True when the lowest quality among the new files is strictly higher than the lowest quality among
    /// the existing files. Revision (proper, repack) doesn't count: that alone isn't worth losing tracks.
    /// Anything that can't be compared counts as not an upgrade.
    /// </summary>
    private bool IsQualityUpgrade(LocalAlbumRelease item, AlbumRelease existingRelease)
    {
        try
        {
            var comparer = new QualityModelComparer(item.AlbumRelease.Album.Value.Artist.Value.QualityProfile);

            var newQualities = item.LocalTracks.Select(x => x.Quality?.Quality).ToList();
            var existingQualities = existingRelease.Tracks.Value
                .Where(x => x.HasFile)
                .Select(x => x.TrackFile.Value?.Quality?.Quality)
                .ToList();

            if (newQualities.Count == 0 || existingQualities.Count == 0 ||
                newQualities.Any(q => q == null) || existingQualities.Any(q => q == null))
            {
                _logger.Debug("Match Threshold: a file's quality is unknown, so this isn't treated as a quality upgrade");
                return false;
            }

            var newMinimum = newQualities.OrderBy(q => q, comparer).First();
            var existingMinimum = existingQualities.OrderBy(q => q, comparer).First();
            _logger.Debug("Min quality of new files: {0}. Min quality of existing files: {1}", newMinimum, existingMinimum);

            return comparer.Compare(newMinimum, existingMinimum) > 0;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Match Threshold: could not compare qualities, so the release with fewer tracks is rejected");
            return false;
        }
    }
}
