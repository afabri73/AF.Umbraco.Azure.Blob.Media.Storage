using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Exceptions;
using Umbraco.Cms.Core.Semver;
using Umbraco.Cms.Core.Services;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Reports a fixed Umbraco runtime level to the smoke liveness endpoint under test.
/// </summary>
/// <param name="level">The runtime level to report.</param>
internal sealed class TestRuntimeState(RuntimeLevel level) : IRuntimeState
{
    /// <inheritdoc />
    public RuntimeLevel Level { get; } = level;

    /// <inheritdoc />
    public RuntimeLevelReason Reason => RuntimeLevelReason.Run;

    /// <inheritdoc />
    public BootFailedException? BootFailedException => null;

    /// <inheritdoc />
    public string? CurrentMigrationState => null;

    /// <inheritdoc />
    public string? FinalMigrationState => null;

    /// <inheritdoc />
    public SemVersion SemanticVersion => new(15, 0, 0);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> StartupState => new Dictionary<string, object?>();

    /// <inheritdoc />
    public Version Version => new(15, 0, 0);

    /// <inheritdoc />
    public string VersionComment => string.Empty;

    /// <inheritdoc />
    public void DetermineRuntimeLevel()
    {
    }

    /// <inheritdoc />
    public void Configure(RuntimeLevel level, RuntimeLevelReason reason, Exception? bootFailedException = null)
    {
    }
}
