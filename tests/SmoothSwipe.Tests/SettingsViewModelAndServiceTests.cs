using System.IO;
using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using SmoothSwipe.Services;
using SmoothSwipe.UI.ViewModels;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class SettingsViewModelAndServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsPath;

    public SettingsViewModelAndServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SmoothSwipeTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup failures
        }
    }

    [Fact]
    public void SettingsService_AtomicSave_WritesCleanlyWithoutTempFile()
    {
        var svc = new SettingsService(_settingsPath);
        var updated = new AppSettings
        {
            GhostModeOpacityPercent = 42,
            ShowOsdNotifications = true,
            FocusSpotlightDimPercent = 75
        };

        svc.Save(updated);

        Assert.True(File.Exists(_settingsPath));
        Assert.False(File.Exists(_settingsPath + ".tmp"));

        var reloaded = new SettingsService(_settingsPath);
        Assert.Equal(42, reloaded.Current.GhostModeOpacityPercent);
        Assert.True(reloaded.Current.ShowOsdNotifications);
        Assert.Equal(75, reloaded.Current.FocusSpotlightDimPercent);
    }

    [Fact]
    public void SettingsViewModel_CategoryAndSearchFilter_FiltersAccurately()
    {
        var svc = new SettingsService(_settingsPath);
        using var coordinator = new GestureCoordinator(svc);
        var vm = new SettingsViewModel(svc, coordinator);

        int total = vm.FilteredBindings.Cast<BindingRowViewModel>().Count();
        Assert.Equal(GestureCatalog.AllTriggers.Count, total);

        vm.SelectedCategory = GestureCategory.TipTaps;
        var tipTaps = vm.FilteredBindings.Cast<BindingRowViewModel>().ToList();
        Assert.Equal(3, tipTaps.Count);
        Assert.All(tipTaps, r => Assert.Equal(GestureCategory.TipTaps, r.Category));

        vm.SelectedCategory = GestureCategory.All;
        vm.SearchQuery = "Brightness";
        var brightnessMatches = vm.FilteredBindings.Cast<BindingRowViewModel>().ToList();
        Assert.Contains(brightnessMatches, r => r.Trigger == GestureTrigger.TopEdgeHorizontalSlide);
    }

    [Fact]
    public void SettingsViewModel_FeelPresetAndManualTweak_UpdatesPresetState()
    {
        var svc = new SettingsService(_settingsPath);
        using var coordinator = new GestureCoordinator(svc);
        var vm = new SettingsViewModel(svc, coordinator);

        vm.ApplyFeelPreset(GestureFeelPreset.Snappy);
        Assert.Equal(GestureFeelPreset.Snappy, vm.FeelPreset);
        Assert.Equal(8, vm.SwipeThresholdPercent);

        vm.SwipeThresholdPercent = 15;
        Assert.Equal(GestureFeelPreset.Custom, vm.FeelPreset);
    }

    [Fact]
    public void SettingsViewModel_AddProfile_StripsExeAndRoundTrips()
    {
        var svc = new SettingsService(_settingsPath);
        using var coordinator = new GestureCoordinator(svc);
        var vm = new SettingsViewModel(svc, coordinator);

        int initialCount = vm.Profiles.Count;
        vm.NewProfileProcess = "notepad.exe";
        vm.NewProfileName = "Notepad";
        vm.AddProfileCommand.Execute(null);

        Assert.Equal(initialCount + 1, vm.Profiles.Count);
        var added = vm.Profiles.Last();
        Assert.Equal("notepad", added.ProcessName);
        Assert.Equal("Notepad", added.DisplayName);

        var built = vm.BuildSettings();
        Assert.Contains(built.AppProfiles, p => p.ProcessName == "notepad" && p.DisplayName == "Notepad");
    }
}
