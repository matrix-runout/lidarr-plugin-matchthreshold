using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Plugins.MatchThreshold;

/// <summary>
/// Copy of Lidarr's MoreTracksSpecification with one exception added. Lidarr rejects a download that
/// matched a different release than the monitored one when it has fewer tracks than the monitored
/// release has files, whatever the quality. With the fewer-tracks option on, such a download is
/// accepted when it is a quality upgrade, every one of its tracks will import, and it is short by no
/// more tracks than the configured cap.
///
/// With the option off, or when anything needed for the exception can't be read, the result is the
/// same as Lidarr's check. BuiltInMatchSpecificationRemover takes the built-in one out at startup.
/// </summary>
public class ConfigurableMoreTracksSpecification : IImportDecisionEngineSpecification<LocalAlbumRelease>
{
    // Lidarr's own message, kept identical so the built-in behavior reads the same in the queue.
    internal const string BuiltInRejection = "Has fewer tracks than existing release";

    // Lidarr's CloseTrackMatchSpecification limit (a 60% match). It runs per track after this check and
    // isn't replaced by the plugin, so a track beyond it is dropped from the import.
    internal const double LidarrTrackDistanceLimit = 0.4;

    private readonly IMatchThresholdSettingsReader _settings;

    // Lazy: Lidarr's per-track checks are only needed on the exception path, and resolving them while the
    // container is still building the import decision maker isn't needed.
    private readonly Lazy<IEnumerable<IImportDecisionEngineSpecification<LocalTrack>>> _trackSpecifications;
    private readonly Logger _logger;

    public ConfigurableMoreTracksSpecification(
        IMatchThresholdSettingsReader settings,
        Lazy<IEnumerable<IImportDecisionEngineSpecification<LocalTrack>>> trackSpecifications,
        Logger logger)
    {
        _settings = settings;
        _trackSpecifications = trackSpecifications;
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

        // Lidarr removes every existing file once one track imports, so a download whose tracks won't all
        // import would lose more tracks than the cap allows.
        var blocked = FirstTrackThatWillNotImport(item, downloadClientItem);
        if (blocked != null)
        {
            return Decision.Reject($"{BuiltInRejection} (not every track would import: {blocked})");
        }

        if (!IsQualityUpgrade(item, existingRelease))
        {
            return Decision.Reject($"{BuiltInRejection} (not a quality upgrade)");
        }

        _logger.Info($"Match Threshold: accepting {item} with {tracksLost} fewer track(s) than {existingRelease} because it is a quality upgrade");
        return Decision.Accept();
    }

    /// <summary>
    /// Runs what Lidarr will run on each file after this check: the file must be matched to a track, and
    /// every per-track check must accept it. Returns the first reason a file would be left out, or null
    /// when every file will import. A check that throws counts as a rejection, as it does in Lidarr.
    /// </summary>
    private string? FirstTrackThatWillNotImport(LocalAlbumRelease item, DownloadClientItem downloadClientItem)
    {
        try
        {
            var trackSpecifications = _trackSpecifications.Value.ToList();

            foreach (var track in item.LocalTracks)
            {
                if (track.Tracks == null || track.Tracks.Count == 0)
                {
                    return "a file isn't matched to a track";
                }

                // Also checked by Lidarr's CloseTrackMatchSpecification; kept here in case that check is renamed or removed.
                if (track.Distance == null || track.Distance.NormalizedDistance() > LidarrTrackDistanceLimit)
                {
                    return "a track match is below 60%";
                }

                foreach (var specification in trackSpecifications)
                {
                    var decision = specification.IsSatisfiedBy(track, downloadClientItem);
                    if (!decision.Accepted)
                    {
                        return decision.Reason;
                    }
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Match Threshold: could not check whether every track would import, so the release with fewer tracks is rejected");
            return "a track check failed";
        }
    }

    /// <summary>
    /// True when no new file is a lower quality than any existing file, and the lowest quality among the
    /// new files is strictly higher than the lowest among the existing files. So a lossy download can't
    /// replace an album that is mostly lossless just because one existing file is worse.
    ///
    /// Revision (proper, repack) doesn't count: that alone isn't worth losing tracks. The artist's quality
    /// profile must allow upgrades and allow the new qualities. Anything that can't be compared, such as
    /// an unknown quality or one that isn't in the profile, counts as not an upgrade.
    /// </summary>
    private bool IsQualityUpgrade(LocalAlbumRelease item, AlbumRelease existingRelease)
    {
        try
        {
            var profile = item.AlbumRelease.Album.Value.Artist.Value.QualityProfile.Value;
            var comparer = new QualityModelComparer(profile);

            if (!profile.UpgradeAllowed)
            {
                _logger.Debug("Match Threshold: the quality profile doesn't allow upgrades, so this isn't treated as a quality upgrade");
                return false;
            }

            var newQualities = item.LocalTracks.Select(x => x.Quality?.Quality).ToList();
            var existingQualities = existingRelease.Tracks.Value
                .Where(x => x.HasFile)
                .Select(x => x.TrackFile.Value?.Quality?.Quality)
                .ToList();

            if (newQualities.Count == 0 || existingQualities.Count == 0 ||
                newQualities.Concat(existingQualities).Any(q => ProfileItem(profile, q) == null))
            {
                _logger.Debug("Match Threshold: a file's quality is unknown or not in the quality profile, so this isn't treated as a quality upgrade");
                return false;
            }

            if (newQualities.Any(q => !ProfileItem(profile, q)!.Allowed))
            {
                _logger.Debug("Match Threshold: the quality profile doesn't allow a new file's quality, so this isn't treated as a quality upgrade");
                return false;
            }

            var newMinimum = newQualities.OrderBy(q => q, comparer).First();
            var existingOrdered = existingQualities.OrderBy(q => q, comparer).ToList();
            var existingMinimum = existingOrdered.First();
            var existingMaximum = existingOrdered.Last();
            _logger.Debug("Min quality of new files: {0}. Existing files: {1} to {2}", newMinimum, existingMinimum, existingMaximum);

            return comparer.Compare(newMinimum, existingMaximum) >= 0 &&
                   comparer.Compare(newMinimum, existingMinimum) > 0;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Match Threshold: could not compare qualities, so the release with fewer tracks is rejected");
            return false;
        }
    }

    /// <summary>
    /// The profile's top-level entry for a quality, whether listed on its own or inside a group.
    /// Null for a missing or unknown quality, which the profile would otherwise rank lowest.
    /// </summary>
    private static QualityProfileQualityItem? ProfileItem(QualityProfile profile, Quality? quality)
    {
        if (quality == null || quality == Quality.Unknown)
        {
            return null;
        }

        return profile.Items.FirstOrDefault(i =>
            (i.Quality != null && i.Quality.Id == quality.Id) ||
            (i.Items != null && i.Items.Any(g => g.Quality != null && g.Quality.Id == quality.Id)));
    }
}
