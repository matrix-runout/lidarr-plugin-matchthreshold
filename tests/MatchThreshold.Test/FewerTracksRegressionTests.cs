using System.IO.Abstractions;
using Moq;
using NLog;
using NzbDrone.Core.Extras.Metadata;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.MediaFiles.TrackImport.Identification;
using NzbDrone.Core.MediaFiles.TrackImport.Specifications;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Plugins.MatchThreshold;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using Xunit;

namespace MatchThreshold.Test;

/// <summary>
/// Cases from the pre-release audit of the fewer-tracks option. Settings go through the real
/// MatchThresholdSettings and MatchThresholdSettingsReader; only the metadata factory (database) and the
/// identification service (database and MusicBrainz) are mocked.
/// </summary>
public class FewerTracksRegressionTests
{
    private static readonly Logger Logger = LogManager.CreateNullLogger();

    [Fact]
    public void Lossy_download_does_not_replace_a_mostly_lossless_album()
    {
        // 13 FLAC + 1 MP3-192 on disk. A 12-track MP3-320 download raises the minimum, but accepting it
        // would turn 13 FLAC tracks into MP3-320 or lose them.
        var release = Download(12, Quality.MP3_320, existingTracks: 14, Quality.FLAC);
        Existing(release).Tracks.Value[0].TrackFile = new TrackFile { Quality = new QualityModel(Quality.MP3_192) };

        var decision = Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted, "a lossy download replaced 13 lossless files as a 'quality upgrade'");
    }

    [Fact]
    public void Download_whose_tracks_would_not_all_import_is_rejected()
    {
        // Track minimum lowered to 40% (the plugin's own setting), fewer-tracks on with a cap of 2.
        // 12-file FLAC download vs 14 MP3 files; three of the new tracks match at 50%.
        // Lidarr's built-in per-track CloseTrackMatchSpecification (60%, not replaced by the plugin) rejects
        // those three tracks. If the album-level check accepted, 9 files would import and Lidarr would
        // delete all 14 existing files, a loss of 5 tracks with a cap of 2. So nothing may be approved.
        var settings = Enabled(maxTracksLost: 2);
        settings.TrackMatchMinimum = 40;
        settings.ReplacingTrackMatchMinimum = 40;
        var reader = Reader(settings);

        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.Distance = new Distance();
        var trackId = 100;
        foreach (var track in release.LocalTracks)
        {
            track.Album = release.AlbumRelease.Album.Value;
            track.Tracks = new List<Track> { new Track { Id = trackId++ } };
            track.Distance = new Distance();
            track.Distance.Add("track_title", 0.0);
        }

        foreach (var track in release.LocalTracks.Take(3))
        {
            track.Distance = new Distance();
            track.Distance.Add("track_title", 0.5);
        }

        var maker = DecisionMaker(
            new IImportDecisionEngineSpecification<LocalTrack>[] { new CloseTrackMatchSpecification(Logger) },
            new IImportDecisionEngineSpecification<LocalAlbumRelease>[]
            {
                new ConfigurableCloseAlbumMatchSpecification(reader, new Mock<IMediaFileService>().Object, Logger),
                new ConfigurableMoreTracksSpecification(reader, TrackSpecs.None, Logger)
            },
            release);

        var decisions = maker.GetImportDecisions(new List<IFileInfo>(), null!, null!, new ImportDecisionMakerConfig { NewDownload = true });

        var approved = decisions.Count(d => d.Approved);
        var lost = 14 - approved;
        Assert.True(approved == 0 || lost <= 2, $"{approved} of 12 tracks approved for import; all 14 existing files are deleted, so {lost} tracks are lost with a cap of 2");
    }

    [Fact]
    public void Files_of_unknown_quality_are_not_replaced()
    {
        // Quality.Unknown sorts lowest in every profile, so any identified download counts as an upgrade.
        var release = Download(12, Quality.MP3_192, existingTracks: 14, Quality.Unknown);

        var decision = Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted, "14 files of unknown quality were replaced by 12 MP3-192 files");
    }

    [Fact]
    public void Profile_with_upgrades_off_blocks_the_upgrade()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        ((QualityProfile)release.AlbumRelease.Album.Value.Artist.Value.QualityProfile).UpgradeAllowed = false;

        Assert.False(Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Quality_the_profile_does_not_allow_blocks_the_upgrade()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        var profile = (QualityProfile)release.AlbumRelease.Album.Value.Artist.Value.QualityProfile;
        profile.Items.Single(i => i.Quality == Quality.FLAC).Allowed = false;

        Assert.False(Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Quality_missing_from_the_profile_blocks_the_upgrade()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        var profile = (QualityProfile)release.AlbumRelease.Album.Value.Artist.Value.QualityProfile;
        profile.Items.RemoveAll(i => i.Quality == Quality.MP3_320);

        Assert.False(Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Weak_track_match_is_rejected_with_a_reason()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.LocalTracks[4].Distance = TrackDistance(0.5);

        var decision = Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
        Assert.Equal("Has fewer tracks than existing release (not every track would import: a track match is below 60%)", decision.Reason);
    }

    [Fact]
    public void Track_match_just_above_60_percent_still_counts()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.LocalTracks[4].Distance = TrackDistance(0.39);

        Assert.True(Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Track_with_no_match_information_is_rejected()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.LocalTracks[4].Distance = null!;

        Assert.False(Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void File_not_matched_to_a_track_is_rejected()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.LocalTracks[4].Tracks = new List<Track>();

        var decision = Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
        Assert.Equal("Has fewer tracks than existing release (not every track would import: a file isn't matched to a track)", decision.Reason);
    }

    [Fact]
    public void Track_that_another_lidarr_check_would_reject_blocks_the_replacement()
    {
        // Any per-track check, such as free space, can leave a file out of the import.
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        var rejectsOne = new Mock<IImportDecisionEngineSpecification<LocalTrack>>();
        rejectsOne.Setup(s => s.IsSatisfiedBy(It.IsAny<LocalTrack>(), It.IsAny<NzbDrone.Core.Download.DownloadClientItem>()))
            .Returns<LocalTrack, NzbDrone.Core.Download.DownloadClientItem>((t, _) => t == release.LocalTracks[7]
                ? NzbDrone.Core.DecisionEngine.Decision.Reject("Not enough free space")
                : NzbDrone.Core.DecisionEngine.Decision.Accept());
        var spec = new ConfigurableMoreTracksSpecification(Reader(Enabled(maxTracksLost: 2)), TrackSpecs.Of(rejectsOne.Object), Logger);

        var decision = spec.IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
        Assert.Equal("Has fewer tracks than existing release (not every track would import: Not enough free space)", decision.Reason);
    }

    [Fact]
    public void Track_check_that_throws_blocks_the_replacement()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        var throws = new Mock<IImportDecisionEngineSpecification<LocalTrack>>();
        throws.Setup(s => s.IsSatisfiedBy(It.IsAny<LocalTrack>(), It.IsAny<NzbDrone.Core.Download.DownloadClientItem>())).Throws(new InvalidOperationException("disk offline"));
        var spec = new ConfigurableMoreTracksSpecification(Reader(Enabled(maxTracksLost: 2)), TrackSpecs.Of(throws.Object), Logger);

        Assert.False(spec.IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Track_checks_are_not_run_while_the_option_is_off()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        var strict = new Mock<IImportDecisionEngineSpecification<LocalTrack>>(MockBehavior.Strict);
        var spec = new ConfigurableMoreTracksSpecification(Reader(new MatchThresholdSettings()), TrackSpecs.Of(strict.Object), Logger);

        Assert.Equal("Has fewer tracks than existing release", spec.IsSatisfiedBy(release, null!).Reason);
    }
    [Fact]
    public void Upgrade_from_a_profile_group_to_a_higher_quality_is_accepted()
    {
        // MP3 group below FLAC: FLAC replacing grouped MP3 files is an upgrade.
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_192);
        var profile = (QualityProfile)release.AlbumRelease.Album.Value.Artist.Value.QualityProfile;
        profile.Items = new List<QualityProfileQualityItem>
        {
            new()
            {
                Id = 1000,
                Name = "MP3",
                Allowed = true,
                Items = new List<QualityProfileQualityItem>
                {
                    new() { Quality = Quality.MP3_192, Allowed = true },
                    new() { Quality = Quality.MP3_320, Allowed = true }
                }
            },
            new() { Quality = Quality.FLAC, Allowed = true }
        };

        Assert.True(Spec(Enabled(maxTracksLost: 2)).IsSatisfiedBy(release, null!).Accepted);
    }

    public static IEnumerable<object[]> OffStates()
    {
        // name, settings, entry enabled
        yield return new object[] { "defaults", new MatchThresholdSettings(), true };
        yield return new object[] { "option on, not acknowledged", new MatchThresholdSettings { AllowFewerTracksForQualityUpgrade = true, MaxTracksLost = 99 }, true };
        yield return new object[] { "acknowledged, option off", new MatchThresholdSettings { AcknowledgeDataLossRisk = true, MaxTracksLost = 99 }, true };
        yield return new object[] { "option on and acknowledged, entry disabled", new MatchThresholdSettings { AllowFewerTracksForQualityUpgrade = true, AcknowledgeDataLossRisk = true, MaxTracksLost = 99 }, false };
    }

    [Theory]
    [MemberData(nameof(OffStates))]
    public void option_off_gives_the_built_in_result_for_every_shape(string name, MatchThresholdSettings settings, bool enabled)
    {
        var spec = new ConfigurableMoreTracksSpecification(Reader(settings, enabled), TrackSpecs.None, Logger);
        var builtIn = new MoreTracksSpecification(Logger);

        foreach (var existingFiles in new[] { 0, 1, 2, 14 })
        {
            for (var newTracks = 0; newTracks <= 16; newTracks++)
            {
                foreach (var sameRelease in new[] { false, true })
                {
                    foreach (var newDownload in new[] { false, true })
                    {
                        var release = Download(newTracks, Quality.FLAC, existingFiles, Quality.MP3_192, sameRelease);
                        release.NewDownload = newDownload;

                        var expected = builtIn.IsSatisfiedBy(release, null!);
                        var actual = spec.IsSatisfiedBy(release, null!);

                        var shape = $"{name}: new={newTracks} existing={existingFiles} same={sameRelease} download={newDownload}";
                        Assert.True(expected.Accepted == actual.Accepted, shape);
                        Assert.True(expected.Reason == actual.Reason, shape);
                    }
                }
            }
        }
    }

    [Fact]
    public void settings_read_failure_gives_the_built_in_result()
    {
        var factory = new Mock<IMetadataFactory>();
        factory.Setup(f => f.All()).Throws(new InvalidOperationException("database unavailable"));
        var reader = new MatchThresholdSettingsReader(new Lazy<IMetadataFactory>(() => factory.Object), Logger);
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_192);

        var decision = new ConfigurableMoreTracksSpecification(reader, TrackSpecs.None, Logger).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
        Assert.Equal("Has fewer tracks than existing release", decision.Reason);
    }

    [Fact]
    public void settings_saved_by_the_previous_version_leave_the_option_off()
    {
        // Saved JSON from 1.0.0.12 has no fewer-tracks properties.
        var json = "{\"albumMatchMinimum\":75,\"trackMatchMinimum\":60,\"replacingAlbumMatchMinimum\":80,\"replacingTrackMatchMinimum\":60,\"acknowledgeDataLossRisk\":true}";
        var settings = System.Text.Json.JsonSerializer.Deserialize<MatchThresholdSettings>(json, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Assert.False(settings.AllowFewerTracksForQualityUpgrade);
        Assert.Equal(MatchThresholdSettings.DefaultMaxTracksLost, settings.MaxTracksLost);
        Assert.Equal(FewerTracksPolicy.LidarrDefault, settings.ToProfile().FewerTracks);
        Assert.True(settings.Validate().IsValid);
    }

    [Fact]
    public void cap_boundary_is_inclusive_and_same_group_quality_is_not_an_upgrade()
    {
        var spec = Spec(Enabled(maxTracksLost: 2));

        Assert.True(spec.IsSatisfiedBy(Download(12, Quality.FLAC, 14, Quality.MP3_320), null!).Accepted);
        Assert.False(spec.IsSatisfiedBy(Download(11, Quality.FLAC, 14, Quality.MP3_320), null!).Accepted);
        Assert.False(spec.IsSatisfiedBy(Download(0, Quality.FLAC, 2, Quality.MP3_320), null!).Accepted);

        // MP3-192 and MP3-320 in one profile group compare equal.
        var grouped = Download(12, Quality.MP3_320, 14, Quality.MP3_192);
        var profile = (QualityProfile)grouped.AlbumRelease.Album.Value.Artist.Value.QualityProfile;
        profile.Items = new List<QualityProfileQualityItem>
        {
            new() { Quality = Quality.Unknown, Allowed = true },
            new()
            {
                Id = 1000,
                Name = "MP3",
                Allowed = true,
                Items = new List<QualityProfileQualityItem>
                {
                    new() { Quality = Quality.MP3_192, Allowed = true },
                    new() { Quality = Quality.MP3_320, Allowed = true }
                }
            },
            new() { Quality = Quality.FLAC, Allowed = true }
        };

        Assert.False(spec.IsSatisfiedBy(grouped, null!).Accepted);
    }

    private static MatchThresholdSettings Enabled(int maxTracksLost)
    {
        var settings = new MatchThresholdSettings { AllowFewerTracksForQualityUpgrade = true, MaxTracksLost = maxTracksLost, AcknowledgeDataLossRisk = true };
        Assert.True(settings.Validate().IsValid);
        return settings;
    }

    private static ConfigurableMoreTracksSpecification Spec(MatchThresholdSettings settings)
    {
        return new ConfigurableMoreTracksSpecification(Reader(settings), TrackSpecs.None, Logger);
    }

    private static MatchThresholdSettingsReader Reader(MatchThresholdSettings settings, bool enabled = true)
    {
        var factory = new Mock<IMetadataFactory>();
        factory.Setup(f => f.All()).Returns(new List<MetadataDefinition>
        {
            new() { Enable = enabled, Implementation = nameof(MatchThresholdMetadata), Settings = settings }
        });
        return new MatchThresholdSettingsReader(new Lazy<IMetadataFactory>(() => factory.Object), Logger);
    }

    private static ImportDecisionMaker DecisionMaker(
        IEnumerable<IImportDecisionEngineSpecification<LocalTrack>> trackSpecifications,
        IEnumerable<IImportDecisionEngineSpecification<LocalAlbumRelease>> albumSpecifications,
        LocalAlbumRelease identified)
    {
        var mediaFiles = new Mock<IMediaFileService>();
        mediaFiles.Setup(m => m.FilterUnchangedFiles(It.IsAny<List<IFileInfo>>(), It.IsAny<FilterFilesType>())).Returns(new List<IFileInfo>());
        var identification = new Mock<IIdentificationService>();
        identification.Setup(i => i.Identify(It.IsAny<List<LocalTrack>>(), It.IsAny<IdentificationOverrides>(), It.IsAny<ImportDecisionMakerConfig>()))
            .Returns(new List<LocalAlbumRelease> { identified });

        return new ImportDecisionMaker(trackSpecifications, albumSpecifications, mediaFiles.Object, null, null, identification.Object, null, null, Logger);
    }

    private static Distance TrackDistance(double value)
    {
        var distance = new Distance();
        distance.Add("track_title", value);
        return distance;
    }

    private static AlbumRelease Existing(LocalAlbumRelease release)
    {
        return release.AlbumRelease.Album.Value.AlbumReleases.Value.Single(r => r.Monitored);
    }

    private static LocalAlbumRelease Download(int newTracks, Quality newQuality, int existingTracks, Quality existingQuality, bool sameRelease = false)
    {
        var profile = new QualityProfile
        {
            UpgradeAllowed = true,
            Items = new[] { Quality.Unknown, Quality.MP3_192, Quality.MP3_320, Quality.FLAC }
                .Select(q => new QualityProfileQualityItem { Quality = q, Allowed = true })
                .ToList()
        };

        var existing = new AlbumRelease
        {
            Id = 1,
            Monitored = true,
            Tracks = Enumerable.Range(1, existingTracks)
                .Select(i => new Track { Id = i, TrackFileId = i, TrackFile = new TrackFile { Id = i, Quality = new QualityModel(existingQuality) } })
                .ToList()
        };
        var other = new AlbumRelease { Id = 2, Monitored = false, Tracks = new List<Track>() };

        var album = new Album
        {
            Id = 7,
            ForeignAlbumId = "album",
            Artist = new Artist { QualityProfileId = 1, QualityProfile = profile },
            AlbumReleases = new List<AlbumRelease> { existing, other }
        };
        existing.Album = album;
        other.Album = album;

        var localTracks = Enumerable.Range(1, newTracks)
            .Select(i => new LocalTrack { Path = $"/downloads/album/{i:00}.flac", Quality = new QualityModel(newQuality), Distance = TrackDistance(0.0), Tracks = new List<Track> { new() { Id = 100 + i } } })
            .ToList();

        return new LocalAlbumRelease(localTracks)
        {
            AlbumRelease = sameRelease ? existing : other,
            NewDownload = true
        };
    }
}
