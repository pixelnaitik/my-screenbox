using CommunityToolkit.Mvvm.DependencyInjection;
using Screenbox.Core.ViewModels;
using Windows.UI.Xaml.Controls;

namespace Screenbox.Controls;

public sealed partial class VideoAdjustmentsControl : UserControl
{
    internal PlaybackSessionViewModel PlaybackSession { get; }

    public VideoAdjustmentsControl()
    {
        this.InitializeComponent();
        PlaybackSession = Ioc.Default.GetRequiredService<PlaybackSessionViewModel>();
    }

    private string FormatPercent(double value) => $"{value * 100:0}%";

    private string FormatDegrees(double value) => $"{value:0}°";

    private string FormatDecimal(double value) => $"{value:0.00}";
}
