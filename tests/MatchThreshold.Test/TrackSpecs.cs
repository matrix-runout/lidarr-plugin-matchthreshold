using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.Parser.Model;

namespace MatchThreshold.Test;

internal static class TrackSpecs
{
    public static Lazy<IEnumerable<IImportDecisionEngineSpecification<LocalTrack>>> None => Of();

    public static Lazy<IEnumerable<IImportDecisionEngineSpecification<LocalTrack>>> Of(params IImportDecisionEngineSpecification<LocalTrack>[] specifications)
    {
        return new Lazy<IEnumerable<IImportDecisionEngineSpecification<LocalTrack>>>(() => specifications);
    }
}
