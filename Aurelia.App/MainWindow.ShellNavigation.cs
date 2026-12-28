using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private void FocusGlobalSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        FocusLibrarySearch();
        args.Handled = true;
    }

    private void FocusLibrarySearch()
    {
        if (NowPlayingSection.Visibility == Visibility.Visible) DismissNowPlaying();
        if (LibrarySection.Visibility != Visibility.Visible) ShowSection(LibrarySection);
        if (LibraryTabs.SelectedItem == LibraryFavorites) LibraryTabs.SelectedItem = LibrarySongs;
        DriveSearchBox.Focus(FocusState.Keyboard);
        DriveSearchBox.SelectAll();
    }

    private void ShowDriveSource()
    {
        ShowSection(LibrarySection);
    }
}
