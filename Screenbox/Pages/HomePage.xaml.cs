using CommunityToolkit.Mvvm.DependencyInjection;
using Screenbox.Commands;
using Screenbox.Core.Models;
using Screenbox.Core.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

// The Blank Page item template is documented at https://go.microsoft.com/fwlink/?LinkId=234238

namespace Screenbox.Pages;

/// <summary>
/// An empty page that can be used on its own or navigated to within a Frame.
/// </summary>
public sealed partial class HomePage : Page
{
    internal HomePageViewModel ViewModel => (HomePageViewModel)DataContext;

    internal CommonViewModel Common { get; }

    private readonly SelectDeselectAllCommand _selectionCommand;

    public HomePage()
    {
        this.InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<HomePageViewModel>();
        Common = Ioc.Default.GetRequiredService<CommonViewModel>();
        _selectionCommand = new SelectDeselectAllCommand();
    }

    private void SelectDeselectAllKeyboardAccelerator_OnInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ViewModel.Recent.Count > 0)
        {
            ViewModel.Selection.IsSelectionModeActive = true;
            _selectionCommand.ToggleSelection(RecentFilesGridView);
            args.Handled = true;
        }
    }

    private Visibility GetContinueWatchingVisibility(int count)
    {
        return count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ContinueWatchingListView_OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ContinueWatchingItem item)
        {
            ViewModel.ResumeContinueWatchingCommand.Execute(item);
        }
    }

    private void RemoveContinueWatchingButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ContinueWatchingItem item })
        {
            ViewModel.HideFromHomeCommand.Execute(item);
        }
    }

    public static string GetResumeCaption(System.TimeSpan position, System.TimeSpan duration)
    {
        string resume = Strings.Resources.ResumeAtTime(Core.Humanizer.ToDuration(position));
        return duration > position
            ? $"{resume} · {Strings.Resources.RemainingTimeLabel(Core.Humanizer.ToDuration(duration - position))}"
            : resume;
    }

    private void StartOver_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: ContinueWatchingItem item })
        {
            ViewModel.StartOverCommand.Execute(item);
        }
    }

    private void ForgetPosition_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: ContinueWatchingItem item })
        {
            ViewModel.RemoveContinueWatchingCommand.Execute(item);
        }
    }
}
