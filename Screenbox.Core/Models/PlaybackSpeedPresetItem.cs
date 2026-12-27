using CommunityToolkit.Mvvm.ComponentModel;
using Screenbox.Core.Helpers;

namespace Screenbox.Core.Models;

/// <summary>
/// Represents an editable playback speed preset row in Settings.
/// </summary>
public sealed partial class PlaybackSpeedPresetItem : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDefault))]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial double Value { get; set; }

    [ObservableProperty]
    public partial bool CanMoveUp { get; set; }

    [ObservableProperty]
    public partial bool CanMoveDown { get; set; }

    public bool IsDefault => PlaybackSpeedHelper.AreClose(Value, PlaybackSpeedHelper.DefaultSpeed);

    public string Label => PlaybackSpeedHelper.FormatSpeed(Value);

    public PlaybackSpeedPresetItem(double value)
    {
        Value = value;
    }
}
