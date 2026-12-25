using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.App.ViewModels;

// The copy of the library and settings for the user's other PCs.
public sealed partial class BackupSettingsViewModel : ObservableObject
{
    private readonly LibraryBackupService _backup = AppServices.Backup;
    private readonly Func<Task> _stopOtherWriting;
    private readonly Action _writeAgain;
    private bool _isRefreshing;

    public BackupSettingsViewModel(Func<Task> stopOtherWriting, Action writeAgain)
    {
        _stopOtherWriting = stopOtherWriting;
        _writeAgain = writeAgain;
        _backup.Changed += OnBackupChanged;
        Refresh();
    }

    public void Detach() => _backup.Changed -= OnBackupChanged;

    private void OnBackupChanged(object? sender, EventArgs e) => Refresh();

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    [ObservableProperty]
    public partial string FolderText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasFolder { get; set; }

    [ObservableProperty]
    public partial string FixText { get; set; } = "";

    [ObservableProperty]
    public partial bool CanFix { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsWorking { get; set; }

    public bool IsIdle => !IsWorking;

    private void Refresh()
    {
        _isRefreshing = true;
        IsOn = _backup.IsOn;
        _isRefreshing = false;
        FolderText = _backup.Folder ?? "";
        HasFolder = _backup.Folder is not null;
        StatusText = _backup.ProblemText
            ?? (_backup.IsOn
                ? _backup.LastSavedAt is { } savedAt
                    ? AppText.Strings.Format("Backup_SavedAt", LibraryBackupService.TimeText(savedAt))
                    : AppText.Strings.Get("Backup_NotSavedYet")
                : HasFolder ? AppText.Strings.Get("Backup_OffCopyStays") : AppText.Strings.Get("Backup_OffExplained"));
        CanFix = _backup.IsOn && _backup.LastCheck.Status is LibraryBackupStatus.Damaged
            or LibraryBackupStatus.ReadyToRestore or LibraryBackupStatus.BothChanged;
        FixText = _backup.LastCheck.Status == LibraryBackupStatus.Damaged ? AppText.Strings.Get("Backup_Replace") : AppText.Strings.Get("Backup_Choose");
    }

    async partial void OnIsOnChanged(bool value)
    {
        if (_isRefreshing || value == _backup.IsOn)
            return;
        if (!value)
        {
            await WorkAsync(_backup.TurnOffAsync);
            return;
        }
        await WorkAsync(async () =>
        {
            if ((_backup.Folder ?? LibraryBackupService.SuggestedFolder ?? await Pickers.PickFolderAsync()) is { } folder)
                await UseFolderAsync(folder);
        });
    }

    // A backup already there is another PC's, or this one's from before: the user chooses.
    private async Task UseFolderAsync(string folder) =>
        await ChooseLibraryAsync(await _backup.TurnOnAsync(folder));

    private async Task ChooseLibraryAsync(LibraryBackupCheck check)
    {
        var restored = await LibraryBackupDialogs.BringUpToDateAsync(
            App.MainWindow.Content.XamlRoot, check, asksAlways: true, beforeRestoring: _stopOtherWriting);
        // This page still shows the library that was replaced: it writes nothing more.
        if (restored is not null)
            App.MainWindow.ShowShell(restored);
        else
            _writeAgain();
    }

    [RelayCommand]
    private Task FixAsync() => WorkAsync(async () =>
    {
        if (_backup.LastCheck.Status == LibraryBackupStatus.Damaged)
            await _backup.SaveAsync(toReplace: _backup.LastCheck);
        else
            await ChooseLibraryAsync(_backup.LastCheck);
    });

    [RelayCommand]
    private Task ChangeFolderAsync() => WorkAsync(async () =>
    {
        if (await Pickers.PickFolderAsync() is not { } folder || folder.Equals(_backup.Folder, StringComparison.OrdinalIgnoreCase))
            return;
        var previous = _backup.Folder;
        bool hadCopy = _backup.LastSavedAt is not null;
        await UseFolderAsync(folder);
        if (hadCopy && _backup.LastCheck.Status == LibraryBackupStatus.UpToDate)
            ShellPage.Current?.ShowToast(AppText.Strings.Format("Toast_BackupFolderChanged", previous!));
    });

    [RelayCommand]
    private Task DeleteAsync() => WorkAsync(async () =>
    {
        if (await LibraryBackupDialogs.ConfirmDeleteAsync(App.MainWindow.Content.XamlRoot))
            await _backup.DeleteAsync();
    });

    [RelayCommand]
    private Task StartEmptyAsync() => WorkAsync(async () =>
    {
        if (!await LibraryBackupDialogs.ConfirmStartEmptyAsync(App.MainWindow.Content.XamlRoot))
            return;
        await _stopOtherWriting();
        if (await _backup.StartEmptyAsync())
        {
            App.MainWindow.ShowSetup();
            return;
        }
        ShellPage.Current?.ShowToast(AppText.Strings.Format("StartEmpty_Failed", _backup.Failure!), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);
        _writeAgain();
    });

    private async Task WorkAsync(Func<Task> work)
    {
        if (IsWorking)
            return;
        IsWorking = true;
        // Nothing else may change the library while it's being replaced.
        var shell = ShellPage.Current;
        shell?.SetNavigationLocked(true);
        try
        {
            await work();
        }
        finally
        {
            shell?.SetNavigationLocked(false);
            IsWorking = false;
            Refresh();
        }
    }
}
