using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.Views;

// The cleanup a stage or delete is about to change, for the Buy dialog to show what's
// left to free there. BytesToFree is null when it isn't known (a retry).
internal sealed record PurchaseFor(string RangeLabel, long? BytesToFree);

/// <summary>
/// Asked before a stage or delete the free trial doesn't cover: buy now (the Store's own
/// purchase window) and carry on, or leave the cleanup reviewed and untouched.
/// </summary>
internal static class PurchaseDialog
{
    /// <summary>Whether the stage or delete may go ahead: always for a bought copy.</summary>
    public static async Task<bool> AllowActAsync(XamlRoot xamlRoot, Guid? cleanupId, PurchaseFor thisCleanup)
    {
        if (await StoreLicense.MayActAsync(cleanupId))
            return true;
        return await AskToBuyAsync(xamlRoot, StoreLicense.FreeCleanup(), thisCleanup);
    }

    private static async Task<bool> AskToBuyAsync(XamlRoot xamlRoot, Cleanup? freeCleanup, PurchaseFor thisCleanup)
    {
        string? price = await StoreLicense.PriceAsync();
        var text = AppText.Strings;
        var dialog = ConfirmDialogContent.Create(xamlRoot, text.Get("Purchase_Title"));
        dialog.Title = TitleWithAppIcon(text.Get("Purchase_Title"));
        dialog.PrimaryButtonText = price is null ? text.Get("Purchase_BuyAndContinue") : text.Format("Purchase_BuyForPriceAndContinue", price);
        dialog.CloseButtonText = text.Get("Purchase_NotNow");
        dialog.DefaultButton = ContentDialogButton.Primary;

        var content = new StackPanel { Spacing = 14, Width = 520 };
        var tiles = new Grid { ColumnSpacing = 12 };
        tiles.ColumnDefinitions.Add(new ColumnDefinition());
        tiles.ColumnDefinitions.Add(new ColumnDefinition());
        if (freeCleanup is not null)
            tiles.Children.Add(StatTile(text.Get("Purchase_YourFreeCleanup"),
                text.Format("Purchase_Freed", FileSizeText.Format(freeCleanup.FreedBytes)),
                DateRangeLabel.Format(freeCleanup.From, freeCleanup.To)));
        var thisTile = StatTile(text.Get("Purchase_ThisOne"),
            thisCleanup.BytesToFree is { } bytes ? text.Format("Purchase_ToFree", FileSizeText.Format(bytes)) : null,
            thisCleanup.RangeLabel);
        Grid.SetColumn(thisTile, freeCleanup is null ? 0 : 1);
        tiles.Children.Add(thisTile);
        content.Children.Add(tiles);
        content.Children.Add(new TextBlock { Text = text.Get("Purchase_WhatBuyingDoes"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = text.Get("Purchase_OpenSource"),
            Style = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        dialog.Content = content;

        // The Store's purchase window opens once this dialog has closed: two modal windows
        // over the app at once is one too many.
        return await dialog.ShowAsync() == ContentDialogResult.Primary && await PurchaseAsync();
    }

    /// <summary>The Store's purchase window, then a toast saying how it went.</summary>
    public static async Task<bool> PurchaseAsync()
    {
        var (outcome, error) = await StoreLicense.PurchaseAsync();
        switch (outcome)
        {
            case PurchaseOutcome.Purchased:
                ShellPage.Current?.ShowToast(AppText.Strings.Get("Toast_Purchased"));
                return true;
            case PurchaseOutcome.Failed:
                ShellPage.Current?.ShowToast(error ?? AppText.Strings.Get("Toast_PurchaseFailed"), InfoBarSeverity.Error);
                return false;
            default:
                return false;
        }
    }

    // A grid, not a horizontal panel, so a long title wraps at larger text sizes.
    private static Grid TitleWithAppIcon(string title)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/AppIcon.48.png")), Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Top });
        var text = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    // Each line wraps, so a size stays whole in a narrow tile at larger text sizes.
    private static Border StatTile(string caption, string? value, string rangeLabel)
    {
        var lines = new StackPanel { Spacing = 2 };
        lines.Children.Add(new TextBlock { Text = caption, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        if (value is not null)
            lines.Children.Add(new TextBlock { Text = value, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        lines.Children.Add(new TextBlock { Text = rangeLabel, Style = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        return new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(8),
            Background = XamlFunctions.ThemeBrush("CardBackgroundFillColorSecondaryBrush"),
            BorderBrush = XamlFunctions.ThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = lines,
        };
    }
}
