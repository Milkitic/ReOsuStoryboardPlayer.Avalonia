using System.Linq;
using Avalonia.Input;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Home;

namespace ReOsuStoryboardPlayer.Avalonia.Views.Pages.Home;

public partial class HomePageView : PageViewBase
{
    public HomePageView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragEnterEvent, OnDragOverOrEnter);
        AddHandler(DragDrop.DragOverEvent, OnDragOverOrEnter);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOverOrEnter(object sender, DragEventArgs e)
    {
        var hasFile = e.DataTransfer?.TryGetFiles()?.Any() == true;
        e.DragEffects = hasFile ? DragDropEffects.Copy : DragDropEffects.None;
        HomeDropOverlay.IsVisible = hasFile;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        HomeDropOverlay.IsVisible = false;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        HomeDropOverlay.IsVisible = false;
        if (DataContext is not HomePageViewModel vm)
            return;

        var item = e.DataTransfer?.TryGetFiles()?.FirstOrDefault();
        if (item is null)
            return;

        e.Handled = true;
        await vm.LoadDroppedItemAsync(item);
    }
}
