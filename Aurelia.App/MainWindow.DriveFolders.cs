using System.Globalization;
using System.Runtime.InteropServices;
using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private enum FolderAction { Cancel, Refresh, RetryUnavailable, Forget, ViewTracks }

    private async void RefreshDriveFoldersClicked(SplitButton sender, SplitButtonClickEventArgs args) => await RefreshTrackedFoldersAsync();

    private async Task RefreshTrackedFoldersAsync()
    {
        await RunDriveAsync("Đang chuẩn bị cập nhật thư mục Google Drive…", async (status, cancellationToken) =>
        {
            if (await LoadTrackedDriveFoldersAsync(cancellationToken) is { } saved)
            {
                await RefreshDriveFoldersAsync(saved.AccountId, saved.Folders, status, cancellationToken);
            }
        }, allowPlaybackControls: true);
    }

    private async void ManageDriveFoldersClicked(object sender, RoutedEventArgs args) =>
        await ManageDriveFoldersAsync();

    private async void ShowDriveFolderWarningClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedDriveFolder is { Id: { } id, HasAccessWarning: true })
        {
            await ManageDriveFoldersAsync(folderToSelect: id);
        }
    }

    private async Task ManageDriveFoldersAsync(bool startWithWarnings = false, DriveFolderId? folderToSelect = null)
    {
        (string AccountId, IReadOnlyList<DriveFolder> Folders)? saved = null;
        await RunDriveAsync("Đang đọc thư mục đã lưu…", async (_, cancellationToken) =>
        {
            saved = await LoadTrackedDriveFoldersAsync(cancellationToken, folderToSelect?.AccountId);
            if (saved is not null && !_closing)
            {
                DriveNotice.IsOpen = false;
            }
        }, allowPlaybackControls: true);
        if (saved is not { } snapshot || _closing || Content.XamlRoot is not { } root)
        {
            return;
        }

        DriveFolder? initialFolder = null;
        if (folderToSelect is { } requested)
        {
            initialFolder = snapshot.Folders.FirstOrDefault(folder => folder.FolderId == requested.FolderId);
            if (initialFolder is null)
            {
                ShowDriveStatus(InfoBarSeverity.Informational, "Thư mục này không còn được theo dõi.");
                return;
            }
        }
        var (action, targets) = await ShowDriveFoldersAsync(root, snapshot.Folders, startWithWarnings, initialFolder);
        if (action == FolderAction.Cancel || _closing)
        {
            return;
        }
        if (_busy || _driveCancellation is not null)
        {
            ShowDriveStatus(InfoBarSeverity.Informational, "Hãy đợi thao tác hiện tại hoàn tất rồi thử lại.");
            return;
        }

        string initialStatus = action switch
        {
            FolderAction.Forget => "Đang bỏ theo dõi thư mục…",
            FolderAction.RetryUnavailable => "Đang kiểm tra lại các thư mục có cảnh báo…",
            FolderAction.ViewTracks => "Đang mở danh sách bài đã lưu…",
            _ => "Đang chuẩn bị cập nhật thư mục…"
        };
        await RunDriveAsync(initialStatus, async (status, cancellationToken) =>
        {
            if (action == FolderAction.ViewTracks)
            {
                var target = targets[0];
                var id = new DriveFolderId(target.AccountId, target.FolderId);
                if (!_driveLibrary.Folders.Any(folder => folder.Id == id))
                {
                    await RefreshLibraryAsync();
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (!_closing && _driveLibrary.Folders.FirstOrDefault(folder => folder.Id == id) is { } option)
                {
                    DriveNotice.IsOpen = false;
                    ShowSection(LibrarySection);
                    LibraryTabs.SelectedItem = LibrarySongs;
                    ClearLibraryDetail();
                    DriveFolderFilterBox.SelectedItem = option;
                    ApplyDriveLibraryFilter(selectFirst: true);
                    DriveFolderFilterBox.Focus(FocusState.Programmatic);
                }
                else
                {
                    ShowDriveStatus(InfoBarSeverity.Informational, "Thư mục này không còn trong bộ lọc thư viện.");
                }
                return;
            }
            if (await Task.Run(_drive.GetConnectedAccountId, cancellationToken) != snapshot.AccountId)
            {
                ShowDriveStatus(InfoBarSeverity.Warning, "Tài khoản Drive đã đổi. Hãy mở lại Quản lý thư mục.");
                return;
            }
            if (action == FolderAction.Forget)
            {
                var selected = targets[0];
                bool removed = await Task.Run(() => _library.ForgetFolder(selected, cancellationToken), cancellationToken);
                await RefreshLibraryAsync();
                ShowDriveStatus(InfoBarSeverity.Informational, removed ? $"Đã bỏ theo dõi thư mục {selected.Name}." :
                    "Danh sách theo dõi đã thay đổi. Hãy mở lại Quản lý thư mục.");
                return;
            }
            var folders = action == FolderAction.RetryUnavailable
                ? await Task.Run(() => _library.ListFoldersToRetry(snapshot.AccountId, targets), cancellationToken)
                : targets;
            if (folders.Count == 0)
            {
                ShowDriveStatus(InfoBarSeverity.Informational, "Các thư mục có cảnh báo trong danh sách vừa mở đã đọc được hoặc đã đổi trạng thái theo dõi.");
                return;
            }
            await RefreshDriveFoldersAsync(snapshot.AccountId, folders, status, cancellationToken);
        }, allowPlaybackControls: true);
    }

    private async void StartupFolderRefreshSettingsClicked(object sender, RoutedEventArgs args)
    {
        await RunDriveAsync("Đang đọc tùy chọn cập nhật thư mục…", async (_, cancellationToken) =>
        {
            string? accountId = await Task.Run(_drive.GetConnectedAccountId, cancellationToken);
            if (accountId is null)
            {
                _driveConnected = false;
                ShowDriveStatus(InfoBarSeverity.Informational, "Hãy bấm Kết nối lại để đặt tùy chọn cho tài khoản Google Drive.");
                return;
            }

            bool enabled = await Task.Run(() => _library.IsStartupFolderRefreshEnabled(accountId), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_closing || Content.XamlRoot is not { } root)
            {
                return;
            }

            var setting = new CheckBox { Content = "Tự cập nhật thư mục khi mở Aurelia", IsChecked = enabled };
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(setting);
            body.Children.Add(new TextBlock
            {
                Text = "Mỗi lần mở, Aurelia kiểm tra danh sách thư mục đã theo dõi của tài khoản Drive này. " +
                    "File nhạc được tải khi bạn phát hoặc giữ ngoại tuyến.",
                TextWrapping = TextWrapping.Wrap
            });
            DriveNotice.IsOpen = false;
            var dialog = new ContentDialog
            {
                XamlRoot = root, RequestedTheme = Shell.RequestedTheme,
                Title = "Tự cập nhật thư mục Drive", Content = body, PrimaryButtonText = "Lưu",
                CloseButtonText = "Hủy", DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            bool next = setting.IsChecked == true;
            if (next != enabled)
            {
                await Task.Run(() => _library.SetStartupFolderRefreshEnabled(accountId, next), cancellationToken);
            }
            ShowDriveStatus(InfoBarSeverity.Success, next ? "Đã bật tự cập nhật thư mục từ lần mở Aurelia tiếp theo." :
                "Đã tắt tự cập nhật thư mục khi mở Aurelia.");
        }, allowPlaybackControls: true);
    }

    private async Task<(string AccountId, IReadOnlyList<DriveFolder> Folders)?> LoadTrackedDriveFoldersAsync(
        CancellationToken cancellationToken, string? expectedAccountId = null)
    {
        string? accountId = await Task.Run(_drive.GetConnectedAccountId, cancellationToken);
        if (accountId is null)
        {
            _driveConnected = false;
            ShowDriveStatus(InfoBarSeverity.Warning, "Hãy bấm Kết nối lại để quản lý thư mục Google Drive.");
            return null;
        }
        if (expectedAccountId is not null && accountId != expectedAccountId)
        {
            ShowDriveStatus(InfoBarSeverity.Warning, "Hãy bấm Kết nối lại và chọn tài khoản Google Drive của thư mục này.");
            return null;
        }

        var folders = await Task.Run(() => _library.ListFolders(accountId), cancellationToken);
        if (folders.Count == 0)
        {
            ShowDriveStatus(InfoBarSeverity.Informational, "Tài khoản này chưa có thư mục đã lưu. Bấm Thêm từ Google Drive rồi chọn thư mục.");
            return null;
        }
        return (accountId, folders);
    }

    private async Task RefreshDriveFoldersAsync(string accountId, IReadOnlyList<DriveFolder> folders, IProgress<string> status,
        CancellationToken cancellationToken)
    {
        var result = await _drive.RefreshFoldersAsync(accountId, folders, status, cancellationToken);
        var changes = await Task.Run(() => _library.SaveFolderRefresh(result.Folders, cancellationToken, result.UnavailableFolders),
            cancellationToken);
        if ((changes.Checked > 0 || changes.Unavailable > 0) && !_closing)
        {
            CancelDriveButton.IsEnabled = false;
            await RefreshLibraryAsync();
        }

        string message = $"Đã kiểm tra {changes.Checked}/{folders.Count} thư mục với quyền hiện tại. " +
            $"Thêm {changes.Tracks.Added} bài mới, cập nhật {changes.Tracks.Updated} bài.";
        Button? actionButton = null;
        if (changes.Unavailable > 0)
        {
            message += $" Có {changes.Unavailable} thư mục không đọc được.";
            actionButton = new Button { Content = "Xem cảnh báo" };
            actionButton.Click += async (_, _) => await ManageDriveFoldersAsync(startWithWarnings: true);
        }
        int forgotten = folders.Count - changes.Checked - changes.Unavailable;
        if (forgotten > 0)
        {
            message += $" Đã bỏ qua kết quả cũ của {forgotten} thư mục có trạng thái theo dõi đã đổi.";
        }
        ShowDriveStatus(changes.Checked == folders.Count ? InfoBarSeverity.Success : InfoBarSeverity.Warning, message, actionButton);
    }

    private async Task<(FolderAction Action, IReadOnlyList<DriveFolder> Targets)> ShowDriveFoldersAsync(XamlRoot root,
        IReadOnlyList<DriveFolder> folders, bool startWithWarnings, DriveFolder? initialFolder)
    {
        var list = new ListView { MaxHeight = 260, SelectionMode = ListViewSelectionMode.Single };
        AutomationProperties.SetName(list, "Thư mục Drive đã theo dõi");
        var duplicateNames = folders.GroupBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folderRows = new Dictionary<DriveFolder, ListViewItem>();
        foreach (var folder in folders)
        {
            string label = duplicateNames.Contains(folder.Name) ? $"{folder.Name} · {folder.FolderId}" : folder.Name;
            string lastScan = folder.LastSuccessfulScanUtc is { } timestamp
                ? $"Cập nhật thành công lúc {FormatFolderCheckTime(timestamp)}"
                : "Chưa có thời điểm cập nhật đã lưu";
            var details = new StackPanel { Spacing = 3 };
            details.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            details.Children.Add(new TextBlock { Text = lastScan, TextWrapping = TextWrapping.Wrap });
            string accessibleName = $"{label}. {lastScan}";
            if (folder.LastUnavailableCheckUtc is { } unavailableAt)
            {
                string warning = $"Không đọc được lúc {FormatFolderCheckTime(unavailableAt)}";
                details.Children.Add(new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap });
                accessibleName += $". {warning}";
            }
            var item = new ListViewItem { Content = details, Tag = folder };
            AutomationProperties.SetName(item, accessibleName);
            folderRows.Add(folder, item);
        }

        var search = new TextBox { PlaceholderText = "Tìm theo tên hoặc mã thư mục" };
        AutomationProperties.SetName(search, search.PlaceholderText);
        int unavailableCount = folders.Count(folder => folder.LastUnavailableCheckUtc is not null);
        var warningsOnly = new CheckBox
        {
            Content = "Chỉ hiện cảnh báo",
            IsChecked = startWithWarnings && unavailableCount > 0,
            Visibility = unavailableCount > 0 ? Visibility.Visible : Visibility.Collapsed
        };
        AutomationProperties.SetName(warningsOnly, "Chỉ hiện thư mục có cảnh báo");
        var filters = new Grid { ColumnSpacing = 8 };
        filters.ColumnDefinitions.Add(new ColumnDefinition());
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(warningsOnly, 1);
        filters.Children.Add(search);
        filters.Children.Add(warningsOnly);
        var emptySearch = new TextBlock { Text = "Không tìm thấy thư mục phù hợp.", Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(emptySearch, AutomationLiveSetting.Polite);
        var retryFiltered = new Button { Visibility = Visibility.Collapsed };
        IReadOnlyList<DriveFolder> filteredWarnings = [];
        void ApplyFolderFilters()
        {
            bool onlyWarnings = warningsOnly.IsChecked == true;
            var selected = list.SelectedItem;
            var matches = DriveLibraryFilter.SearchFolders(folders, search.Text, onlyWarnings);
            list.SelectedItem = null;
            list.Items.Clear();
            foreach (var match in matches)
            {
                list.Items.Add(folderRows[match]);
            }
            list.SelectedItem = selected is not null && list.Items.Contains(selected) ? selected : null;
            list.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            emptySearch.Text = onlyWarnings
                ? "Không tìm thấy thư mục có cảnh báo phù hợp."
                : "Không tìm thấy thư mục phù hợp.";
            emptySearch.Visibility = matches.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            filteredWarnings = onlyWarnings ? matches : matches.Where(folder => folder.LastUnavailableCheckUtc is not null).ToArray();
            retryFiltered.Content = $"Thử lại cảnh báo đã lọc ({filteredWarnings.Count})";
            retryFiltered.Visibility = filteredWarnings.Count > 0 && filteredWarnings.Count < unavailableCount
                ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => ApplyFolderFilters();
        warningsOnly.Checked += (_, _) => ApplyFolderFilters();
        warningsOnly.Unchecked += (_, _) => ApplyFolderFilters();
        ApplyFolderFilters();

        var forget = new Button { Content = "Bỏ theo dõi", IsEnabled = false };
        var openInDrive = new HyperlinkButton { Content = "Mở trên Google Drive", IsEnabled = false };
        var copyLink = new Button { Content = "Sao chép liên kết", IsEnabled = false };
        var viewTracks = new Button { Content = "Xem bài trong thư viện", IsEnabled = false };
        var copyStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(copyStatus, AutomationLiveSetting.Polite);
        var folderActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        folderActions.Children.Add(forget);
        folderActions.Children.Add(openInDrive);
        folderActions.Children.Add(copyLink);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(filters);
        body.Children.Add(list);
        body.Children.Add(emptySearch);
        body.Children.Add(viewTracks);
        body.Children.Add(folderActions);
        body.Children.Add(copyStatus);
        body.Children.Add(new TextBlock { Text = "Bài đã nhập vẫn nằm trong thư viện khi bạn bỏ theo dõi thư mục.",
            TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = Shell.RequestedTheme,
            Title = "Quản lý thư mục Drive", Content = body, PrimaryButtonText = "Cập nhật tất cả",
            SecondaryButtonText = "Cập nhật đã chọn", IsSecondaryButtonEnabled = false,
            CloseButtonText = "Đóng", DefaultButton = ContentDialogButton.Close
        };

        DriveFolder? SelectedFolder() => (list.SelectedItem as ListViewItem)?.Tag as DriveFolder;
        list.SelectionChanged += (_, _) =>
        {
            var folder = SelectedFolder();
            viewTracks.IsEnabled = forget.IsEnabled = dialog.IsSecondaryButtonEnabled = folder is not null;
            openInDrive.NavigateUri = folder?.BrowserUri;
            openInDrive.IsEnabled = copyLink.IsEnabled = openInDrive.NavigateUri is not null;
            copyStatus.Visibility = Visibility.Collapsed;
        };
        if (initialFolder is not null)
        {
            var row = folderRows[initialFolder];
            list.SelectedItem = row;
            dialog.Opened += (_, _) => list.ScrollIntoView(row);
        }
        copyLink.Click += (_, _) =>
        {
            if (openInDrive.NavigateUri is not { } uri)
            {
                return;
            }

            try
            {
                var content = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                content.SetText(uri.AbsoluteUri);
                Clipboard.SetContent(content);
                Clipboard.Flush();
                copyStatus.Text = "Đã sao chép liên kết thư mục.";
            }
            catch (Exception exception) when (exception is COMException or UnauthorizedAccessException)
            {
                copyStatus.Text = "Không sao chép được liên kết. Hãy thử lại.";
            }
            copyStatus.Visibility = Visibility.Visible;
        };
        DriveFolder? folderToForget = null;
        forget.Click += (_, _) =>
        {
            folderToForget = SelectedFolder();
            dialog.Hide();
        };
        DriveFolder? folderToView = null;
        viewTracks.Click += (_, _) =>
        {
            folderToView = SelectedFolder();
            dialog.Hide();
        };

        IReadOnlyList<DriveFolder>? warningsToRetry = null;
        if (unavailableCount > 0)
        {
            body.Children.Add(new TextBlock { Text = "Với thư mục không đọc được, hãy kiểm tra quyền truy cập hoặc chọn lại qua Thêm từ Google Drive.",
                TextWrapping = TextWrapping.Wrap });
            var retry = new Button { Content = $"Thử lại thư mục có cảnh báo ({unavailableCount})" };
            retry.Click += (_, _) =>
            {
                warningsToRetry = folders;
                dialog.Hide();
            };
            retryFiltered.Click += (_, _) =>
            {
                warningsToRetry = filteredWarnings;
                dialog.Hide();
            };
            var retryActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            retryActions.Children.Add(retry);
            retryActions.Children.Add(retryFiltered);
            body.Children.Add(retryActions);
        }
        var result = await dialog.ShowAsync();
        if (warningsToRetry is not null)
        {
            return (FolderAction.RetryUnavailable, warningsToRetry);
        }
        if (folderToView is not null)
        {
            return (FolderAction.ViewTracks, [folderToView]);
        }
        return folderToForget is not null ? (FolderAction.Forget, [folderToForget]) : result switch
        {
            ContentDialogResult.Primary => (FolderAction.Refresh, folders),
            ContentDialogResult.Secondary when SelectedFolder() is { } selected => (FolderAction.Refresh, [selected]),
            _ => (FolderAction.Cancel, [])
        };
    }

    private static string FormatFolderCheckTime(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("HH:mm:ss 'ngày' dd'/'MM'/'yyyy", CultureInfo.InvariantCulture);
}
