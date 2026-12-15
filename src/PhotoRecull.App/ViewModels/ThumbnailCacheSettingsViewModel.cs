using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;

namespace PhotoRecull.App.ViewModels;

// Library's cover thumbnails, kept after their photos are deleted, until cleared here.
public sealed partial class ThumbnailCacheSettingsViewModel : ObservableObject
{
    public ThumbnailCacheSettingsViewModel() => _ = RefreshAsync();

    [ObservableProperty]
    public partial string SizeText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial bool HasThumbnails { get; set; }

    [RelayCommand(CanExecute = nameof(HasThumbnails))]
    private async Task ClearAsync()
    {
        await Task.Run(ThumbnailCache.Clear);
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        long bytes = await Task.Run(ThumbnailCache.SizeBytes);
        HasThumbnails = bytes > 0;
        SizeText = AppText.Strings.Format("Settings_ThumbnailCacheSize", FileSizeText.Format(bytes));
    }
}
