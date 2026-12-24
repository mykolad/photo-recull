using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.ViewModels;

// The preview's status pill, which also tints its Why box.
public enum ReviewPill { ToRemove, Stays, KeptByYou, Skipped, InReviewFolder }

// A photo as the preview shows it: one of Review's, or one waiting in the review folder.
public abstract partial class PreviewedPhoto : ObservableObject
{
    public abstract string FileName { get; }
    public abstract string FullPath { get; }
    public abstract DateTimeOffset? TakenAt { get; }
    // As PhotoFile.TimestampSource.
    public abstract string? TakenAtSource { get; }
    public abstract long SizeBytes { get; }
    public abstract string? VideoOfLivePhoto { get; }
    public abstract ImageSource? Thumbnail { get; protected set; }

    public abstract ReviewPill StatusPill { get; }
    public abstract string WhyText { get; }

    // Where its files are, one per backup.
    public abstract string FilesText { get; }

    // What the preview's first button does with the photo.
    public abstract bool HasAction { get; }
    public abstract string ActionText { get; }

    public virtual bool IsInBurst => false;
    public virtual string BurstPositionText { get; set; } = "";

    // The photo that decided this one, to compare.
    public virtual PreviewedPhoto? DecidingPhoto => null;
    public bool HasDecidingPhoto => DecidingPhoto is not null;
    public virtual string DecidingPhotoTitle => "";
    public virtual string DecidingPhotoDetail => "";

    public bool IsVideo => Thumbnails.IsVideo(FullPath);

    public string StatusPillText => StatusPill switch
    {
        ReviewPill.ToRemove => AppText.Strings.Get("Preview_PillToRemove"),
        ReviewPill.KeptByYou => AppText.Strings.Get("Preview_PillKeptByYou"),
        ReviewPill.Skipped => AppText.Strings.Get("Preview_PillSkipped"),
        ReviewPill.InReviewFolder => AppText.Strings.Get("Status_Staged"),
        _ => AppText.Strings.Get("Preview_PillStays"),
    };

    public string TimeSourceLabel => TakenAtSource switch
    {
        "filename" => AppText.Strings.Get("Preview_TimeFromFileName"),
        "exif" => "EXIF",
        "video" => AppText.Strings.Get("Preview_TimeFromVideo"),
        _ => AppText.Strings.Get("Review_NoCaptureTime"),
    };

    public string LocalTimeText => TakenAt is { } time
        ? time.ToLocalTime().ToString(AppText.Strings.Get("Pattern_PreviewWhen"), DisplayLanguage.Culture)
        : AppText.Strings.Get("Preview_Unknown");

    public string UtcTimeText => TakenAt is { } time
        ? time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC"
        : AppText.Strings.Get("Preview_Unknown");

    public string TypeAndSizeText
    {
        get
        {
            var type = IsVideo ? AppText.Strings.Get("Review_VideoBadge") : Extension(FullPath);
            if (VideoOfLivePhoto is { } video)
                type = AppText.Strings.Format("Preview_LivePhotoType", type, Extension(video));
            return $"{type} · {FileSizeText.Format(SizeBytes)}";
        }
    }

    private static string Extension(string path) => Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

    [RelayCommand]
    private void OpenOriginal() => BrowserLauncher.Open(FullPath);

    [RelayCommand]
    private void ShowInFolder() => FileExplorer.ShowInFolder(FullPath);
}
