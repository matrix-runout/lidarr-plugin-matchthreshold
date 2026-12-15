using Moq;
using NLog;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Plugins.MatchThreshold;
using NzbDrone.Core.Qualities;
using Xunit;

namespace MatchThreshold.Test;

public class ConfigurableAcceptableSizeSpecificationTests
{
    private const int FiveMinutes = 300_000;
    private static readonly Logger Logger = LogManager.CreateNullLogger();

    private readonly Mock<IMediaFileService> _files = new();
    private readonly Mock<IQualityDefinitionService> _qualities = new();
    private readonly NLog.Targets.MemoryTarget _log = new() { Layout = "${level}|${message}" };

    public ConfigurableAcceptableSizeSpecificationTests()
    {
        _files.Setup(f => f.GetFilesByAlbum(It.IsAny<int>())).Returns(new List<TrackFile>());
        _files.Setup(f => f.GetFilesWithBasePath(It.IsAny<string>())).Returns(new List<TrackFile>());
        Limits(0, null);
    }

    [Theory]
    [InlineData(0.0, null)]     // Lidarr's lossless defaults
    [InlineData(0.0, 350.0)]    // a lossy quality with a maximum
    [InlineData(null, null)]
    public void Missing_album_with_unknown_length_is_accepted(double? min, double? max)
    {
        Limits(min, max);

        Assert.True(Decide(true, Album(1, 0)).Accepted);
    }

    [Theory]
    [InlineData(0.0, null)]
    [InlineData(0.0, 350.0)]
    [InlineData(null, null)]    // Lidarr itself accepts this one
    public void Album_with_files_and_unknown_length_is_rejected_with_the_release_to_fix(double? min, double? max)
    {
        Limits(min, max);
        HasFiles(1);

        var decision = Decide(true, Album(1, 0));

        Assert.False(decision.Accepted);
        Assert.StartsWith(ConfigurableAcceptableSizeSpecification.UnknownLengthRejection, decision.Reason);
        Assert.Contains("https://musicbrainz.org/release/release-1", decision.Reason);
    }

    [Fact]
    public void Links_the_release_group_when_no_release_is_monitored()
    {
        HasFiles(1);
        var album = Album(1, 0);
        album.AlbumReleases.Value.ForEach(r => r.Monitored = false);

        Assert.Contains("https://musicbrainz.org/release-group/group-1", Decide(true, album).Reason);
    }

    [Fact]
    public void Existing_files_that_cannot_be_checked_count_as_present()
    {
        _files.Setup(f => f.GetFilesByAlbum(1)).Throws(new InvalidOperationException());

        var decision = Decide(true, Album(1, 0));

        Assert.False(decision.Accepted);
        Assert.Contains("(could not check for existing files)", decision.Reason);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(7, true)]    // a file of another album by the artist
    public void Files_not_linked_to_a_track_count_as_present(int fileAlbumId, bool accepted)
    {
        _files.Setup(f => f.GetFilesWithBasePath("/music/Artist")).Returns(new List<TrackFile> { new() { AlbumId = fileAlbumId } });

        Assert.Equal(accepted, Decide(true, Album(1, 0)).Accepted);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Discography_is_rejected_when_any_album_has_files_and_links_only_the_unknown_one(int albumWithFiles)
    {
        HasFiles(albumWithFiles);

        var decision = Decide(true, Album(1, FiveMinutes), Album(2, 0));

        Assert.False(decision.Accepted);
        Assert.EndsWith("https://musicbrainz.org/release/release-2", decision.Reason);
        Assert.DoesNotContain("release-1", decision.Reason);
    }

    [Fact]
    public void Missing_discography_is_not_judged_on_the_known_lengths_alone()
    {
        Limits(0, 350);

        Assert.True(Spec(true).IsSatisfiedBy(Subject(20_000_000, Album(1, FiveMinutes), Album(2, 0)), null!).Accepted);
        Assert.Contains("release-2", Assert.Single(_log.Logs, l => l.StartsWith("Warn|")));
    }

    [Fact]
    public void One_album_with_files_rejects_a_release_covering_several()
    {
        HasFiles(2);

        Assert.False(Decide(true, Album(1, 0), Album(2, 0)).Accepted);
    }

    [Theory]
    [InlineData(false, 0, 100)]               // option off, unknown length
    [InlineData(false, 0, 0)]                 // option off, release size unknown
    [InlineData(false, FiveMinutes, 100)]
    [InlineData(true, FiveMinutes, 100)]      // known length, within limits
    [InlineData(true, FiveMinutes, 1)]        // too small
    [InlineData(true, FiveMinutes, 100_000)]  // too large
    public void Otherwise_matches_the_built_in_check(bool option, int duration, long kilobytes)
    {
        Limits(1, 350);
        HasFiles(1);
        var subject = Subject(kilobytes * 1024, Album(1, duration));

        var builtIn = new AcceptableSizeSpecification(_qualities.Object, Logger).IsSatisfiedBy(subject, null!);
        var configurable = Spec(option).IsSatisfiedBy(subject, null!);

        Assert.Equal(builtIn.Accepted, configurable.Accepted);
        Assert.Equal(builtIn.Reason, configurable.Reason);
    }

    [Fact]
    public void Accepting_warns_once_per_album()
    {
        var spec = Spec(true);

        spec.IsSatisfiedBy(Subject(1024, Album(1, 0)), null!);
        spec.IsSatisfiedBy(Subject(2048, Album(1, 0)), null!);
        spec.IsSatisfiedBy(Subject(1024, Album(2, 0)), null!);

        var warnings = _log.Logs.Where(l => l.StartsWith("Warn|")).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("https://musicbrainz.org/release/release-1", warnings[0]);
    }

    [Fact]
    public void Option_is_off_by_default_and_needs_no_acknowledgement()
    {
        Assert.False(new MatchThresholdSettings().ToProfile().AcceptUnknownLengthWhenMissing);

        var on = new MatchThresholdSettings { AcceptUnknownLengthWhenMissing = true };
        Assert.True(on.Validate().IsValid);
        Assert.True(on.ToProfile().AcceptUnknownLengthWhenMissing);
    }

    private Decision Decide(bool option, params Album[] albums) => Spec(option).IsSatisfiedBy(Subject(1024, albums), null!);

    private ConfigurableAcceptableSizeSpecification Spec(bool option)
    {
        var settings = new Mock<IMatchThresholdSettingsReader>();
        settings.Setup(s => s.Current()).Returns(MatchThresholdProfile.LidarrDefaults with { AcceptUnknownLengthWhenMissing = option });
        var config = new NLog.Config.LoggingConfiguration();
        config.AddRuleForAllLevels(_log);
        var logger = new LogFactory { Configuration = config }.GetLogger("test");
        return new ConfigurableAcceptableSizeSpecification(settings.Object, _files.Object, _qualities.Object, logger);
    }

    private void Limits(double? min, double? max) =>
        _qualities.Setup(q => q.Get(It.IsAny<Quality>())).Returns(new QualityDefinition(Quality.FLAC) { MinSize = min, MaxSize = max });

    private void HasFiles(int albumId) =>
        _files.Setup(f => f.GetFilesByAlbum(albumId)).Returns(new List<TrackFile> { new() });

    private static RemoteAlbum Subject(long size, params Album[] albums) => new()
    {
        Artist = new Artist { Path = "/music/Artist" },
        Albums = albums.ToList(),
        Release = new ReleaseInfo { Size = size, Title = "Artist - Album" },
        ParsedAlbumInfo = new ParsedAlbumInfo { Quality = new QualityModel(Quality.FLAC) }
    };

    private static Album Album(int id, int duration) => new()
    {
        Id = id,
        Title = $"Album {id}",
        ForeignAlbumId = $"group-{id}",
        AnyReleaseOk = true,
        AlbumReleases = new List<AlbumRelease>
        {
            new() { Monitored = false, Duration = duration, ForeignReleaseId = $"other-{id}" },
            new() { Monitored = true, Duration = duration, ForeignReleaseId = $"release-{id}" }
        }
    };
}
