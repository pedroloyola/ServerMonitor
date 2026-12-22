using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Architecture;
using ServerMonitor.App.Tests.TestSupport;
using ServerMonitor.App.ViewModels;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-66: the remembered welcome-screen choice is one singleton JSON store in its own file next to the other
/// device-local UI preferences, re-rooted under the test root in every isolated composition, written only by the
/// welcome screen's two remembered buttons.
/// </summary>
public sealed class OnboardingDismissalCompositionTests
{
    [Fact]
    public void TheProductionComposition_RegistersTheJsonStore_InItsOwnFile_NextToTheThemeFile()
    {
        var descriptors = IsolatedAppComposition.ProductionDescriptors();

        var store = Assert.Single(descriptors, d => d.ServiceType == typeof(IOnboardingDismissalStore));
        Assert.Equal(typeof(JsonOnboardingDismissalStore), store.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, store.Lifetime);
        var onboarding = Assert.IsType<OnboardingSettingsStorageOptions>(
            Assert.Single(descriptors, d => d.ServiceType == typeof(OnboardingSettingsStorageOptions)).ImplementationInstance).FilePath;
        var theme = Assert.IsType<ThemeSettingsStorageOptions>(
            Assert.Single(descriptors, d => d.ServiceType == typeof(ThemeSettingsStorageOptions)).ImplementationInstance).FilePath;
        Assert.Equal("onboarding-settings.json", Path.GetFileName(onboarding));
        Assert.Equal(Path.GetDirectoryName(theme), Path.GetDirectoryName(onboarding));
        Assert.NotEqual(theme, onboarding);
    }

    [Fact]
    public async Task TheIsolatedComposition_PutsTheFileUnderTheTestRoot_AndTheOnboardingResolves()
    {
        using var composition = new IsolatedAppComposition();
        await using var provider = composition.BuildProvider();

        Assert.Equal(
            Path.Combine(composition.DataDirectory, "onboarding-settings.json"),
            provider.GetRequiredService<OnboardingSettingsStorageOptions>().FilePath);
        var store = Assert.IsType<JsonOnboardingDismissalStore>(provider.GetRequiredService<IOnboardingDismissalStore>());
        Assert.Same(store, provider.GetRequiredService<IOnboardingDismissalStore>());
        Assert.NotNull(provider.GetRequiredService<OnboardingViewModel>());
    }

    [Fact]
    public void OnlyTheOnboarding_DependsOnTheStore()
    {
        var consumers = typeof(OnboardingViewModel).Assembly.GetTypes()
            .Where(type => type.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(IOnboardingDismissalStore))))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal([nameof(OnboardingViewModel)], consumers);
    }

    [Fact]
    public void OnlyNotNowAndThePrimaryButton_ReachTheRememberingPaths()
    {
        // "Not now" -> DismissAndRemember; the primary button -> Advance (which remembers on step 3 only). No other
        // handler, view model or service calls either, and only the view model calls the store's write.
        var view = AppSourceTree.CodeWithoutComments("Controls/OnboardingView.xaml.cs");
        Assert.Matches(@"void OnDismiss\([^)]*\)\s*=>\s*\(DataContext as OnboardingViewModel\)\?\.DismissAndRemember\(\);", view);
        Assert.Matches(@"void OnNext\([^)]*\)\s*=>\s*\(DataContext as OnboardingViewModel\)\?\.Advance\(\);", view);

        var callers = new Dictionary<string, List<string>>();
        foreach (var file in AppSourceTree.Files(".cs"))
        {
            var code = AppSourceTree.CodeWithoutComments(file);
            foreach (var member in new[] { "DismissAndRemember", "Advance", "TryWriteDismissed" })
                // "Advance" is a common name (history generations, SSH stages): only files that touch the onboarding count.
                if (Regex.IsMatch(code, @"\b" + member + @"\(") && (member != "Advance" || code.Contains("Onboarding", StringComparison.Ordinal)))
                    (callers.TryGetValue(member, out var list) ? list : callers[member] = []).Add(file);
        }

        Assert.Equal(["Controls/OnboardingView.xaml.cs", "ViewModels/OnboardingViewModel.cs"], callers["DismissAndRemember"].ToArray());
        Assert.Equal(["Controls/OnboardingView.xaml.cs", "ViewModels/OnboardingViewModel.cs"], callers["Advance"].ToArray());
        Assert.Equal(
            ["Services/IOnboardingDismissalStore.cs", "Services/JsonOnboardingDismissalStore.cs", "ViewModels/OnboardingViewModel.cs"],
            callers["TryWriteDismissed"].ToArray());
    }
}
