using System;
using System.Linq;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Screenbox.Core.Contexts;
using Screenbox.Core.Enums;
using Screenbox.Core.Helpers;
using Screenbox.Core.Messages;
using Screenbox.Core.Services;
using Screenbox.Core.Tests.Helpers;
using Screenbox.Core.ViewModels;

namespace Screenbox.Core.Tests.ViewModels;

[NotInParallel("PlaybackSpeedMessenger")]
public class PlaybackSpeedViewModelTests
{
    private static ServiceProvider CreateProvider(ISettingsStorage storage)
    {
        ServiceCollection services = new();
        ServiceHelpers.PopulateCoreServices(services);
        services.AddLogging();
        services.AddSingleton(storage);
        return services.BuildServiceProvider();
    }

    [Test]
    public async Task PlaybackSession_DefaultRateAndPresets_SynchronizeWithPlayer()
    {
        var storage = new MemorySettingsStorage();
        using var provider = CreateProvider(storage);
        var playerContext = provider.GetRequiredService<PlayerContext>();
        var session = provider.GetRequiredService<PlaybackSessionViewModel>();
        var testPlayer = new TestMediaPlayer();
        playerContext.MediaPlayer = testPlayer;

        try
        {
            await Assert.That(session.PlaybackRate).IsEqualTo(1.0);
            await Assert.That(session.SpeedPresets.SequenceEqual(PlaybackSpeedHelper.DefaultPresets)).IsTrue();

            session.SetPlaybackRateCommand.Execute(2.35);
            await Assert.That(session.PlaybackRate).IsEqualTo(2.35);
            await Assert.That(testPlayer.PlaybackRate).IsEqualTo(2.35);

            session.SetPlaybackRateCommand.Execute(9.0);
            await Assert.That(session.PlaybackRate).IsEqualTo(4.0);
            await Assert.That(testPlayer.PlaybackRate).IsEqualTo(4.0);

            session.SetPlaybackRateCommand.Execute(0.05);
            await Assert.That(session.PlaybackRate).IsEqualTo(0.25);
            await Assert.That(testPlayer.PlaybackRate).IsEqualTo(0.25);

            session.ResetPlaybackRateCommand.Execute(null);
            await Assert.That(session.PlaybackRate).IsEqualTo(1.0);
            await Assert.That(testPlayer.PlaybackRate).IsEqualTo(1.0);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(session);
        }
    }

    [Test]
    public async Task SettingsPageViewModel_PresetCrudValidationPersistenceAndRestoreDefaults()
    {
        var storage = new MemorySettingsStorage();
        using var provider = CreateProvider(storage);
        var settingsVm = provider.GetRequiredService<SettingsPageViewModel>();

        bool added = settingsVm.AddPlaybackSpeedPreset(3.75);
        await Assert.That(added).IsTrue();
        await Assert.That(settingsVm.SpeedPresetError).IsEqualTo(PlaybackSpeedPresetError.None);
        await Assert.That(settingsVm.PlaybackSpeedPresets.Any(p => PlaybackSpeedHelper.AreClose(p.Value, 3.75))).IsTrue();

        // Duplicate rejected
        await Assert.That(settingsVm.AddPlaybackSpeedPreset(3.75)).IsFalse();
        await Assert.That(settingsVm.SpeedPresetError).IsEqualTo(PlaybackSpeedPresetError.Duplicate);

        // Out-of-range rejected
        await Assert.That(settingsVm.AddPlaybackSpeedPreset(4.5)).IsFalse();
        await Assert.That(settingsVm.SpeedPresetError).IsEqualTo(PlaybackSpeedPresetError.InvalidRange);
        await Assert.That(settingsVm.AddPlaybackSpeedPreset(0.1)).IsFalse();
        await Assert.That(settingsVm.SpeedPresetError).IsEqualTo(PlaybackSpeedPresetError.InvalidRange);

        // Edit custom preset
        var addedItem = settingsVm.PlaybackSpeedPresets.Single(p => PlaybackSpeedHelper.AreClose(p.Value, 3.75));
        await Assert.That(settingsVm.UpdatePlaybackSpeedPreset(addedItem, 3.25)).IsTrue();
        await Assert.That(addedItem.Value).IsEqualTo(3.25);

        // Protect 1x from edit and removal
        var defaultItem = settingsVm.PlaybackSpeedPresets.Single(p => p.IsDefault);
        await Assert.That(settingsVm.UpdatePlaybackSpeedPreset(defaultItem, 1.1)).IsFalse();
        await Assert.That(settingsVm.SpeedPresetError).IsEqualTo(PlaybackSpeedPresetError.CannotEditDefault);
        settingsVm.RemovePlaybackSpeedPreset(defaultItem);
        await Assert.That(settingsVm.SpeedPresetError).IsEqualTo(PlaybackSpeedPresetError.CannotRemoveDefault);
        await Assert.That(settingsVm.PlaybackSpeedPresets.Any(p => p.IsDefault)).IsTrue();

        // Reorder custom preset up
        int beforeIndex = settingsVm.PlaybackSpeedPresets.IndexOf(addedItem);
        settingsVm.MovePlaybackSpeedPresetUp(addedItem);
        await Assert.That(settingsVm.PlaybackSpeedPresets.IndexOf(addedItem)).IsEqualTo(beforeIndex - 1);

        // Remove custom preset
        settingsVm.RemovePlaybackSpeedPreset(addedItem);
        await Assert.That(settingsVm.PlaybackSpeedPresets.Any(p => PlaybackSpeedHelper.AreClose(p.Value, 3.25))).IsFalse();

        // Re-add and verify persistence across new context instance (simulating app restart)
        await Assert.That(settingsVm.AddPlaybackSpeedPreset(2.35)).IsTrue();
        var restartedContext = new PlaybackSettingsContext(storage);
        var persisted = restartedContext.GetPlaybackSpeedPresets();
        await Assert.That(persisted.Any(v => PlaybackSpeedHelper.AreClose(v, 2.35))).IsTrue();
        await Assert.That(persisted.Any(v => PlaybackSpeedHelper.AreClose(v, 1.0))).IsTrue();

        // Restore defaults
        settingsVm.RestoreDefaultSpeedPresets();
        var restoredValues = settingsVm.PlaybackSpeedPresets.Select(p => p.Value).ToArray();
        await Assert.That(restoredValues.SequenceEqual(PlaybackSpeedHelper.DefaultPresets)).IsTrue();
        await Assert.That(new PlaybackSettingsContext(storage).GetPlaybackSpeedPresets().SequenceEqual(PlaybackSpeedHelper.DefaultPresets)).IsTrue();
    }

    [Test]
    public async Task ChangePlaybackRateRequestMessage_UpdatesSingleSourceOfTruth()
    {
        var storage = new MemorySettingsStorage();
        using var provider = CreateProvider(storage);
        var playerContext = provider.GetRequiredService<PlayerContext>();
        var session = provider.GetRequiredService<PlaybackSessionViewModel>();
        var testPlayer = new TestMediaPlayer();
        playerContext.MediaPlayer = testPlayer;

        try
        {
            double replied = WeakReferenceMessenger.Default.Send(new ChangePlaybackRateRequestMessage(2.75));
            await Assert.That(replied).IsEqualTo(2.75);
            await Assert.That(session.PlaybackRate).IsEqualTo(2.75);
            await Assert.That(testPlayer.PlaybackRate).IsEqualTo(2.75);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(session);
        }
    }

    [Test]
    public async Task SettingsPresetChanges_SynchronizeLiveWithPlaybackSession()
    {
        var storage = new MemorySettingsStorage();
        using var provider = CreateProvider(storage);
        var session = provider.GetRequiredService<PlaybackSessionViewModel>();
        var settingsVm = provider.GetRequiredService<SettingsPageViewModel>();

        try
        {
            await Assert.That(settingsVm.AddPlaybackSpeedPreset(2.8)).IsTrue();
            await Assert.That(session.SpeedPresets.Any(v => PlaybackSpeedHelper.AreClose(v, 2.8))).IsTrue();
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(session);
        }
    }

    [Test]
    public async Task SortSpeedPresetsAscending_ReordersAndPersists()
    {
        var storage = new MemorySettingsStorage();
        using var provider = CreateProvider(storage);
        var settingsVm = provider.GetRequiredService<SettingsPageViewModel>();

        settingsVm.PlaybackSettings.SetPlaybackSpeedPresets(new[] { 3.0, 1.0, 0.5, 2.25 });
        settingsVm.PlaybackSpeedPresets.Clear();
        foreach (double v in settingsVm.PlaybackSettings.GetPlaybackSpeedPresets())
        {
            settingsVm.PlaybackSpeedPresets.Add(new Screenbox.Core.Models.PlaybackSpeedPresetItem(v));
        }

        settingsVm.SortSpeedPresetsAscendingCommand.Execute(null);
        double[] expected = [0.5, 1.0, 2.25, 3.0];
        await Assert.That(settingsVm.PlaybackSpeedPresets.Select(static p => p.Value).SequenceEqual(expected)).IsTrue();
        await Assert.That(new PlaybackSettingsContext(storage).GetPlaybackSpeedPresets().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task RememberPlaybackSpeed_RestoresLastRateOnNewSession()
    {
        var storage = new MemorySettingsStorage();
        var settings = new PlaybackSettingsContext(storage)
        {
            RememberPlaybackSpeed = true,
            LastPlaybackRate = 1.75,
        };

        using var provider = CreateProvider(storage);
        var session = provider.GetRequiredService<PlaybackSessionViewModel>();
        try
        {
            await Assert.That(session.PlaybackRate).IsEqualTo(1.75);
            session.SetPlaybackRateCommand.Execute(2.25);
            await Assert.That(new PlaybackSettingsContext(storage).LastPlaybackRate).IsEqualTo(2.25);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(session);
        }
    }

    [Test]
    public async Task PlaybackSession_EqualizerVideoAdjustmentsAndAbLoop_SynchronizeWithPlayer()
    {
        var storage = new MemorySettingsStorage();
        using var provider = CreateProvider(storage);
        var playerContext = provider.GetRequiredService<PlayerContext>();
        var session = provider.GetRequiredService<PlaybackSessionViewModel>();
        var testPlayer = new TestMediaPlayer();
        playerContext.MediaPlayer = testPlayer;

        try
        {
            // Equalizer
            session.EqualizerEnabled = true;
            session.SetEqualizerBand(0, 6.0);
            await Assert.That(testPlayer.LastEqualizerEnabled).IsTrue();
            await Assert.That(testPlayer.LastEqualizerBands[0]).IsEqualTo(6.0f);
            session.ResetEqualizerCommand.Execute(null);
            await Assert.That(testPlayer.LastEqualizerBands[0]).IsEqualTo(0.0f);

            // Video adjustments
            session.VideoBrightness = 1.4;
            await Assert.That(testPlayer.LastVideoAdjustments.IsEnabled).IsTrue();
            await Assert.That(testPlayer.LastVideoAdjustments.Brightness).IsEqualTo(1.4f);
            session.ResetVideoAdjustmentsCommand.Execute(null);
            await Assert.That(testPlayer.LastVideoAdjustments.IsEnabled).IsFalse();
            await Assert.That(session.VideoBrightness).IsEqualTo(1.0);

            // Audio output device
            session.SelectedAudioDeviceId = "device-1";
            await Assert.That(testPlayer.AudioDeviceId).IsEqualTo("device-1");

            // A-B loop wrap-around
            testPlayer.Position = TimeSpan.FromSeconds(10);
            session.SetLoopPointACommand.Execute(null);
            testPlayer.Position = TimeSpan.FromSeconds(20);
            session.SetLoopPointBCommand.Execute(null);
            await Assert.That(session.IsAbLoopActive).IsTrue();

            testPlayer.RaisePositionChanged(TimeSpan.FromSeconds(21));
            await Assert.That(testPlayer.Position).IsEqualTo(TimeSpan.FromSeconds(10));

            session.ClearAbLoopCommand.Execute(null);
            await Assert.That(session.IsAbLoopActive).IsFalse();
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(session);
        }
    }
}
