using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.ViewModels;

/// <summary>Settings' PhotoRecull section: the Store build's trial, and buying it.</summary>
public sealed partial class LicenseSettingsViewModel : ObservableObject
{
    public LicenseSettingsViewModel()
    {
        if (!StoreLicense.IsLimitedBuild)
            return;
        StoreLicense.Changed += OnLicenseChanged;
        _ = LoadAsync();
    }

    // Shown once the Store has answered, so a trial never reads "Purchased" for a moment.
    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(StatusText), nameof(IsBuyVisible))]
    public partial bool IsPurchased { get; set; }

    [ObservableProperty]
    public partial string BuyButtonText { get; set; } = AppText.Strings.Get("Purchase_Buy");

    public string Title =>
        IsPurchased ? AppText.Strings.Get("License_Purchased")
        : StoreLicense.FreeCleanup() is null ? AppText.Strings.Get("License_FreeAvailable")
        : AppText.Strings.Get("License_FreeUsed");

    public string StatusText =>
        IsPurchased ? AppText.Strings.Get("License_PurchasedExplained")
        : StoreLicense.FreeCleanup() is not { } free ? AppText.Strings.Get("License_TrialExplained")
        : free is { State: CleanupState.Done, FreedBytes: > 0 }
            ? AppText.Strings.Format("License_FreeCleanupWas", DateRangeLabel.Format(free.From, free.To), FileSizeText.Format(free.FreedBytes))
            : AppText.Strings.Format("License_FreeCleanupIs", DateRangeLabel.Format(free.From, free.To));

    public bool IsBuyVisible => !IsPurchased;

    private async Task LoadAsync()
    {
        await StoreLicense.RefreshAsync();
        IsPurchased = StoreLicense.IsPurchased;
        IsVisible = true;
        if (!IsPurchased && await StoreLicense.PriceAsync() is { } price)
            BuyButtonText = AppText.Strings.Format("Purchase_BuyForPrice", price);
    }

    [RelayCommand]
    private async Task BuyAsync()
    {
        var (outcome, error) = await StoreLicense.PurchaseAsync();
        IsPurchased = StoreLicense.IsPurchased;
        if (outcome == PurchaseOutcome.Purchased)
            ShellPage.Current?.ShowToast(AppText.Strings.Get("Toast_Purchased"));
        else if (outcome == PurchaseOutcome.Failed)
            ShellPage.Current?.ShowToast(error ?? AppText.Strings.Get("Toast_PurchaseFailed"), InfoBarSeverity.Error);
    }

    private void OnLicenseChanged(object? sender, EventArgs e) => IsPurchased = StoreLicense.IsPurchased;

    // The license outlives the page: a closed page stops listening.
    public void Detach() => StoreLicense.Changed -= OnLicenseChanged;
}
