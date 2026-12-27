using System;
using Screenbox.Core.ViewModels;

namespace Screenbox.Core.Models;

/// <summary>
/// Represents an in-progress media item shown in the Home page Continue Watching row.
/// </summary>
public sealed class ContinueWatchingItem
{
    public MediaViewModel Media { get; }
    public TimeSpan Position { get; }
    public TimeSpan Duration => Media.Duration;
    public double ProgressPercent => Duration > TimeSpan.Zero
        ? Math.Clamp(Position.TotalMilliseconds / Duration.TotalMilliseconds * 100.0, 0.0, 100.0)
        : 0.0;
    public TimeSpan Remaining => Duration > Position ? Duration - Position : TimeSpan.Zero;

    public ContinueWatchingItem(MediaViewModel media, TimeSpan position)
    {
        Media = media;
        Position = position;
    }
}
