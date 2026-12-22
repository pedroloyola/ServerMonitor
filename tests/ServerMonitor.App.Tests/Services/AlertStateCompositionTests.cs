using Microsoft.Extensions.DependencyInjection;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.TestSupport;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-16: the last notified problem per server is one singleton JSON store in its own file next to the other
/// device-local files, re-rooted under the test root in every isolated composition, and used only by the alert
/// coordinator.
/// </summary>
public sealed class AlertStateCompositionTests
{
    [Fact]
    public void TheProductionComposition_RegistersTheJsonStore_InItsOwnFile_NextToTheThemeFile()
    {
        var descriptors = IsolatedAppComposition.ProductionDescriptors();

        var store = Assert.Single(descriptors, d => d.ServiceType == typeof(IAlertStateStore));
        Assert.Equal(typeof(JsonAlertStateStore), store.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, store.Lifetime);
        var alertState = Assert.IsType<AlertStateStorageOptions>(
            Assert.Single(descriptors, d => d.ServiceType == typeof(AlertStateStorageOptions)).ImplementationInstance).FilePath;
        var theme = Assert.IsType<ThemeSettingsStorageOptions>(
            Assert.Single(descriptors, d => d.ServiceType == typeof(ThemeSettingsStorageOptions)).ImplementationInstance).FilePath;
        Assert.Equal("alert-state.json", Path.GetFileName(alertState));
        Assert.Equal(Path.GetDirectoryName(theme), Path.GetDirectoryName(alertState));
    }

    [Fact]
    public async Task TheIsolatedComposition_PutsTheFileUnderTheTestRoot_AndTheCoordinatorResolves()
    {
        using var composition = new IsolatedAppComposition();
        await using var provider = composition.BuildProvider();

        Assert.Equal(
            Path.Combine(composition.DataDirectory, "alert-state.json"),
            provider.GetRequiredService<AlertStateStorageOptions>().FilePath);
        var store = Assert.IsType<JsonAlertStateStore>(provider.GetRequiredService<IAlertStateStore>());
        Assert.Same(store, provider.GetRequiredService<IAlertStateStore>());
        Assert.NotNull(provider.GetRequiredService<ServerAlertCoordinator>());
    }

    [Fact]
    public void OnlyTheAlertCoordinator_DependsOnTheStore()
    {
        var consumers = typeof(ServerAlertCoordinator).Assembly.GetTypes()
            .Where(type => type.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(IAlertStateStore))))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal([nameof(ServerAlertCoordinator)], consumers);
    }
}
