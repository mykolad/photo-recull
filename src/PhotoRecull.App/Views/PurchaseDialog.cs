using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.Views;

/// <summary>
/// Asked before a stage or delete the free trial doesn't cover: buy now (the Store's own
/// purchase window), or leave the cleanup reviewed and untouched.
/// </summary>
internal static class PurchaseDialog
{
    /// <summary>Whether the stage or delete may go ahead: always for a bought copy.</summary>
    public static async Task<bool> AllowActAsync(XamlRoot xamlRoot, Guid? cleanupId)
    {
        if (await StoreLicense.MayActAsync(cleanupId))
            return true;
        return await AskToBuyAsync(xamlRoot, StoreLicense.FreeCleanup());
    }

    public static async Task<bool> AskToBuyAsync(XamlRoot xamlRoot, Cleanup? freeCleanup)
    {
        string? price = await StoreLicense.PriceAsync();
        var text = AppText.Strings;
        var dialog = ConfirmDialogContent.Create(xamlRoot, text.Get("Purchase_Title"));
        dialog.PrimaryButtonText = price is null ? text.Get("Purchase_Buy") : text.Format("Purchase_BuyForPrice", price);
        dialog.CloseButtonText = text.Get("Purchase_NotNow");
        dialog.DefaultButton = ContentDialogButton.Primary;

        var content = new StackPanel { Spacing = 12, Width = 520 };
        content.Children.Add(new TextBlock
        {
            Text = freeCleanup is null
                ? text.Get("Purchase_Trial")
                : text.Format("Purchase_TrialUsedOn", DateRangeLabel.Format(freeCleanup.From, freeCleanup.To)),
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(new TextBlock
        {
            Text = text.Get("Purchase_WhatBuyingDoes"),
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(new TextBlock
        {
            Text = text.Get("Purchase_OpenSource"),
            Style = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        dialog.Content = content;

        // The Store's purchase window opens once this dialog has closed: two modal windows
        // over the app at once is one too many.
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return false;
        var (outcome, error) = await StoreLicense.PurchaseAsync();
        switch (outcome)
        {
            case PurchaseOutcome.Purchased:
                ShellPage.Current?.ShowToast(text.Get("Toast_Purchased"));
                return true;
            case PurchaseOutcome.Failed:
                ShellPage.Current?.ShowToast(error ?? text.Get("Toast_PurchaseFailed"), InfoBarSeverity.Error);
                return false;
            default:
                return false;
        }
    }
}
