using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.ViewModels;

// A page of photos with a large preview over it: one photo at a time, the arrows walking
// through them in the order the page shows them.
public abstract partial class PhotoPreviewViewModel : ObservableObject
{
    private const int PreviewPixels = 1600;

    protected abstract IReadOnlyList<PreviewedPhoto> PhotosInOrder { get; }

    // Raised before the first photo is shown.
    public event EventHandler? PreviewOpening;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewOpen), nameof(PreviewKeysHint), nameof(PreviewPositionText))]
    public partial PreviewedPhoto? PreviewTile { get; set; }

    public bool IsPreviewOpen => PreviewTile is not null;

    [ObservableProperty]
    public partial ImageSource? PreviewImage { get; set; }

    public string PreviewWhyHeading { get; } = AppText.Strings.Get("Preview_Why").ToUpper(DisplayLanguage.Culture);

    // Whether K does what the first button does.
    public virtual bool ActsWithKeepKey => false;

    // Under the photo; K only does something for a photo that can be kept.
    public string PreviewKeysHint => ActsWithKeepKey && PreviewTile is { HasAction: true }
        ? AppText.Strings.Get("Preview_KeysHint")
        : AppText.Strings.Get("Preview_KeysHintNoKeep");

    public string PreviewPositionText => PreviewTile is null ? ""
        : AppText.Strings.Format("Preview_Position", PositionOf(PreviewTile) + 1, PhotosInOrder.Count);

    private int PositionOf(PreviewedPhoto photo)
    {
        for (int i = 0; i < PhotosInOrder.Count; i++)
            if (PhotosInOrder[i] == photo)
                return i;
        return -1;
    }

    [RelayCommand(CanExecute = nameof(CanActInPreview))]
    private void ActInPreview()
    {
        if (PreviewTile is { HasAction: true } photo)
            ActOn(photo);
    }

    protected abstract bool CanActInPreview();

    protected abstract void ActOn(PreviewedPhoto photo);

    [RelayCommand]
    private void ClosePreview() => PreviewTile = null;

    [RelayCommand]
    private void ShowNextPreview() => MovePreview(+1);

    [RelayCommand]
    private void ShowPreviousPreview() => MovePreview(-1);

    [RelayCommand]
    private void OpenOriginalInPreview() => PreviewTile?.OpenOriginalCommand.Execute(null);

    [RelayCommand]
    private void ShowInFolderInPreview() => PreviewTile?.ShowInFolderCommand.Execute(null);

    [RelayCommand]
    private void ShowDecidingPhoto()
    {
        if (PreviewTile?.DecidingPhoto is not { } deciding)
            return;
        if (PositionOf(deciding) < 0)
            ShowEveryPhoto();
        ShowPreview(deciding);
    }

    // For a deciding photo that the page's filter hides.
    protected virtual void ShowEveryPhoto()
    {
    }

    private void MovePreview(int step)
    {
        if (PreviewTile is null || PhotosInOrder.Count == 0)
            return;
        ShowPreview(PhotosInOrder[Math.Clamp(PositionOf(PreviewTile) + step, 0, PhotosInOrder.Count - 1)]);
    }

    protected async void ShowPreview(PreviewedPhoto photo)
    {
        if (PreviewTile is null)
            PreviewOpening?.Invoke(this, EventArgs.Empty);
        PreviewTile = photo;
        PreviewImage = photo.Thumbnail;
        var fullSize = await Thumbnails.LoadAsync(photo.FullPath, PreviewPixels);
        if (PreviewTile == photo && fullSize is not null)
            PreviewImage = fullSize;
    }
}
