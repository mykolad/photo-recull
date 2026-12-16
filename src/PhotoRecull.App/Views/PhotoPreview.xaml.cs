using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.ViewModels;
using FocusManager = Microsoft.UI.Xaml.Input.FocusManager;
using VirtualKey = Windows.System.VirtualKey;

namespace PhotoRecull.App.Views;

// The large preview over Review and the review folder: the photo, why it goes or stays,
// its details, and what can be done with it. It acts as a modal: the page disables what's
// under it, focus moves into it when it opens and goes back to where it was when it closes.
public sealed partial class PhotoPreview : UserControl
{
    public static readonly DependencyProperty PreviewProperty = DependencyProperty.Register(
        nameof(Preview), typeof(PhotoPreviewViewModel), typeof(PhotoPreview),
        new PropertyMetadata(null, (d, e) => ((PhotoPreview)d).OnPreviewChanged((PhotoPreviewViewModel?)e.OldValue, (PhotoPreviewViewModel?)e.NewValue)));

    private readonly Windows.UI.ViewManagement.UISettings _systemColors = new();
    private Control? _focusedBefore;
    private object? _openedFrom;

    public PhotoPreview()
    {
        InitializeComponent();
        // The pill's and the Why box's brushes are looked up for the current theme.
        ActualThemeChanged += (_, _) => Bindings.Update();
        Loaded += (_, _) => _systemColors.ColorValuesChanged += OnSystemColorsChanged;
        Unloaded += (_, _) => _systemColors.ColorValuesChanged -= OnSystemColorsChanged;
    }

    public PhotoPreviewViewModel? Preview
    {
        get => (PhotoPreviewViewModel?)GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    // Closed, and the control that had focus before is gone or shows another photo now:
    // the page puts focus somewhere sensible. The argument is the photo Preview was opened from.
    public event EventHandler<object?>? FocusLost;

    // Raised off the UI thread.
    private void OnSystemColorsChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => Bindings.Update());

    private void OnPreviewChanged(PhotoPreviewViewModel? previous, PhotoPreviewViewModel? current)
    {
        if (previous is not null)
        {
            previous.PreviewOpening -= OnPreviewOpening;
            previous.PropertyChanged -= OnPreviewPropertyChanged;
        }
        if (current is not null)
        {
            current.PreviewOpening += OnPreviewOpening;
            current.PropertyChanged += OnPreviewPropertyChanged;
        }
    }

    // Before the page under the preview is disabled, which takes focus away.
    private void OnPreviewOpening(object? sender, EventArgs e)
    {
        _focusedBefore = FocusManager.GetFocusedElement(XamlRoot) as Control;
        _openedFrom = _focusedBefore?.DataContext;
    }

    private void OnPreviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PhotoPreviewViewModel.PreviewTile) || Preview is null)
            return;
        if (Preview.IsPreviewOpen)
        {
            DispatcherQueue.TryEnqueue(MoveFocusInside);
            return;
        }
        var (focusedBefore, openedFrom) = (_focusedBefore, _openedFrom);
        (_focusedBefore, _openedFrom) = (null, null);
        // Low priority: after the photos are laid out again, if they changed.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (focusedBefore is { IsLoaded: true } && ReferenceEquals(focusedBefore.DataContext, openedFrom))
                focusedBefore.Focus(FocusState.Programmatic);
            else
                FocusLost?.Invoke(this, openedFrom);
        });
    }

    // On opening, and after an action: its button was disabled while it ran.
    private void MoveFocusInside()
    {
        if (Preview is { IsPreviewOpen: true } && !HasFocusInside())
            ClosePreviewButton.Focus(FocusState.Programmatic);
    }

    private bool HasFocusInside()
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (focused is not null && focused != this)
            focused = VisualTreeHelper.GetParent(focused);
        return focused is not null;
    }

    // Called by the page, so the keys work wherever focus is.
    public void HandleKey(KeyRoutedEventArgs e)
    {
        if (Preview is not { IsPreviewOpen: true } preview)
            return;
        var command = e.Key switch
        {
            VirtualKey.Left => preview.ShowPreviousPreviewCommand,
            VirtualKey.Right => preview.ShowNextPreviewCommand,
            VirtualKey.K when preview.ActsWithKeepKey => preview.ActInPreviewCommand,
            VirtualKey.O => preview.OpenOriginalInPreviewCommand,
            VirtualKey.F => preview.ShowInFolderInPreviewCommand,
            VirtualKey.Escape => preview.ClosePreviewCommand,
            _ => null,
        };
        if (command is null)
            return;
        if (command.CanExecute(null))
            command.Execute(null);
        e.Handled = true;
    }
}
