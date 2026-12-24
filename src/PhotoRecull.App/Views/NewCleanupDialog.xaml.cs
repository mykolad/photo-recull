using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.ViewModels;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.Views;

public sealed partial class TargetChoice(TargetSettings target, Action selectionChanged) : ObservableObject
{
    public TargetSettings Target { get; } = target;

    public string Glyph => ShellPage.TargetGlyph(Target);

    public string Name => Target.Name;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;

    partial void OnIsSelectedChanged(bool value) => selectionChanged();
}

public sealed partial class NewCleanupDialog : ContentDialog, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public NewCleanupDialog()
    {
        var settings = AppServices.Database.LoadSettings();
        TakeoutFolder = settings.TakeoutFolder;
        UsesTakeout = TakeoutFolder is not null;
        TargetChoices = settings.Targets
            .Select(t => new TargetChoice(t, () => OnPropertyChanged(nameof(HasSelectedTarget))))
            .ToList();
        var lastCleanupEnd = CleanupNeighbors.For(AppServices.Database.LoadCleanups(), null).PreviousCleanupEnd;
        PickerStartHint = lastCleanupEnd is { } end
            ? AppText.Strings.Format("NewCleanup_StartAfterLast", DateRangeLabel.FormatDay(end), DateRangeLabel.FormatDay(end.AddDays(1)))
            : null;
        InitializeComponent();
    }

    public IReadOnlyList<TargetChoice> TargetChoices { get; }

    public string? PickerStartHint { get; }

    public bool HasSelectedTarget => TargetChoices.Any(t => t.IsSelected);

    public GooglePhotosSettingsViewModel GooglePhotos { get; } = new();

    // A Google Takeout export, or else the photos are selected in Google's Photos Picker.
    public bool UsesTakeout
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            OnPropertyChanged(nameof(UsesTakeout));
            OnPropertyChanged(nameof(UsesPicker));
            OnPropertyChanged(nameof(IsTakeoutFolderVisible));
        }
    }

    public bool UsesPicker
    {
        get => !UsesTakeout;
        set => UsesTakeout = !value;
    }

    public bool IsTakeoutFolderVisible => UsesTakeout && TakeoutFolder is not null;

    // Chosen in Setup: read as soon as the cleanup starts. Without one, the cleanup asks.
    public string? TakeoutFolder { get; private set; }

    // A newer export goes to a new folder, usually.
    private async void OnChangeTakeoutFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (await Pickers.PickFolderAsync() is not { } folder)
            return;
        TakeoutFolder = folder;
        AppServices.Database.SaveSettings(AppServices.Database.LoadSettings() with { TakeoutFolder = folder });
        OnPropertyChanged(nameof(TakeoutFolder));
        OnPropertyChanged(nameof(IsTakeoutFolderVisible));
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public IReadOnlyList<TargetSettings> SelectedTargets => TargetChoices.Where(t => t.IsSelected).Select(t => t.Target).ToList();
}
