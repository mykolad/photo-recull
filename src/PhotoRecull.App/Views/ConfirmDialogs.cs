using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.ViewModels;
using PhotoRecull.Core;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.Views;

internal static class ConfirmDialogContent
{
    public static ContentDialog Create(XamlRoot xamlRoot, string title)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        // The default dialog is too narrow for a folder path per target.
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;
        return dialog;
    }

    public static Grid TargetRow(TargetSettings target, int count, long bytes, UIElement? trailing)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = ShellPage.TargetGlyph(target), FontSize = 20 });
        var name = new StackPanel();
        name.Children.Add(new TextBlock { Text = target.Name });
        name.Children.Add(new TextBlock
        {
            Text = AppText.Strings.Plural("Confirm_FilesAndSize", count, FileSizeText.Format(bytes)),
            Style = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"],
        });
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        if (trailing is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(element, 2);
            row.Children.Add(element);
        }
        return row;
    }
}

internal sealed class StageDialog
{
    private readonly ContentDialog _dialog;
    private readonly Dictionary<TargetSettings, TextBox> _folderBoxes = [];
    private readonly Dictionary<TargetSettings, TextBlock> _folderProblems = [];

    // Every target's folder, not only the one being staged from: photos staged
    // inside another target's folder would come up there in its next scan.
    private readonly List<TargetSettings> _allTargets;

    public StageDialog(XamlRoot xamlRoot, CleanupFlowViewModel flow)
    {
        _allTargets = [.. flow.Targets.Union(AppServices.Database.LoadSettings().Targets)];
        var perTarget = flow.CandidatesPerTarget();
        // Photos, as Review counts them: a photo on two backups is one photo, two files.
        int total = flow.Review?.PhotosToActOn.Count ?? perTarget.Sum(t => t.Count);
        bool areVideos = flow.Review is { ShowsVideosOnly: true };
        _dialog = ConfirmDialogContent.Create(xamlRoot,
            areVideos ? AppText.Strings.Plural("Stage_VideosTitle", total) : AppText.Strings.Plural("Stage_Title", total));
        _dialog.PrimaryButtonText = areVideos ? AppText.Strings.Plural("Stage_VideosButton", total) : AppText.Strings.Plural("Stage_Button", total);
        _dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");
        _dialog.DefaultButton = ContentDialogButton.Primary;

        var content = new StackPanel { Spacing = 16, Width = 560 };
        content.Children.Add(new TextBlock
        {
            Text = AppText.Strings.Get("Stage_Explained"),
            TextWrapping = TextWrapping.Wrap,
        });
        foreach (var (target, count, bytes) in perTarget)
        {
            var folder = new TextBox
            {
                Text = flow.DefaultStageFolderFor(target) ?? "",
                Header = AppText.Strings.Get("Stage_Folder"),
                PlaceholderText = AppText.Strings.Format("Stage_FolderPlaceholder", target.Name),
            };
            folder.TextChanged += (_, _) => UpdatePrimaryButton();
            _folderProblems[target] = new TextBlock
            {
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = XamlFunctions.ThemeBrush("SystemFillColorCriticalBrush"),
                TextWrapping = TextWrapping.Wrap,
            };
            var browse = new Button { Content = AppText.Strings.Get("Common_Browse"), VerticalAlignment = VerticalAlignment.Bottom };
            browse.Click += async (_, _) =>
            {
                if (await Pickers.PickFolderAsync() is { } picked)
                    folder.Text = picked;
            };
            _folderBoxes[target] = folder;

            var folderRow = new Grid { ColumnSpacing = 8 };
            folderRow.ColumnDefinitions.Add(new ColumnDefinition());
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            folderRow.Children.Add(folder);
            Grid.SetColumn(browse, 1);
            folderRow.Children.Add(browse);

            var block = new StackPanel { Spacing = 8 };
            block.Children.Add(ConfirmDialogContent.TargetRow(target, count, bytes, trailing: null));
            block.Children.Add(folderRow);
            block.Children.Add(_folderProblems[target]);
            content.Children.Add(block);
        }
        _dialog.Content = content;
        UpdatePrimaryButton();
    }

    public Dictionary<TargetSettings, string> StageFolders =>
        _folderBoxes.ToDictionary(pair => pair.Key, pair => pair.Value.Text.Trim());

    public async Task<bool> ConfirmAsync() => await _dialog.ShowAsync() == ContentDialogResult.Primary;

    private void UpdatePrimaryButton()
    {
        bool allUsable = true;
        foreach (var (target, box) in _folderBoxes)
        {
            var folder = box.Text.Trim();
            var scannedTarget = !Path.IsPathFullyQualified(folder) ? null
                : _allTargets.FirstOrDefault(t => FileActions.IsSameOrInside(folder, t.FolderPath));
            var problem = scannedTarget is null ? null
                : scannedTarget == target ? $"{FileActions.StageFolderInsideTarget}."
                : AppText.Strings.Format("Stage_InsideOtherTarget", scannedTarget.Name);
            _folderProblems[target].Text = problem ?? "";
            _folderProblems[target].Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
            allUsable &= Path.IsPathFullyQualified(folder) && problem is null;
        }
        _dialog.IsPrimaryButtonEnabled = allUsable;
    }
}

internal enum DeleteChoice
{
    Cancel,
    Delete,
    StageInstead,
}

internal sealed class DeleteDialog
{
    private const int ThumbnailsShown = 8;
    private readonly ContentDialog _dialog;
    private DeleteChoice _choice = DeleteChoice.Cancel;

    // A NAS's recycle bin folder (#recycle, @Recycle) only shows it was turned on
    // once, so deleting from a network folder is always presented as permanent
    // unless it's on. Then the delete is held to confirm, as it can't be undone.
    // From Review: the photos to remove, with the review folder offered instead.
    public static DeleteDialog ForReview(
        XamlRoot xamlRoot, CleanupFlowViewModel flow, int keptByUserCount,
        IReadOnlyDictionary<TargetSettings, string?> nasRecycleBins)
    {
        var perTarget = flow.CandidatesPerTarget();
        // Photos, as Review counts them: a photo on two backups is one photo, two files.
        int total = flow.Review?.PhotosToActOn.Count ?? perTarget.Sum(t => t.Count);
        // One per photo, as the title counts them, not one per copy on each backup.
        var thumbnails = flow.Review?.PhotosToActOn.Select(p => p.ThumbnailPath).ToList() ?? [];
        return new DeleteDialog(xamlRoot, total, thumbnails, keptByUserCount, nasRecycleBins, offersReviewFolder: true,
            perTarget.Select(t => new DeleteTarget(t.Target, t.Count, t.Bytes, !CleanupFlowViewModel.DeletesGoToRecycleBin(t.Target))).ToList(),
            areVideos: flow.Review is { ShowsVideosOnly: true });
    }

    public DeleteDialog(
        XamlRoot xamlRoot, int total, IReadOnlyList<string> thumbnailPaths, int keptByUserCount,
        IReadOnlyDictionary<TargetSettings, string?> nasRecycleBins, bool offersReviewFolder, IReadOnlyList<DeleteTarget> perTarget,
        bool areVideos = false)
    {
        var targetNames = string.Join(", ", perTarget.Select(t => t.Target.Name));
        _dialog = ConfirmDialogContent.Create(xamlRoot, areVideos
            ? AppText.Strings.Plural("Delete_VideosTitleFrom", total, targetNames) : AppText.Strings.Plural("Delete_TitleFrom", total, targetNames));
        if (offersReviewFolder)
            _dialog.SecondaryButtonText = AppText.Strings.Get("Delete_UseReviewFolder");
        _dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");

        var permanentTargets = perTarget.Where(t => t.IsPermanent).ToList();
        var content = new StackPanel { Spacing = 14, Width = 560 };
        content.Children.Add(ThumbnailRow(thumbnailPaths));
        if (permanentTargets.Count > 0)
            content.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Error,
                Message = permanentTargets.Any(t => nasRecycleBins.GetValueOrDefault(t.Target) is not null)
                    ? AppText.Strings.Format("Delete_PermanentRecycleBinSeen", string.Join(", ", permanentTargets.Select(t => t.WhereFilesAre)))
                    : AppText.Strings.Format("Delete_PermanentTurnOnRecycleBin", string.Join(", ", permanentTargets.Select(t => t.WhereFilesAre))),
            });
        foreach (var (target, count, bytes, isPermanent, _) in perTarget)
        {
            var where = new TextBlock
            {
                Text = isPermanent ? AppText.Strings.Get("Delete_PermanentShort") : AppText.Strings.Get("Delete_ToRecycleBinShort"),
                FontWeight = isPermanent ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = XamlFunctions.ThemeBrush(isPermanent ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"),
            };
            content.Children.Add(ConfirmDialogContent.TargetRow(target, count, bytes, where));
        }
        var note = new List<string>();
        if (keptByUserCount > 0)
            note.Add(areVideos ? AppText.Strings.Plural("Delete_KeptVideosStay", keptByUserCount) : AppText.Strings.Plural("Delete_KeptStay", keptByUserCount));
        note.Add(AppText.Strings.Get("Delete_GooglePhotosUnchanged"));
        if (permanentTargets.Count == 0)
            note.Add(AppText.Strings.Get("Delete_CanRestore"));
        content.Children.Add(new TextBlock
        {
            Text = string.Join(" ", note),
            Style = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });

        if (permanentTargets.Count > 0)
        {
            var hold = new HoldToConfirmButton { Label = AppText.Strings.Plural("Delete_HoldButton", total) };
            hold.Confirmed += (_, _) =>
            {
                _choice = DeleteChoice.Delete;
                _dialog.Hide();
            };
            content.Children.Add(hold);
            content.Children.Add(new TextBlock
            {
                Text = AppText.Strings.Get("Delete_HoldHelp"),
                Style = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"],
            });
        }
        else
        {
            // The dialog's accent button, in red: the default action deletes.
            _dialog.PrimaryButtonText = areVideos ? AppText.Strings.Plural("Delete_VideosButton", total) : AppText.Strings.Plural("Delete_Button", total);
            _dialog.DefaultButton = ContentDialogButton.Primary;
            DangerAccent.ApplyTo(_dialog.Resources);
            _dialog.PrimaryButtonClick += (_, _) => _choice = DeleteChoice.Delete;
        }
        _dialog.Content = content;
    }

    // Up to eight of the photos, then "+9" for the rest.
    private static StackPanel ThumbnailRow(IReadOnlyList<string> paths)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var path in paths.Take(ThumbnailsShown))
        {
            var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
            row.Children.Add(Thumbnail(image));
            _ = LoadAsync(image, path);
        }
        if (paths.Count > ThumbnailsShown)
        {
            var more = Thumbnail(new TextBlock
            {
                Text = AppText.Strings.Format("Delete_More", paths.Count - ThumbnailsShown),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            });
            row.Children.Add(more);
        }
        return row;
    }

    private static Border Thumbnail(UIElement child) => new()
    {
        Width = 52,
        Height = 39,
        CornerRadius = new CornerRadius(4),
        Background = XamlFunctions.ThemeBrush("SubtleFillColorSecondaryBrush"),
        Child = child,
    };

    private static async Task LoadAsync(Image image, string path) =>
        image.Source = await Thumbnails.LoadAsync(path, 104);

    public async Task<DeleteChoice> ChooseAsync()
    {
        var result = await _dialog.ShowAsync();
        return _choice == DeleteChoice.Delete ? DeleteChoice.Delete
            : result == ContentDialogResult.Secondary ? DeleteChoice.StageInstead
            : DeleteChoice.Cancel;
    }
}

// An accent button in red, for a default action that deletes. Set per theme, so a
// theme picked while it shows (contrast too) applies.
internal static class DangerAccent
{
    public static void ApplyTo(ResourceDictionary resources)
    {
        foreach (var (theme, appTheme) in Application.Current.Resources.ThemeDictionaries)
        {
            var danger = (ResourceDictionary)appTheme;
            var accentAsDanger = new ResourceDictionary();
            foreach (var state in (string[])["", "PointerOver", "Pressed"])
            {
                accentAsDanger["AccentButtonBackground" + state] = danger["DangerButtonBackground" + state];
                accentAsDanger["AccentButtonForeground" + state] = danger["DangerButtonForeground"];
                accentAsDanger["AccentButtonBorderBrush" + state] = danger["DangerButtonBackground" + state];
            }
            resources.ThemeDictionaries[theme] = accentAsDanger;
        }
    }
}

// DeletesIn: where the files are when that isn't the backup itself (the review
// folder, which may be on another share), for the warning to name it.
public sealed record DeleteTarget(TargetSettings Target, int Count, long Bytes, bool IsPermanent, string? DeletesIn = null)
{
    public string WhereFilesAre => DeletesIn ?? Target.Name;
}

// Discarding forgets a cleanup that hasn't moved or deleted anything; the
// dialog says plainly that files stay where they are.
internal static class DiscardDialog
{
    public static async Task<bool> ConfirmAsync(XamlRoot xamlRoot, string rangeLabel)
    {
        var dialog = ConfirmDialogContent.Create(xamlRoot, AppText.Strings.Format("Discard_Title", rangeLabel));
        dialog.PrimaryButtonText = AppText.Strings.Get("Library_Discard");
        dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.Content = new TextBlock
        {
            Text = AppText.Strings.Get("Discard_Explained"),
            TextWrapping = TextWrapping.Wrap,
            Width = 480,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
