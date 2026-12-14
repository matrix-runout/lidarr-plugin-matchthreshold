using System.Reflection;
using Moq;
using NLog;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.MediaFiles.TrackImport.Specifications;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Plugins.MatchThreshold;
using Xunit;
using RemovalResult = NzbDrone.Core.Plugins.MatchThreshold.BuiltInMatchSpecificationRemover.RemovalResult;

namespace MatchThreshold.Test;

public class BuiltInMatchSpecificationRemoverTests
{
    private static readonly Logger Logger = LogManager.CreateNullLogger();

    [Fact]
    public void Removes_built_in_check_and_keeps_the_rest()
    {
        var builtIn = new CloseAlbumMatchSpecification(Logger);
        var other = new Mock<IImportDecisionEngineSpecification<LocalAlbumRelease>>().Object;
        var configurable = Configurable();
        var maker = DecisionMaker(builtIn, other, configurable);

        Assert.Equal(RemovalResult.Removed, BuiltInMatchSpecificationRemover.RemoveBuiltIn(maker));

        Assert.Equal(new[] { other, configurable }, AlbumSpecifications(maker));
    }

    [Fact]
    public void Second_run_reports_already_removed()
    {
        var maker = DecisionMaker(new CloseAlbumMatchSpecification(Logger), Configurable());

        BuiltInMatchSpecificationRemover.RemoveBuiltIn(maker);

        Assert.Equal(RemovalResult.AlreadyRemoved, BuiltInMatchSpecificationRemover.RemoveBuiltIn(maker));
    }

    [Fact]
    public void Leaves_built_in_check_when_configurable_one_is_missing()
    {
        var builtIn = new CloseAlbumMatchSpecification(Logger);
        var maker = DecisionMaker(builtIn);

        Assert.Equal(RemovalResult.ConfigurableMissing, BuiltInMatchSpecificationRemover.RemoveBuiltIn(maker));
        Assert.Equal(new[] { builtIn }, AlbumSpecifications(maker));
    }

    [Fact]
    public void Reports_unsupported_decision_maker()
    {
        var other = new Mock<IMakeImportDecision>().Object;

        Assert.Equal(RemovalResult.FieldNotFound, BuiltInMatchSpecificationRemover.RemoveBuiltIn(other));
    }

    [Fact]
    public void Removes_built_in_fewer_tracks_check_and_keeps_the_rest()
    {
        var builtIn = new MoreTracksSpecification(Logger);
        var albumMatch = new CloseAlbumMatchSpecification(Logger);
        var configurable = ConfigurableMoreTracks();
        var maker = DecisionMaker(builtIn, albumMatch, configurable);

        Assert.Equal(RemovalResult.Removed, BuiltInMatchSpecificationRemover.RemoveBuiltInMoreTracks(maker));

        Assert.Equal(new IImportDecisionEngineSpecification<LocalAlbumRelease>[] { albumMatch, configurable }, AlbumSpecifications(maker));
        Assert.Equal(RemovalResult.AlreadyRemoved, BuiltInMatchSpecificationRemover.RemoveBuiltInMoreTracks(maker));
    }

    [Fact]
    public void Leaves_built_in_fewer_tracks_check_when_configurable_one_is_missing()
    {
        var builtIn = new MoreTracksSpecification(Logger);
        var maker = DecisionMaker(builtIn, Configurable());

        Assert.Equal(RemovalResult.ConfigurableMissing, BuiltInMatchSpecificationRemover.RemoveBuiltInMoreTracks(maker));
        Assert.Contains(builtIn, AlbumSpecifications(maker));
    }

    [Fact]
    public void Startup_swaps_both_checks()
    {
        var albumMatch = Configurable();
        var moreTracks = ConfigurableMoreTracks();
        var maker = DecisionMaker(new CloseAlbumMatchSpecification(Logger), new MoreTracksSpecification(Logger), albumMatch, moreTracks);

        new BuiltInMatchSpecificationRemover(new Lazy<IMakeImportDecision>(() => maker), Logger).Handle(new NzbDrone.Core.Lifecycle.ApplicationStartedEvent());

        Assert.Equal(new IImportDecisionEngineSpecification<LocalAlbumRelease>[] { albumMatch, moreTracks }, AlbumSpecifications(maker));
    }

    [Fact]
    public void Startup_still_swaps_the_album_match_check_when_the_fewer_tracks_one_cannot_be()
    {
        var builtInMoreTracks = new MoreTracksSpecification(Logger);
        var albumMatch = Configurable();
        var maker = DecisionMaker(new CloseAlbumMatchSpecification(Logger), builtInMoreTracks, albumMatch);

        new BuiltInMatchSpecificationRemover(new Lazy<IMakeImportDecision>(() => maker), Logger).Handle(new NzbDrone.Core.Lifecycle.ApplicationStartedEvent());

        Assert.Equal(new IImportDecisionEngineSpecification<LocalAlbumRelease>[] { builtInMoreTracks, albumMatch }, AlbumSpecifications(maker));
    }

    private static ConfigurableMoreTracksSpecification ConfigurableMoreTracks()
    {
        return new ConfigurableMoreTracksSpecification(new Mock<IMatchThresholdSettingsReader>().Object, TrackSpecs.None, Logger);
    }

    private static ConfigurableCloseAlbumMatchSpecification Configurable()
    {
        return new ConfigurableCloseAlbumMatchSpecification(new Mock<IMatchThresholdSettingsReader>().Object, new Mock<NzbDrone.Core.MediaFiles.IMediaFileService>().Object, Logger);
    }

    // The real Lidarr class; only the specification lists matter for this test.
    private static ImportDecisionMaker DecisionMaker(params IImportDecisionEngineSpecification<LocalAlbumRelease>[] albumSpecifications)
    {
        return new ImportDecisionMaker(
            new List<IImportDecisionEngineSpecification<LocalTrack>>(),
            albumSpecifications,
            null, null, null, null, null, null, Logger);
    }

    private static List<IImportDecisionEngineSpecification<LocalAlbumRelease>> AlbumSpecifications(ImportDecisionMaker maker)
    {
        var field = typeof(ImportDecisionMaker).GetField(BuiltInMatchSpecificationRemover.FieldName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return ((IEnumerable<IImportDecisionEngineSpecification<LocalAlbumRelease>>)field.GetValue(maker)!).ToList();
    }
}
