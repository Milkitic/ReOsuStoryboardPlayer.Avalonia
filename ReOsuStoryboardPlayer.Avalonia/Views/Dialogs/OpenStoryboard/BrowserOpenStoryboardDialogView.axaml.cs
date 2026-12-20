using System.Linq;
using Avalonia.Input;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.OpenStoryboard;
using ReOsuStoryboardPlayer.Avalonia.Views;

namespace ReOsuStoryboardPlayer.Avalonia.Views.Dialogs.OpenStoryboard;

public partial class OpenStoryboardDialogView : ViewBase
{
    public OpenStoryboardDialogView()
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
        DropTargetBorder?.Classes.Set("drag-over", hasFile);
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        DropTargetBorder?.Classes.Set("drag-over", false);
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropTargetBorder?.Classes.Set("drag-over", false);
        if (DataContext is not OpenStoryboardDialogViewModel vm)
            return;

        var item = e.DataTransfer?.TryGetFiles()?.FirstOrDefault();
        if (item is null)
            return;

        e.Handled = true;
        await vm.LoadDroppedItemAsync(item);
    }

    private void OnUrlTextBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is OpenStoryboardDialogViewModel { CanSubmitUrl: true } vm)
        {
            vm.ComfirmCommand.Execute(null);
            e.Handled = true;
        }
    }
}
