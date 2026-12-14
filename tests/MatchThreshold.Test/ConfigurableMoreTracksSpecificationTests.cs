using Moq;
using NLog;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.TrackImport.Specifications;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Plugins.MatchThreshold;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using Xunit;

namespace MatchThreshold.Test;

public class ConfigurableMoreTracksSpecificationTests
{
    private static readonly Logger Logger = LogManager.CreateNullLogger();
    private static readonly FewerTracksPolicy AllowTwo = FewerTracksPolicy.AllowUpTo(2);

    // newTracks vs 14 existing files, on a different release unless sameRelease.
    [Theory]
    [InlineData(12, false)]
    [InlineData(14, false)]
    [InlineData(16, false)]
    [InlineData(12, true)]
    public void Option_off_matches_built_in_check(int newTracks, bool sameRelease)
    {
        var release = Download(newTracks, Quality.FLAC, existingTracks: 14, Quality.MP3_320, sameRelease);

        var builtIn = new MoreTracksSpecification(Logger).IsSatisfiedBy(release, null!);
        var configurable = Spec(FewerTracksPolicy.LidarrDefault).IsSatisfiedBy(release, null!);

        Assert.Equal(builtIn.Accepted, configurable.Accepted);
        Assert.Equal(builtIn.Reason, configurable.Reason);
    }

    [Fact]
    public void Higher_quality_release_within_the_cap_is_accepted()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);

        Assert.True(Spec(AllowTwo).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Release_short_by_more_than_the_cap_is_rejected()
    {
        var release = Download(11, Quality.FLAC, existingTracks: 14, Quality.MP3_320);

        var decision = Spec(AllowTwo).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
        Assert.Equal("Has fewer tracks than existing release (3 fewer, at most 2 allowed)", decision.Reason);
    }

    [Fact]
    public void Same_quality_is_not_an_upgrade()
    {
        var release = Download(12, Quality.MP3_320, existingTracks: 14, Quality.MP3_320);

        var decision = Spec(AllowTwo).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
        Assert.Equal("Has fewer tracks than existing release (not a quality upgrade)", decision.Reason);
    }

    [Fact]
    public void Lower_quality_is_rejected()
    {
        var release = Download(12, Quality.MP3_192, existingTracks: 14, Quality.MP3_320);

        Assert.False(Spec(AllowTwo).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Proper_of_the_same_quality_is_not_an_upgrade()
    {
        var release = Download(12, Quality.MP3_320, existingTracks: 14, Quality.MP3_320);
        foreach (var track in release.LocalTracks)
        {
            track.Quality = new QualityModel(Quality.MP3_320, new Revision(version: 2));
        }

        Assert.False(Spec(AllowTwo).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void One_new_file_no_better_than_the_worst_existing_file_blocks_the_upgrade()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.LocalTracks[5].Quality = new QualityModel(Quality.MP3_320);

        Assert.False(Spec(AllowTwo).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Upgrade_is_measured_against_the_worst_existing_file()
    {
        // Existing files are mostly FLAC with one MP3; an all-FLAC download raises the minimum.
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.FLAC);
        Existing(release).Tracks.Value[0].TrackFile = new TrackFile { Quality = new QualityModel(Quality.MP3_192) };

        Assert.True(Spec(AllowTwo).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Existing_tracks_without_files_do_not_count()
    {
        // 14-track release with 10 files: a 12-track download isn't short of what's on disk.
        var release = Download(12, Quality.MP3_192, existingTracks: 14, Quality.MP3_320);
        foreach (var track in Existing(release).Tracks.Value.Take(4))
        {
            track.TrackFileId = 0;
        }

        Assert.True(Spec(FewerTracksPolicy.LidarrDefault).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Library_rescan_is_never_treated_as_an_upgrade()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.NewDownload = false;

        var decision = Spec(AllowTwo).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
        Assert.Equal(ConfigurableMoreTracksSpecification.BuiltInRejection, decision.Reason);
    }

    [Fact]
    public void Missing_quality_profile_rejects_instead_of_failing()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        release.AlbumRelease.Album.Value.Artist.Value.QualityProfile = null!;

        var decision = Spec(AllowTwo).IsSatisfiedBy(release, null!);

        Assert.False(decision.Accepted);
    }

    [Fact]
    public void Existing_file_that_cannot_be_loaded_rejects()
    {
        var release = Download(12, Quality.FLAC, existingTracks: 14, Quality.MP3_320);
        Existing(release).Tracks.Value[3].TrackFile = (TrackFile)null!;

        Assert.False(Spec(AllowTwo).IsSatisfiedBy(release, null!).Accepted);
    }

    [Fact]
    public void Settings_are_not_read_when_the_release_is_not_short()
    {
        var reader = new Mock<IMatchThresholdSettingsReader>(MockBehavior.Strict);
        var spec = new ConfigurableMoreTracksSpecification(reader.Object, TrackSpecs.None, Logger);

        Assert.True(spec.IsSatisfiedBy(Download(14, Quality.FLAC, existingTracks: 14, Quality.MP3_320), null!).Accepted);
    }

    private static ConfigurableMoreTracksSpecification Spec(FewerTracksPolicy policy)
    {
        var reader = new Mock<IMatchThresholdSettingsReader>();
        reader.Setup(r => r.Current()).Returns(MatchThresholdProfile.LidarrDefaults with { FewerTracks = policy });
        return new ConfigurableMoreTracksSpecification(reader.Object, TrackSpecs.None, Logger);
    }

    private static NzbDrone.Core.MediaFiles.TrackImport.Identification.Distance TrackDistance(double value)
    {
        var distance = new NzbDrone.Core.MediaFiles.TrackImport.Identification.Distance();
        distance.Add("track_title", value);
        return distance;
    }

    private static AlbumRelease Existing(LocalAlbumRelease release)
    {
        return release.AlbumRelease.Album.Value.AlbumReleases.Value.Single(r => r.Monitored);
    }

    // The monitored release has existingTracks files; the download matched another release of the same album.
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
            Artist = new Artist { QualityProfile = profile },
            AlbumReleases = new List<AlbumRelease> { existing, other }
        };
        existing.Album = album;
        other.Album = album;

        var localTracks = Enumerable.Range(1, newTracks)
            .Select(i => new LocalTrack { Quality = new QualityModel(newQuality), Distance = TrackDistance(0.1), Tracks = new List<Track> { new() { Id = 100 + i } } })
            .ToList();

        return new LocalAlbumRelease(localTracks)
        {
            AlbumRelease = sameRelease ? existing : other,
            NewDownload = true
        };
    }
}
