using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

public sealed partial class StagedReviewPage : Page
{
    public StagedReviewPage() => InitializeComponent();

    public StagedReviewViewModel ViewModel { get; private set; } = null!;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = new StagedReviewViewModel((Guid)e.Parameter);
        ViewModel.AllHandled += (_, _) =>
        {
            ShellPage.Current?.ShowLibrary();
            ShellPage.Current?.ShowToast($"{AppText.Strings.Format("Result_NowDone", ViewModel.Title)} {ViewModel.ResultMessage}");
        };
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(StagedReviewViewModel.IsActing))
                ShellPage.Current?.SetNavigationLocked(ViewModel.IsActing);
        };
        Bindings.Update();
        await ViewModel.LoadAsync();
#if DEBUG
        if (Services.DebugScreenshot.RequestedCleanupStep() is { Step: "staged-moveback" })
            await ViewModel.MoveAllBackCommand.ExecuteAsync(null);
#endif
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.Close();

    private void OnBackToLibraryClick(object sender, RoutedEventArgs e) => ShellPage.Current?.ShowLibrary();

    // WinUI allows one open ContentDialog; a quick second click would otherwise throw.
    private bool _isConfirming;

    private async void OnDeleteAllClick(object sender, RoutedEventArgs e)
    {
        if (_isConfirming)
            return;
        _isConfirming = true;
        try
        {
            // The free trial's one cleanup, or a bought copy; after a refund, another
            // cleanup's staged photos ask to buy first (StoreLicense).
            if (!await ViewModel.MayDeleteAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id)))
                return;
            int count = ViewModel.Photos.Count;
            var dialog = ConfirmDialogContent.Create(XamlRoot, AppText.Strings.Plural("Staged_DeleteTitle", count));
            dialog.PrimaryButtonText = AppText.Strings.Get("Staged_DeleteButton");
            dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");
            dialog.DefaultButton = ContentDialogButton.Close;
            dialog.Content = new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = ViewModel.DeletesArePermanent ? InfoBarSeverity.Error : InfoBarSeverity.Warning,
                Message = ViewModel.DeletesArePermanent
                    ? AppText.Strings.Get("Staged_DeletePermanentWarning")
                    : AppText.Strings.Get("Staged_DeleteToRecycleBin"),
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await ViewModel.DeleteAllAsync();
        }
        finally
        {
            _isConfirming = false;
        }
    }
}
