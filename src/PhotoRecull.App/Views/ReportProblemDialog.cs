using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;

namespace PhotoRecull.App.Views;

/// <summary>
/// Settings › Report a problem: on GitHub, in public, or by email to the developer. Both open
/// outside the app with the details below filled in, and nothing is sent until the user sends
/// it there; PhotoRecull has no server of its own to send to.
/// </summary>
internal static class ReportProblemDialog
{
    private static bool _isOpen;

    public static async Task ShowAsync(XamlRoot xamlRoot)
    {
        // A second click while the report is put together: WinUI allows one open dialog.
        if (_isOpen)
            return;
        _isOpen = true;
        try
        {
            await ShowReportAsync(xamlRoot, await AppInfo.CreateProblemReportAsync());
        }
        finally
        {
            _isOpen = false;
        }
    }

    private static async Task ShowReportAsync(XamlRoot xamlRoot, ProblemReport report)
    {
        var text = AppText.Strings;
        var dialog = ConfirmDialogContent.Create(xamlRoot, text.Get("Report_Title"));
        dialog.PrimaryButtonText = text.Get("Report_OnGitHub");
        dialog.SecondaryButtonText = text.Get("Report_ByEmail");
        dialog.CloseButtonText = text.Get("Common_Cancel");
        dialog.DefaultButton = ContentDialogButton.Primary;

        var caption = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"];
        var content = new StackPanel { Spacing = 12, Width = 520 };
        content.Children.Add(new TextBlock { Text = text.Get("Report_Intro"), TextWrapping = TextWrapping.Wrap });

        var topics = new RadioButtons { Header = text.Get("Report_Topic"), SelectedIndex = 0 };
        topics.Items.Add(text.Get("Report_TopicBug"));
        topics.Items.Add(text.Get("Report_TopicTranslation"));
        topics.Items.Add(text.Get("Report_TopicIdea"));
        content.Children.Add(topics);

        content.Children.Add(new TextBox
        {
            Header = text.Get("Report_Details"),
            // Before Text: a single-line box cuts it at the first line break.
            AcceptsReturn = true,
            Text = report.Details,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
        });
        content.Children.Add(new TextBlock { Text = text.Get("Report_NothingPersonal"), Style = caption, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = text.Format("Report_EmailAddress", ProblemReport.SupportEmail),
            Style = caption,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });
        dialog.Content = content;

        var result = await dialog.ShowAsync();
        var topic = (ReportTopic)Math.Max(0, topics.SelectedIndex);
        switch (result)
        {
            case ContentDialogResult.Primary:
                await Windows.System.Launcher.LaunchUriAsync(new Uri(report.GitHubUrl(topic)));
                break;
            case ContentDialogResult.Secondary:
                // Without a mail app, Windows may open nothing: then the address, to copy.
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(report.MailtoUrl(topic))))
                    await ShowAddressAsync(xamlRoot, report.Details);
                break;
        }
    }

    private static async Task ShowAddressAsync(XamlRoot xamlRoot, string details)
    {
        var text = AppText.Strings;
        var dialog = ConfirmDialogContent.Create(xamlRoot, text.Get("Report_NoMailApp"));
        dialog.CloseButtonText = text.Get("Common_Close");
        var content = new StackPanel { Spacing = 12, Width = 520 };
        content.Children.Add(new TextBlock { Text = text.Get("Report_NoMailAppExplained"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBox { Text = ProblemReport.SupportEmail, IsReadOnly = true });
        content.Children.Add(new TextBox
        {
            Header = text.Get("Report_Details"),
            // Before Text: a single-line box cuts it at the first line break.
            AcceptsReturn = true,
            Text = details,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
        });
        dialog.Content = content;
        await dialog.ShowAsync();
    }
}
