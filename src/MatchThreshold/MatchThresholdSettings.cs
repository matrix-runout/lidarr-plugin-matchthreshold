using System;
using System.Linq.Expressions;
using FluentValidation;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Extras.Metadata;
using NzbDrone.Core.ThingiProvider;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Plugins.MatchThreshold;

/// <summary>
/// Settings shown under Settings > Metadata > Match Threshold.
/// Values are minimum match percentages, the same numbers Lidarr prints in its rejection messages.
///
/// Two sets: one for downloads of albums that have no files yet, one for downloads that would replace
/// files already in the library. The first two property names predate the split and are kept so saved
/// settings carry over.
/// </summary>
public class MatchThresholdSettings : IProviderConfig
{
    public const int LidarrAlbumMatchMinimum = 80;
    public const int LidarrTrackMatchMinimum = 60;

    // Floors. Below about 60% an album match is a different album that shares the artist; below about 40% a track
    // match is a different song. Lower values can't be saved, and older saved values are raised to these.
    public const int AlbumMatchFloor = 60;
    public const int TrackMatchFloor = 40;

    // How many tracks a higher-quality release may be short by, when that option is on.
    public const int DefaultMaxTracksLost = 2;
    public const int MaxTracksLostCeiling = 99;

    // Per-field warnings are one line each so the dialog stays compact; the full risk is on the checkbox.
    internal const string MissingAlbumFieldWarning = "Lower values can import the wrong release. Also applies to library rescans.";
    internal const string MissingTrackFieldWarning = "Lower values can import the wrong version of a track.";
    internal const string ReplacingAlbumFieldWarning = "Lower values let a wrong release replace files you have.";
    internal const string ReplacingTrackFieldWarning = "Lower values let a wrong version replace a track you have.";

    internal const string FewerTracksFieldWarning = "The tracks the new release doesn't have are removed from your library.";

    // Shown when saving. Lidarr lists each one under its field, so they're short too.
    internal const string BelowDefaultWarning = "Below Lidarr's default. Check Activity > History after imports.";
    internal const string AlbumFarBelowDefaultWarning = "Below 70%, albums that differ in title, year, track count and country can import. Expect wrong imports.";
    internal const string ReplacingLooserThanMissingWarning = "Looser than missing albums. A bad replacement removes music you had.";

    private static readonly MatchThresholdSettingsValidator Validator = new();

    [FieldDefinition(0, Label = "Missing albums: minimum album match (%)", Type = FieldType.Number, Section = MetadataSectionType.Metadata, HelpText = "For albums with no files yet. Lidarr's default is 80, lowest allowed is 60.", HelpTextWarning = MissingAlbumFieldWarning)]
    public int AlbumMatchMinimum { get; set; } = LidarrAlbumMatchMinimum;

    [FieldDefinition(1, Label = "Missing albums: minimum track match (%)", Type = FieldType.Number, Section = MetadataSectionType.Metadata, HelpText = "For albums with no files yet. Lidarr's default is 60, lowest allowed is 40.", HelpTextWarning = MissingTrackFieldWarning)]
    public int TrackMatchMinimum { get; set; } = LidarrTrackMatchMinimum;

    [FieldDefinition(2, Label = "Replacing files: minimum album match (%)", Type = FieldType.Number, Section = MetadataSectionType.Metadata, HelpText = "For albums that already have files, such as upgrades. Lidarr's default is 80, lowest allowed is 60.", HelpTextWarning = ReplacingAlbumFieldWarning)]
    public int ReplacingAlbumMatchMinimum { get; set; } = LidarrAlbumMatchMinimum;

    [FieldDefinition(3, Label = "Replacing files: minimum track match (%)", Type = FieldType.Number, Section = MetadataSectionType.Metadata, HelpText = "For albums that already have files. Lidarr's default is 60, lowest allowed is 40.", HelpTextWarning = ReplacingTrackFieldWarning)]
    public int ReplacingTrackMatchMinimum { get; set; } = LidarrTrackMatchMinimum;

    [FieldDefinition(4, Label = "Fewer tracks: allow for a quality upgrade", Type = FieldType.Checkbox, Section = MetadataSectionType.Metadata, HelpText = "Lets a download replace a different release that has more tracks, when no new file is a lower quality than any file you have and the worst new file beats your worst file. Lidarr rejects these with \"Has fewer tracks than existing release\".", HelpTextWarning = FewerTracksFieldWarning)]
    public bool AllowFewerTracksForQualityUpgrade { get; set; }

    [FieldDefinition(5, Label = "Fewer tracks: most tracks to give up", Type = FieldType.Number, Section = MetadataSectionType.Metadata, HelpText = "Used with the option above. A download that is short by more tracks than this is still rejected. Default is 2.")]
    public int MaxTracksLost { get; set; } = DefaultMaxTracksLost;

    [FieldDefinition(6, Label = "Unknown album length: accept for missing albums", Type = FieldType.Checkbox, Section = MetadataSectionType.Metadata, HelpText = "For albums with no track lengths in MusicBrainz, which Lidarr rejects with \"Album duration is 0\". Accepts releases without a size check when the album has no files, and always rejects them when it has files.")]
    public bool AcceptUnknownLengthWhenMissing { get; set; }

    [FieldDefinition(7, Label = "Backed up and accept data-loss risk", Type = FieldType.Checkbox, Section = MetadataSectionType.Metadata, HelpText = AcknowledgementText, HelpTextWarning = AcknowledgementWarning)]
    public bool AcknowledgeDataLossRisk { get; set; }

    internal const string AcknowledgementText =
        "I have a current backup of my music and Lidarr database, and accept that lower values and the fewer-tracks option can import wrong releases and replace or remove files I have.";

    internal const string AcknowledgementWarning =
        "Required for values below 80% album or 60% track, and for the fewer-tracks option. Until ticked, Lidarr's defaults are used.";

    internal const string AcknowledgementRequiredError =
        "Tick \"Backed up and accept data-loss risk\" to save values below 80% album or 60% track, or the fewer-tracks option.";

    /// <summary>True when any minimum is below Lidarr's built-in value, which is what can cause data loss.</summary>
    public bool LowersAnyThreshold() =>
        AlbumMatchMinimum < LidarrAlbumMatchMinimum ||
        TrackMatchMinimum < LidarrTrackMatchMinimum ||
        ReplacingAlbumMatchMinimum < LidarrAlbumMatchMinimum ||
        ReplacingTrackMatchMinimum < LidarrTrackMatchMinimum;

    /// <summary>True when any setting loosens a Lidarr check, so the acknowledgement is required.</summary>
    public bool NeedsAcknowledgement() => LowersAnyThreshold() || AllowFewerTracksForQualityUpgrade;

    /// <summary>
    /// The thresholds imports use. Without the acknowledgement, each minimum is raised to at least
    /// Lidarr's default, so settings saved before the checkbox existed can't lower anything.
    /// The fewer-tracks option is off without it too.
    /// </summary>
    public MatchThresholdProfile ToProfile()
    {
        var album = Effective(AlbumMatchMinimum, LidarrAlbumMatchMinimum);
        var track = Effective(TrackMatchMinimum, LidarrTrackMatchMinimum);
        var replacingAlbum = Effective(ReplacingAlbumMatchMinimum, LidarrAlbumMatchMinimum);
        var replacingTrack = Effective(ReplacingTrackMatchMinimum, LidarrTrackMatchMinimum);

        return new MatchThresholdProfile(
            MatchThresholds.FromPercentages(album, track),
            MatchThresholds.FromPercentages(replacingAlbum, replacingTrack))
        {
            FewerTracks = AcknowledgeDataLossRisk && AllowFewerTracksForQualityUpgrade
                ? FewerTracksPolicy.AllowUpTo(MaxTracksLost)
                : FewerTracksPolicy.LidarrDefault,

            // No acknowledgement needed: it only loosens the check for albums that have no files to lose.
            AcceptUnknownLengthWhenMissing = AcceptUnknownLengthWhenMissing
        };
    }

    private int Effective(int value, int lidarrDefault)
    {
        return AcknowledgeDataLossRisk ? value : Math.Max(value, lidarrDefault);
    }

    public NzbDroneValidationResult Validate() => new(Validator.Validate(this));
}

public class MatchThresholdSettingsValidator : AbstractValidator<MatchThresholdSettings>
{
    public MatchThresholdSettingsValidator()
    {
        Range(c => c.AlbumMatchMinimum, MatchThresholdSettings.AlbumMatchFloor);
        Range(c => c.TrackMatchMinimum, MatchThresholdSettings.TrackMatchFloor);
        Range(c => c.ReplacingAlbumMatchMinimum, MatchThresholdSettings.AlbumMatchFloor);
        Range(c => c.ReplacingTrackMatchMinimum, MatchThresholdSettings.TrackMatchFloor);

        RuleFor(c => c.MaxTracksLost)
            .InclusiveBetween(1, MatchThresholdSettings.MaxTracksLostCeiling)
            .When(c => c.AllowFewerTracksForQualityUpgrade)
            .WithMessage($"Must be between 1 and {MatchThresholdSettings.MaxTracksLostCeiling}");

        // An error, not a warning: lowered values can't be saved without the acknowledgement.
        RuleFor(c => c.AcknowledgeDataLossRisk)
            .Equal(true)
            .When(c => c.NeedsAcknowledgement())
            .WithMessage(MatchThresholdSettings.AcknowledgementRequiredError);

        // Warnings, not errors: Lidarr shows them when saving and saves only after Save is clicked again.
        // At most one per field, and none on a value that already failed the range check.
        AlbumWarning(c => c.AlbumMatchMinimum);
        TrackWarning(c => c.TrackMatchMinimum);
        AlbumWarning(c => c.ReplacingAlbumMatchMinimum);
        TrackWarning(c => c.ReplacingTrackMatchMinimum);

        RuleFor(c => c.ReplacingAlbumMatchMinimum)
            .Must((c, v) => v >= c.AlbumMatchMinimum && c.ReplacingTrackMatchMinimum >= c.TrackMatchMinimum)
            .When(c => InRange(c.ReplacingAlbumMatchMinimum, MatchThresholdSettings.AlbumMatchFloor))
            .WithMessage(MatchThresholdSettings.ReplacingLooserThanMissingWarning)
            .AsWarning();
    }

    private static bool InRange(int value, int floor) => value >= floor && value <= 100;

    private void Range(Expression<Func<MatchThresholdSettings, int>> field, int floor)
    {
        RuleFor(field).InclusiveBetween(floor, 100).WithMessage($"Must be between {floor} and 100");
    }

    private void AlbumWarning(Expression<Func<MatchThresholdSettings, int>> field)
    {
        var value = field.Compile();
        RuleFor(field)
            .GreaterThanOrEqualTo(70)
            .When(c => InRange(value(c), MatchThresholdSettings.AlbumMatchFloor))
            .WithMessage(MatchThresholdSettings.AlbumFarBelowDefaultWarning)
            .AsWarning();
        RuleFor(field)
            .GreaterThanOrEqualTo(MatchThresholdSettings.LidarrAlbumMatchMinimum)
            .When(c => value(c) >= 70)
            .WithMessage(MatchThresholdSettings.BelowDefaultWarning)
            .AsWarning();
    }

    private void TrackWarning(Expression<Func<MatchThresholdSettings, int>> field)
    {
        var value = field.Compile();
        RuleFor(field)
            .GreaterThanOrEqualTo(MatchThresholdSettings.LidarrTrackMatchMinimum)
            .When(c => InRange(value(c), MatchThresholdSettings.TrackMatchFloor))
            .WithMessage(MatchThresholdSettings.BelowDefaultWarning)
            .AsWarning();
    }
}

/// <summary>
/// The two threshold sets, plus the fewer-tracks and unknown-length policies. When the sets are equal, the album-match check
/// skips looking up the album's existing files.
/// </summary>
public sealed record MatchThresholdProfile(MatchThresholds MissingAlbum, MatchThresholds Replacing)
{
    public FewerTracksPolicy FewerTracks { get; init; } = FewerTracksPolicy.LidarrDefault;

    /// <summary>Accept releases of albums with no known length when the album has no files, and reject them when it has.</summary>
    public bool AcceptUnknownLengthWhenMissing { get; init; }

    public static readonly MatchThresholdProfile LidarrDefaults = new(MatchThresholds.LidarrDefaults, MatchThresholds.LidarrDefaults);

    public bool SetsDiffer => MissingAlbum != Replacing;

    /// <summary>The stricter value of each pair, used when the album's existing files can't be checked.</summary>
    public MatchThresholds Strictest => new(
        Math.Min(MissingAlbum.AlbumDistance, Replacing.AlbumDistance),
        Math.Min(MissingAlbum.TrackDistance, Replacing.TrackDistance));
}

/// <summary>
/// Whether a download with fewer tracks than the files the album has may replace them when it is a
/// quality upgrade, and how many tracks it may be short by. Lidarr's own behavior is to never allow it.
/// </summary>
public sealed record FewerTracksPolicy(bool AllowForQualityUpgrade, int MaxTracksLost)
{
    public static readonly FewerTracksPolicy LidarrDefault = new(false, 0);

    // Clamped so a hand-edited saved value can't remove the cap.
    public static FewerTracksPolicy AllowUpTo(int maxTracksLost) =>
        new(true, Math.Clamp(maxTracksLost, 1, MatchThresholdSettings.MaxTracksLostCeiling));
}

/// <summary>
/// Maximum allowed distances, in Lidarr's internal form: 0.20 distance is an 80% match.
/// </summary>
public sealed record MatchThresholds(double AlbumDistance, double TrackDistance)
{
    public static readonly MatchThresholds LidarrDefaults = FromPercentages(
        MatchThresholdSettings.LidarrAlbumMatchMinimum,
        MatchThresholdSettings.LidarrTrackMatchMinimum);

    public static MatchThresholds FromPercentages(int albumMatchMinimum, int trackMatchMinimum)
    {
        return new MatchThresholds(
            ToDistance(albumMatchMinimum, MatchThresholdSettings.AlbumMatchFloor),
            ToDistance(trackMatchMinimum, MatchThresholdSettings.TrackMatchFloor));
    }

    private static double ToDistance(int percent, int floor)
    {
        // Clamped so a value saved before the floors existed can't go below them.
        // (100 - percent) / 100.0 gives exactly 0.2 for 80, matching Lidarr's constant;
        // 1.0 - 0.8 would give 0.19999999999999996 and reject a match Lidarr accepts.
        return (100 - Math.Clamp(percent, floor, 100)) / 100.0;
    }
}
