using NzbDrone.Core.Plugins.MatchThreshold;
using Xunit;

namespace MatchThreshold.Test;

public sealed class StaleInstallCleanupTests : IDisposable
{
    private static readonly Version Running = new(1, 0, 0, 10);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "matchthreshold-plugins-test-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, Version> _versions = new(StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private string Install(string owner, Version version)
    {
        var folder = Path.Combine(_root, owner, StaleInstallCleanup.PluginFolderName);
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, StaleInstallCleanup.AssemblyFileName);
        File.WriteAllText(dll, "");
        _versions[dll] = version;
        return folder;
    }

    private List<string> Find(string owner = MatchThresholdPlugin.RepositoryOwner) =>
        StaleInstallCleanup.FindStaleCopies(_root, owner, Running, path => _versions.TryGetValue(path, out var v) ? v : null);

    [Fact]
    public void Finds_an_older_build_under_the_previous_owner()
    {
        Install(MatchThresholdPlugin.RepositoryOwner, Running);
        var old = Install("previous-owner", new Version(1, 0, 0, 6));

        Assert.Equal(new[] { old }, Find());
    }

    [Fact]
    public void Finds_an_equal_build_under_the_previous_owner()
    {
        Install(MatchThresholdPlugin.RepositoryOwner, Running);
        var old = Install("previous-owner", Running);

        Assert.Equal(new[] { old }, Find());
    }

    [Fact]
    public void Leaves_a_newer_build_under_another_owner_alone()
    {
        Install(MatchThresholdPlugin.RepositoryOwner, Running);
        Install("someone-else", new Version(1, 0, 0, 200));

        Assert.Empty(Find());
    }

    [Fact]
    public void Leaves_a_build_from_another_major_version_alone()
    {
        Install(MatchThresholdPlugin.RepositoryOwner, Running);
        Install("someone-else", new Version(0, 9, 0, 1));

        Assert.Empty(Find());
    }

    [Fact]
    public void Does_nothing_when_the_running_copy_is_not_installed_under_its_own_owner()
    {
        // a local build, or a copy installed from somewhere unexpected, must not delete the only working install
        Install("previous-owner", new Version(1, 0, 0, 6));

        Assert.Empty(Find());
    }

    [Fact]
    public void Never_returns_the_running_copys_own_folder()
    {
        Install(MatchThresholdPlugin.RepositoryOwner, Running);

        Assert.Empty(Find());
    }

    [Fact]
    public void Ignores_other_plugins_and_owner_folders_without_this_plugin()
    {
        Install(MatchThresholdPlugin.RepositoryOwner, Running);
        Directory.CreateDirectory(Path.Combine(_root, "previous-owner", "Lidarr.Plugin.Deezer"));
        Directory.CreateDirectory(Path.Combine(_root, "empty-owner"));

        Assert.Empty(Find());
    }

    [Fact]
    public void Skips_a_copy_whose_version_cannot_be_read()
    {
        Install(MatchThresholdPlugin.RepositoryOwner, Running);
        var unreadable = Install("previous-owner", new Version(1, 0, 0, 6));
        _versions.Remove(Path.Combine(unreadable, StaleInstallCleanup.AssemblyFileName));

        Assert.Empty(Find());
    }

    [Fact]
    public void Returns_nothing_when_the_plugin_folder_does_not_exist()
    {
        Assert.Empty(StaleInstallCleanup.FindStaleCopies(Path.Combine(_root, "missing"), MatchThresholdPlugin.RepositoryOwner, Running));
    }
}
