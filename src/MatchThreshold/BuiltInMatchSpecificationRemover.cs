using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NLog;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.MediaFiles.TrackImport.Specifications;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Plugins.MatchThreshold;

/// <summary>
/// Removes Lidarr's hardcoded CloseAlbumMatchSpecification and MoreTracksSpecification from the import
/// decision maker at startup.
///
/// Lidarr has no way to unregister a built-in check, and every check in the list must pass, so a
/// configurable copy alone can only make imports stricter. ImportDecisionMaker is a container singleton
/// that keeps its checks in a private field; replacing that field's contents once, before any import
/// runs, leaves each configurable copy as the only check of its kind.
///
/// The two checks are swapped independently. If Lidarr renames the field or a class, that check is not
/// removed and an error is logged. Imports then keep working with Lidarr's built-in behavior for it.
/// </summary>
public class BuiltInMatchSpecificationRemover : IHandle<ApplicationStartedEvent>
{
    internal const string FieldName = "_albumSpecifications";

    private readonly Lazy<IMakeImportDecision> _importDecisionMaker;
    private readonly Logger _logger;

    public BuiltInMatchSpecificationRemover(Lazy<IMakeImportDecision> importDecisionMaker, Logger logger)
    {
        _importDecisionMaker = importDecisionMaker;
        _logger = logger;
    }

    public void Handle(ApplicationStartedEvent message)
    {
        Swap("album match check", "imports use the built-in 80% threshold", RemoveBuiltIn);
        Swap("fewer-tracks check", "releases with fewer tracks are always rejected", RemoveBuiltInMoreTracks);
    }

    private void Swap(string check, string fallback, Func<IMakeImportDecision, RemovalResult> remove)
    {
        try
        {
            var result = remove(_importDecisionMaker.Value);
            switch (result)
            {
                case RemovalResult.Removed:
                    _logger.Info("Match Threshold: replaced Lidarr's built-in {0} with the configurable one", check);
                    break;
                case RemovalResult.AlreadyRemoved:
                    _logger.Debug("Match Threshold: built-in {0} was already removed", check);
                    break;
                case RemovalResult.ConfigurableMissing:
                    _logger.Error("Match Threshold: the configurable {0} is not registered, so Lidarr's built-in check was left in place", check);
                    break;
                default:
                    _logger.Error("Match Threshold: could not find Lidarr's import checks ({0}) to replace the {1}. This Lidarr version is not supported; {2}.", result, check, fallback);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Match Threshold: failed to replace the built-in {0}; {1}", check, fallback);
        }
    }

    internal static RemovalResult RemoveBuiltIn(IMakeImportDecision decisionMaker) =>
        Replace<CloseAlbumMatchSpecification, ConfigurableCloseAlbumMatchSpecification>(decisionMaker);

    internal static RemovalResult RemoveBuiltInMoreTracks(IMakeImportDecision decisionMaker) =>
        Replace<MoreTracksSpecification, ConfigurableMoreTracksSpecification>(decisionMaker);

    private static RemovalResult Replace<TBuiltIn, TConfigurable>(IMakeImportDecision decisionMaker)
    {
        var field = decisionMaker.GetType().GetField(FieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null || !typeof(IEnumerable<IImportDecisionEngineSpecification<LocalAlbumRelease>>).IsAssignableFrom(field.FieldType))
        {
            return RemovalResult.FieldNotFound;
        }

        if (field.GetValue(decisionMaker) is not IEnumerable<IImportDecisionEngineSpecification<LocalAlbumRelease>> current)
        {
            return RemovalResult.FieldNotFound;
        }

        // Materialize once: the container may hand over a lazy enumerable that builds new instances.
        var specifications = current.ToList();

        if (!specifications.Any(s => s is TConfigurable))
        {
            // Never remove a built-in check without its replacement; that would disable the check entirely.
            return RemovalResult.ConfigurableMissing;
        }

        if (!specifications.Any(s => s is TBuiltIn))
        {
            return RemovalResult.AlreadyRemoved;
        }

        var replaced = specifications.Where(s => s is not TBuiltIn).ToArray();
        field.SetValue(decisionMaker, replaced);
        return RemovalResult.Removed;
    }

    internal enum RemovalResult
    {
        Removed,
        AlreadyRemoved,
        ConfigurableMissing,
        FieldNotFound
    }
}
