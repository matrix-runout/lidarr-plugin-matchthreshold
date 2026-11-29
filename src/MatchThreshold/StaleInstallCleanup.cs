using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NLog;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Messaging.Events;

namespace NzbDrone.Core.Plugins.MatchThreshold;

/// <summary>
/// Lidarr installs a plugin into plugins/&lt;owner&gt;/&lt;repo&gt;, taking the owner from the release URL, and loads every
/// plugin folder it finds. When this repository moved to a new owner, the next update landed in a new folder and
/// left the previous install in place, so Lidarr loaded two copies. On startup, this removes copies of this plugin
/// that sit under a different owner and are no newer than the running copy.
/// </summary>
public class StaleInstallCleanup : IHandle<ApplicationStartedEvent>
{
    internal const string PluginFolderName = "lidarr-plugin-matchthreshold";
    internal const string AssemblyFileName = "Lidarr.Plugin.MatchThreshold.dll";

    private readonly IAppFolderInfo _appFolderInfo;
    private readonly Logger _logger;

    public StaleInstallCleanup(IAppFolderInfo appFolderInfo, Logger logger)
    {
        _appFolderInfo = appFolderInfo;
        _logger = logger;
    }

    public void Handle(ApplicationStartedEvent message)
    {
        try
        {
            var pluginRoot = _appFolderInfo.GetPluginPath();
            var ownVersion = typeof(StaleInstallCleanup).Assembly.GetName().Version;

            foreach (var folder in FindStaleCopies(pluginRoot, MatchThresholdPlugin.RepositoryOwner, ownVersion))
            {
                Directory.Delete(folder, true);
                _logger.Warn("Removed an older copy of the Match Threshold plugin at {0}. It was left behind when the plugin's GitHub repository moved. Restart Lidarr to finish removing it.", folder);

                var ownerFolder = Path.GetDirectoryName(folder);
                if (ownerFolder != null && Directory.Exists(ownerFolder) && Directory.GetFileSystemEntries(ownerFolder).Length == 0)
                {
                    Directory.Delete(ownerFolder);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Couldn't check for an older copy of the Match Threshold plugin. If System > Plugins lists Match Threshold twice, uninstall both and install from {0}.", MatchThresholdPlugin.RepositoryUrl);
        }
    }

    /// <summary>
    /// Returns plugins/&lt;other owner&gt;/lidarr-plugin-matchthreshold folders that hold an older or equal build of this
    /// plugin. The running copy's own folder is skipped, and so is the whole check unless the running copy is
    /// installed where expected.
    /// </summary>
    internal static List<string> FindStaleCopies(string? pluginRoot, string ownOwner, Version? ownVersion, Func<string, Version?>? readVersion = null)
    {
        readVersion ??= ReadVersion;

        var stale = new List<string>();

        if (string.IsNullOrWhiteSpace(pluginRoot) || !Directory.Exists(pluginRoot) || ownVersion == null)
        {
            return stale;
        }

        if (!File.Exists(Path.Combine(pluginRoot, ownOwner, PluginFolderName, AssemblyFileName)))
        {
            return stale;
        }

        foreach (var ownerFolder in Directory.GetDirectories(pluginRoot))
        {
            if (string.Equals(Path.GetFileName(ownerFolder), ownOwner, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var candidate = Path.Combine(ownerFolder, PluginFolderName);
            var assemblyPath = Path.Combine(candidate, AssemblyFileName);
            var version = File.Exists(assemblyPath) ? readVersion(assemblyPath) : null;

            if (version != null && version.Major == ownVersion.Major && version <= ownVersion)
            {
                stale.Add(candidate);
            }
        }

        return stale;
    }

    private static Version? ReadVersion(string assemblyPath)
    {
        try
        {
            // reads the version from the file's metadata without loading the assembly
            return AssemblyName.GetAssemblyName(assemblyPath).Version;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
