using System.Globalization;
using Microsoft.Data.Sqlite;
using PhotoRecull.App.Localization;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.App.Services;

// Keeps the library's backup up to date while the app is open. All file work is off the UI
// thread: the folder can be a network one, or OneDrive can have to download the file first.
internal sealed class LibraryBackupService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(20);

    // Within a minute, as Settings says, however busy the library is.
    private const int MostChecksBeforeSaving = 3;

    private readonly LibraryBackup _backup;
    private readonly ThisPcFile _thisPc;
    private bool _isKeepingSaved;
    private int _failuresInARow;
    private string? _toldAbout;

    public LibraryBackupService(AppStateDatabase library, ThisPcFile thisPc)
    {
        _thisPc = thisPc;
        _backup = new LibraryBackup(library, thisPc, Environment.MachineName, OneDriveFolders.ByAccount);
    }

    public bool IsOn => _thisPc.Current is { IsBackupOn: true, BackupFolder: not null };

    public string? Folder => _thisPc.Current.BackupFolder;

    public DateTimeOffset? LastSavedAt => _thisPc.Current.LastBackupAt;

    public static string? SuggestedFolder =>
        OneDriveFolders.ForBackup() is { } oneDrive ? LibraryBackup.SuggestedFolderIn(oneDrive) : null;

    public LibraryBackupCheck LastCheck { get; private set; } = new(LibraryBackupStatus.Off);

    // Why the last check or save didn't work, or null.
    public string? Failure { get; private set; }

    public event EventHandler? Changed;

    public static string TimeText(DateTimeOffset time) => time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    // What needs the user, in words, or null while all is well.
    public string? ProblemText => Failure is { } failure ? AppText.Strings.Format("Backup_Failed", failure) : LastCheck.Status switch
    {
        LibraryBackupStatus.ReadyToRestore or LibraryBackupStatus.BothChanged =>
            AppText.Strings.Format("Backup_OtherIsNewer", LastCheck.Backup!.ComputerName),
        LibraryBackupStatus.NeedsNewerApp => AppText.Strings.Get("Backup_NeedsNewerApp"),
        LibraryBackupStatus.Damaged => AppText.Strings.Get("Backup_Damaged"),
        LibraryBackupStatus.FolderMissing => AppText.Strings.Get("Backup_FolderMissing"),
        _ => null,
    };

    public Task<LibraryBackupCheck> CheckAsync() => RunAsync(_backup.Check);

    public Task<LibraryBackupCheck> SaveAsync(LibraryBackupCheck? toReplace = null) => RunAsync(() => _backup.Save(toReplace));

    public async Task<LibraryBackupCheck> TurnOnAsync(string folder) =>
        await RunAsync(() =>
        {
            _backup.TurnOn(folder);
            return _backup.Save();
        });

    public async Task TurnOffAsync() =>
        await RunAsync(() =>
        {
            _backup.TurnOff();
            return new(LibraryBackupStatus.Off);
        });

    // On a new PC, or when the app was installed again: the backup to carry on from.
    public async Task<FetchedBackup?> FetchToTakeUnaskedAsync()
    {
        if (!_thisPc.Current.TakesBackupUnasked)
            return null;
        try
        {
            return await Task.Run(() => (Folder ?? SuggestedFolder) is { } folder ? _backup.Fetch(folder) : null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    }

    // False if it couldn't be: Failure says why.
    public async Task<bool> RestoreFetchedAsync(FetchedBackup fetched)
    {
        await RunAsync(() => new(LibraryBackupStatus.UpToDate, _backup.RestoreFetched(fetched)));
        return Failure is null;
    }

    // False if it couldn't be: Failure says why.
    public async Task<bool> StartEmptyAsync()
    {
        await RunAsync(() =>
        {
            _backup.StartEmpty();
            return new(LibraryBackupStatus.Off);
        });
        return Failure is null;
    }

    public void Decline() => _backup.Decline();

    public void StartAfresh() => _backup.StartAfresh();

    public async Task DeleteAsync() =>
        await RunAsync(_backup.Delete);

    // The backup now used here, or null if it couldn't be: Failure says why, or LastCheck has
    // the one that came in the expected one's place.
    public async Task<LibraryBackupInfo?> RestoreAsync(LibraryBackupInfo? expected, bool isChosen)
    {
        LibraryBackupInfo? restored = null;
        await RunAsync(() =>
        {
            restored = _backup.Restore(expected, isChosen);
            return restored is null ? _backup.Check() : new(LibraryBackupStatus.UpToDate, restored);
        });
        return Failure is null ? restored : null;
    }

    // Null too for one that can't be read.
    public Task<LibraryBackupInfo?> FindAsync(string folder) => Task.Run(() =>
    {
        try
        {
            return _backup.Find(folder);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    });

    public Task<List<string>> FoldersMissingHereAsync() => Task.Run(_backup.FoldersMissingHere);

    // Whether they're used now: Failure says why not.
    public async Task<bool> UseFoldersInsteadAsync(IReadOnlyDictionary<string, string> hereByMissingFolder)
    {
        await RunAsync(() =>
        {
            _backup.UseFoldersInstead(hereByMissingFolder);
            return _backup.Check();
        });
        return Failure is null;
    }

    private async Task<LibraryBackupCheck> RunAsync(Func<LibraryBackupCheck> work)
    {
        try
        {
            LastCheck = await Task.Run(work);
            Failure = null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // An earlier check may be of another folder.
            LastCheck = new(LibraryBackupStatus.Unknown);
            Failure = ex.Message;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return LastCheck;
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException or NotSupportedException or ArgumentException;

    // Saves once the library has been left alone for a moment, and notices another PC's.
    public async void KeepSaved()
    {
        if (_isKeepingSaved)
            return;
        _isKeepingSaved = true;
        Stamp? last = null;
        Stamp? settled = null;
        int checksWithChanges = 0;
        while (true)
        {
            await Task.Delay(CheckInterval);
            if (!IsOn || AppServices.IsRunInProgress)
                continue;
            var folder = Folder!;
            // One that can't be read is saved to all the same: that works, or says what's wrong.
            var now = await Task.Run(() => Stamp.OfOrNull(folder));
            bool isStill = now == last;
            last = now;
            if (now is not null && now == settled && Failure is null)
            {
                checksWithChanges = 0;
                continue;
            }
            if (!isStill && ++checksWithChanges < MostChecksBeforeSaving)
                continue;
            checksWithChanges = 0;
            var check = await SaveAsync();
            // A folder that's back, empty, looks the same as before: it's tried each time.
            if (Failure is null && check.Status is not (LibraryBackupStatus.ReadyToSave or LibraryBackupStatus.FolderMissing))
                settled = now;
            _failuresInARow = Failure is null ? 0 : _failuresInARow + 1;
            // OneDrive can hold the file for a moment: the next try usually works.
            if (_failuresInARow is 0 or >= 3)
                TellOnce();
        }
    }

    // Each problem once, not at every check.
    public void TellOnce()
    {
        if (ProblemText is { } problem && problem != _toldAbout)
            Views.ShellPage.Current?.ShowToast(problem, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
        _toldAbout = ProblemText;
    }

    // When the library and its backup were last written.
    private readonly record struct Stamp(DateTime Library, DateTime Log, DateTime Backup)
    {
        public static Stamp? OfOrNull(string folder)
        {
            try
            {
                return new(
                    File.GetLastWriteTimeUtc(AppDataPaths.DatabaseFile),
                    File.GetLastWriteTimeUtc(AppDataPaths.DatabaseFile + "-wal"),
                    File.GetLastWriteTimeUtc(Path.Combine(folder, LibraryBackup.FileName)));
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return null;
            }
        }
    }
}
