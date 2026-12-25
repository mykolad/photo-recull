using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.App.Views;

internal static class LibraryBackupDialogs
{
    // Takes the backup, or asks which library to use when both changed. Returns what to say
    // once the library was replaced, or null when this PC's is still the one in use.
    // beforeRestoring stops whatever else could write to the library.
    public static async Task<string?> BringUpToDateAsync(
        XamlRoot xamlRoot, LibraryBackupCheck check, bool asksAlways = false, Func<Task>? beforeRestoring = null)
    {
        bool asks = check.Status == LibraryBackupStatus.BothChanged || (asksAlways && check.Status == LibraryBackupStatus.ReadyToRestore);
        if (!asks && check.Status != LibraryBackupStatus.ReadyToRestore)
            return null;
        if (asks)
        {
            switch (await ChooseAsync(xamlRoot, check.Backup!))
            {
                case ContentDialogResult.Secondary:
                    await AppServices.Backup.SaveAsync(toReplace: check);
                    return await AskAgainIfAnotherCameAsync();
                case ContentDialogResult.None:
                    return null;
            }
        }
        if (beforeRestoring is not null)
            await beforeRestoring();
        return await RestoreAsync(xamlRoot, check.Backup, isChosen: asks) ?? await AskAgainIfAnotherCameAsync();

        // Another PC's can arrive while the question is open: the answer wasn't about that one.
        async Task<string?> AskAgainIfAnotherCameAsync() =>
            AppServices.Backup.LastCheck is { Backup: { } latest } now && latest.Id != check.Backup!.Id
                ? await BringUpToDateAsync(xamlRoot, now, asksAlways, beforeRestoring)
                : null;
    }

    public static async Task<string?> RestoreAsync(XamlRoot xamlRoot, LibraryBackupInfo? expected = null, bool isChosen = false)
    {
        if (await AppServices.Backup.RestoreAsync(expected, isChosen) is not { } backup)
            return null;
        return await FinishRestoringAsync(xamlRoot, backup);
    }

    public static async Task<string?> FinishRestoringAsync(XamlRoot xamlRoot, LibraryBackupInfo backup)
    {
        if (!await AskForMissingFoldersAsync(xamlRoot))
            return AppServices.Backup.ProblemText;
        return AppText.Strings.Format("Toast_LibraryRestored", backup.ComputerName, LibraryBackupService.TimeText(backup.SavedAt));
    }

    // For a library not set up yet. What to say once the backup is in use, or why it isn't.
    public static async Task<(string? Restored, string? Problem)> TakeAsync(XamlRoot xamlRoot, string folder, LibraryBackupInfo backup)
    {
        await AppServices.Backup.TurnOnAsync(folder);
        // If that failed, the folder in use can still be an earlier one.
        if (AppServices.Backup.Folder == folder && await RestoreAsync(xamlRoot, backup) is { } restored)
            return (restored, null);
        var problem = AppServices.Backup.ProblemText;
        await AppServices.Backup.TurnOffAsync();
        return (null, problem);
    }

    public static async Task<bool> ConfirmStartEmptyAsync(XamlRoot xamlRoot)
    {
        var dialog = ConfirmDialogContent.Create(xamlRoot, AppText.Strings.Get("StartEmpty_ConfirmTitle"));
        dialog.Content = new StackPanel { Width = 480, Children = { Text(AppText.Strings.Get("StartEmpty_ConfirmText")) } };
        dialog.PrimaryButtonText = AppText.Strings.Get("StartEmpty_Confirm");
        dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");
        dialog.DefaultButton = ContentDialogButton.Close;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static async Task<ContentDialogResult> ChooseAsync(XamlRoot xamlRoot, LibraryBackupInfo backup)
    {
        int cleanupsHere = AppServices.Database.LoadCleanups().Count;
        var dialog = ConfirmDialogContent.Create(xamlRoot, AppText.Strings.Get("Backup_ChooseTitle"));
        var content = new StackPanel { Spacing = 12, Width = 480 };
        content.Children.Add(Text(AppText.Strings.Plural("Backup_ChooseBackup", backup.Cleanups, backup.ComputerName, LibraryBackupService.TimeText(backup.SavedAt))));
        content.Children.Add(Text(AppText.Strings.Plural("Backup_ChooseThisPc", cleanupsHere)));
        content.Children.Add(Text(AppText.Strings.Get("Backup_ChooseExplained"), "SecondaryCaptionTextBlockStyle"));
        dialog.Content = content;
        dialog.PrimaryButtonText = AppText.Strings.Get("Backup_UseBackup");
        dialog.SecondaryButtonText = AppText.Strings.Get("Backup_UseThisPc");
        dialog.CloseButtonText = AppText.Strings.Get("Backup_ChooseLater");
        dialog.DefaultButton = ContentDialogButton.Close;
        return await dialog.ShowAsync();
    }

    // False if the folders chosen couldn't be saved.
    private static async Task<bool> AskForMissingFoldersAsync(XamlRoot xamlRoot)
    {
        var missing = await AppServices.Backup.FoldersMissingHereAsync();
        if (missing.Count == 0)
            return true;
        var targets = AppServices.Database.LoadSettings().Targets;
        var here = new Dictionary<string, string>();
        var dialog = ConfirmDialogContent.Create(xamlRoot, AppText.Strings.Get("Backup_MissingFoldersTitle"));
        var content = new StackPanel { Spacing = 16, Width = 520 };
        content.Children.Add(Text(AppText.Strings.Get("Backup_MissingFoldersExplained")));
        foreach (var target in targets.Where(t => missing.Contains(t.FolderPath)))
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var found = Text("");
            found.Visibility = Visibility.Collapsed;
            var name = new StackPanel { Children = { Text(target.Name, "BodyStrongTextBlockStyle"), Text(target.FolderPath, "SecondaryCaptionTextBlockStyle"), found } };
            row.Children.Add(name);
            var browse = new Button { Content = AppText.Strings.Get("Common_Browse"), VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(browse, $"{AppText.Strings.Get("Common_Browse")}, {target.Name}");
            browse.Click += async (_, _) =>
            {
                if (await Pickers.PickFolderAsync() is not { } folder)
                    return;
                // Two folders reading the same photos would list each twice.
                bool overlaps = targets.Where(t => t != target).Select(t => here.GetValueOrDefault(t.FolderPath, t.FolderPath))
                    .Any(other => FileActions.IsSameOrInside(folder, other) || FileActions.IsSameOrInside(other, folder));
                // One chosen before isn't shown any more, so it isn't used either.
                if (overlaps)
                    here.Remove(target.FolderPath);
                else
                    here[target.FolderPath] = folder;
                found.Text = overlaps ? AppText.Strings.Format("Backup_FolderHereOverlaps", folder) : AppText.Strings.Format("Backup_FolderHere", folder);
                found.Visibility = Visibility.Visible;
            };
            Grid.SetColumn(browse, 1);
            row.Children.Add(browse);
            content.Children.Add(row);
        }
        dialog.Content = content;
        dialog.PrimaryButtonText = AppText.Strings.Get("Backup_Continue");
        dialog.DefaultButton = ContentDialogButton.Primary;
        await dialog.ShowAsync();
        return here.Count == 0 || await AppServices.Backup.UseFoldersInsteadAsync(here);
    }

    public static async Task<bool> ConfirmDeleteAsync(XamlRoot xamlRoot)
    {
        var dialog = ConfirmDialogContent.Create(xamlRoot, AppText.Strings.Get("Backup_DeleteTitle"));
        dialog.Content = new StackPanel { Width = 480, Children = { Text(AppText.Strings.Get("Backup_DeleteExplained")) } };
        dialog.PrimaryButtonText = AppText.Strings.Get("Backup_Delete");
        dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");
        dialog.DefaultButton = ContentDialogButton.Close;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static TextBlock Text(string text, string style = "BodyTextBlockStyle") => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources[style],
    };
}
