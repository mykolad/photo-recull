using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PhotoRecull.Core.Storage;

public sealed record LibraryBackupInfo(
    Guid Id,
    DateTimeOffset SavedAt,
    string ComputerId,
    string ComputerName,
    string Fingerprint,
    Dictionary<string, string> OneDriveFolders)
{
    public Dictionary<string, int> SavesOfEachPc { get; init; } = [];

    public bool HasEverySaveOf(ThisPc pc) => pc.SavesOfEachPc.All(s => SavesOfEachPc.GetValueOrDefault(s.Key) >= s.Value);

    public int Cleanups { get; init; }
}

public enum LibraryBackupStatus
{
    Off,
    UpToDate,
    // Only this PC's library changed since the two were the same, or there's no backup yet.
    ReadyToSave,
    // Another PC saved a newer library, and nothing changed here.
    ReadyToRestore,
    // Both changed: the user chooses.
    BothChanged,
    // Saved by a newer PhotoRecull, which this one can't read.
    NeedsNewerApp,
    FolderMissing,
    Damaged,
    // The last try failed, so nothing is known that could be acted on.
    Unknown,
}

// Revision tells the very file that was checked, one that can't be read too.
public sealed record LibraryBackupCheck(LibraryBackupStatus Status, LibraryBackupInfo? Backup = null, string? Revision = null);

// One copy of the library and settings in a folder that OneDrive, say, takes to the user's
// other PCs. Used from one PC at a time, not kept in step while two are open: a PC never
// replaces a copy it hasn't seen without the user choosing to.
public sealed class FetchedBackup(string folder, LibraryBackupInfo info, string copyPath, IDisposable copy) : IDisposable
{
    public string Folder { get; } = folder;
    public LibraryBackupInfo Info { get; } = info;
    public string CopyPath { get; } = copyPath;

    public void Dispose() => copy.Dispose();
}

public sealed class LibraryBackup(
    AppStateDatabase library, ThisPcFile thisPc, string computerName, Func<Dictionary<string, string>> oneDriveFolders)
{
    public const string FileName = "photorecull-backup.db";
    public const string ReplacedFileName = "photorecull-backup.previous.db";

    // Of one PC only: the Google sign-in (encrypted for its Windows account besides), its
    // browser, its developer credentials file, where the user said its folders are, and what
    // it calls those of the backup.
    private const string OwnSettings =
        $"'SignInBrowser', 'DeveloperCredentialsPath', '{AppStateDatabase.LastFolderChoiceSetting}', '{NamesHereSetting}'";
    private const string NamesHereSetting = "FolderNamesHere";

    private readonly Lock _working = new();
    private readonly string _dataFolder = Path.GetDirectoryName(Path.GetFullPath(library.DatabasePath))!;

    public static string SuggestedFolderIn(string oneDriveFolder) => Path.Combine(oneDriveFolder, "Apps", "PhotoRecull");

    public string LibraryBeforeRestorePath => Path.Combine(_dataFolder, "photorecull.before-restore.db");

    // The one the user didn't choose, kept until they choose again: a backup taken without
    // asking doesn't replace it.
    public string LibraryNotChosenPath => Path.Combine(_dataFolder, "photorecull.not-chosen.db");

    public static bool ExistsIn(string folder) => File.Exists(Path.Combine(folder, FileName));

    // What the backup in a folder holds, or null if there's none that can be read.
    public LibraryBackupInfo? Find(string folder)
    {
        using var fetched = Fetch(folder);
        return fetched?.Info;
    }

    // The whole backup, copied to this PC: the only part that waits for OneDrive or a network
    // drive. Nothing is changed by it and nothing waits for it, so it can be given up on.
    public FetchedBackup? Fetch(string folder)
    {
        var copy = CopyOf(folder);
        if (copy is not null && TryReadInfo(copy.Path, out var info, out _))
            return new(folder, info, copy.Path, copy);
        copy?.Dispose();
        return null;
    }

    // For a library not set up yet: turns backing up on there, and uses what was fetched.
    public LibraryBackupInfo RestoreFetched(FetchedBackup fetched)
    {
        lock (_working)
        {
            FinishFolderChoice();
            var before = thisPc.Current;
            thisPc.Update(p => TurnedOn(p, fetched.Folder));
            try
            {
                RestoreFrom(fetched.CopyPath, fetched.Info, isChosen: false);
            }
            catch
            {
                thisPc.Update(p => p with { IsBackupOn = false, BackupFolder = before.BackupFolder });
                throw;
            }
            return fetched.Info;
        }
    }

    public LibraryBackupCheck Check()
    {
        lock (_working)
        {
            FinishFolderChoice();
            var pc = thisPc.Current;
            if (!pc.IsBackupOn || pc.BackupFolder is null)
                return new(LibraryBackupStatus.Off);
            if (!Directory.Exists(pc.BackupFolder) && !CanBeMadeAgain(pc.BackupFolder))
                return new(LibraryBackupStatus.FolderMissing);
            WatchedFile.KeepLeftovers(Path.Combine(pc.BackupFolder, FileName));
            using var copy = CopyOf(pc.BackupFolder);
            if (copy is null)
                return new(LibraryBackupStatus.ReadyToSave);
            var revision = WatchedFile.HashOf(copy.Path);
            if (!TryReadInfo(copy.Path, out var backup, out bool isNewer))
                return new(isNewer ? LibraryBackupStatus.NeedsNewerApp : LibraryBackupStatus.Damaged, Revision: revision);

            var fingerprint = FingerprintOf(library.DatabasePath);
            // The same library, or one saved here but cut off before this PC noted it.
            if (backup.Id != pc.LastBackupId && (backup.Fingerprint == fingerprint || backup.Id == pc.BackupBeingSaved))
            {
                thisPc.Update(p => p.WithBackup(backup, backup.Fingerprint));
                pc = thisPc.Current;
            }
            bool isBackupNew = backup.Id != pc.LastBackupId;
            bool isLibraryChanged = fingerprint != pc.LastFingerprint;
            return new((isBackupNew, isLibraryChanged) switch
            {
                (false, false) => LibraryBackupStatus.UpToDate,
                (false, true) => LibraryBackupStatus.ReadyToSave,
                (true, false) when backup.HasEverySaveOf(pc) => LibraryBackupStatus.ReadyToRestore,
                // Or saved by a PC that hadn't got this one's last save yet.
                (true, _) => LibraryBackupStatus.BothChanged,
            }, backup, revision);
        }
    }

    // Saves the library if it changed, unless that would replace another PC's. toReplace is
    // what the user saw when choosing to: only that one is replaced, and kept beside the new.
    public LibraryBackupCheck Save(LibraryBackupCheck? toReplace = null)
    {
        lock (_working)
        {
            var check = Check();
            bool isReplacing = toReplace is not null && toReplace.Revision == check.Revision
                && check.Status is LibraryBackupStatus.ReadyToRestore or LibraryBackupStatus.BothChanged or LibraryBackupStatus.Damaged;
            // A library not set up yet, or a fresh one made for a damaged one, holds nothing
            // that should take a backup's place.
            if ((check.Status != LibraryBackupStatus.ReadyToSave && !isReplacing) || library.LoadSettings().SetupCompletedAt is null)
                return check;

            using var copy = new TemporaryFile(_dataFolder);
            using (var source = Open(library.DatabasePath))
                Execute(source, "VACUUM INTO $path", ("$path", copy.Path));
            var fingerprint = FingerprintOf(copy.Path);
            // The other PCs get the folders under the names they know, and this one can apply
            // its own again to whatever comes back.
            var copied = new AppStateDatabase(copy.Path, thisPc.Current.ComputerId);
            var movedFolders = MovedFolders.ThatCanBeTakenBack(thisPc.Current.MovedFolders, copied.LoadEveryPath());
            copied.MovePaths(new MovedFolders(movedFolders).Reversed());
            var namesInBackups = NamesInBackups(copy.Path);
            copied.MovePaths(new MovedFolders(namesInBackups));
            int saveNumber = thisPc.Current.LastSaveNumber + 1;
            // One replaced knowingly counts as seen, or its PC would be asked in turn.
            var savesOfEachPc = thisPc.Current.SavesOfEachPc.Concat(isReplacing ? check.Backup?.SavesOfEachPc ?? [] : [])
                .GroupBy(s => s.Key).ToDictionary(s => s.Key, s => s.Max(n => n.Value));
            savesOfEachPc[thisPc.Current.ComputerId] = saveNumber;
            LibraryBackupInfo saved;
            using (var backup = Open(copy.Path))
            {
                // Photos are being moved: the next save has them all.
                if (Scalar(backup, "SELECT COUNT(*) FROM runs WHERE status = 'InProgress'") is > 0L)
                    return check;
                saved = new LibraryBackupInfo(Guid.NewGuid(), DateTimeOffset.Now, thisPc.Current.ComputerId, computerName,
                    fingerprint, FoldersOfAccounts(namesInBackups))
                {
                    SavesOfEachPc = savesOfEachPc,
                };
                // The last VACUUM leaves nothing of what was deleted in the file.
                Execute(backup, $"""
                    PRAGMA journal_mode = DELETE;
                    DELETE FROM google_token;
                    DELETE FROM settings WHERE key IN ({OwnSettings});
                    CREATE TABLE backup_info (json TEXT NOT NULL);
                    """);
                Execute(backup, "INSERT INTO backup_info (json) VALUES ($json)", ("$json", JsonSerializer.Serialize(saved)));
                Execute(backup, "VACUUM");
            }

            var folder = thisPc.Current.BackupFolder!;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, FileName);
            File.Copy(copy.Path, path + ".tmp", overwrite: true);
            thisPc.Update(p => p with { LastSaveNumber = saveNumber, BackupBeingSaved = saved.Id, MovedFoldersOnceSaved = movedFolders });
            // A damaged one doesn't take the place of a library kept before.
            var keepAs = check.Status == LibraryBackupStatus.Damaged ? WatchedFile.RecoveryNameFor(path) : Path.Combine(folder, ReplacedFileName);
            if (!WatchedFile.TryReplace(path, path + ".tmp", check.Revision, WatchedFile.HashOf, isReplacing, keepAs))
            {
                thisPc.Update(p => p.WithoutBackupBeingSaved());
                return Check();
            }
            thisPc.Update(p => p.WithBackup(saved, saved.Fingerprint));
            return new(LibraryBackupStatus.UpToDate, saved);
        }
    }

    // Replaces this PC's library with the backup, keeping its own sign-in. The library
    // replaced stays in the data folder. isChosen: the user chose the backup over this library.
    // Null if the backup is no longer the expected one.
    public LibraryBackupInfo? Restore(LibraryBackupInfo? expected = null, bool isChosen = false)
    {
        lock (_working)
        {
            FinishFolderChoice();
            using var copy = CopyOf(thisPc.Current.BackupFolder!) ?? throw new FileNotFoundException();
            if (!TryReadInfo(copy.Path, out var backup, out _))
                throw new InvalidDataException();
            if (expected is not null && expected.Id != backup.Id)
                return null;
            RestoreFrom(copy.Path, backup, isChosen);
            return backup;
        }
    }

    private void RestoreFrom(string copyPath, LibraryBackupInfo backup, bool isChosen)
    {
        var restored = new AppStateDatabase(copyPath, thisPc.Current.ComputerId);
        var oneDriveHere = oneDriveFolders();
        var shared = backup.OneDriveFolders.Where(f => oneDriveHere.ContainsKey(f.Key)).ToList();
        var namesHere = NamesHere(restored.LoadEveryPath(), backup.OneDriveFolders, oneDriveHere);
        restored.MovePaths(new MovedFolders(namesHere));
        restored.MovePaths(new MovedFolders(thisPc.Current.MovedFoldersFor(backup)));

        // Trust in a folder ends before the library that ends it is here: if that can't be
        // saved, nothing is replaced.
        var sharedHere = shared.Select(f => oneDriveHere[f.Key]).ToList();
        var stillShared = thisPc.Current.SharedOneDriveFolders.Intersect(sharedHere, StringComparer.OrdinalIgnoreCase).ToList();
        if (stillShared.Count < thisPc.Current.SharedOneDriveFolders.Count)
            thisPc.Update(p => p with { SharedOneDriveFolders = stillShared });

        using (var source = Open(copyPath))
        {
            Execute(source, "ATTACH $library AS here", ("$library", library.DatabasePath));
            Execute(source, $"""
                DROP TABLE backup_info;
                INSERT INTO google_token SELECT * FROM here.google_token;
                INSERT INTO settings SELECT * FROM here.settings WHERE key IN ({OwnSettings});
                DETACH here;
                """);
            Execute(source, "INSERT OR REPLACE INTO settings (key, value) VALUES ($key, $folders)",
                ("$key", NamesHereSetting), ("$folders", JsonSerializer.Serialize(namesHere)));
            PutInPlaceOfLibrary(source, isChosen ? LibraryNotChosenPath : LibraryBeforeRestorePath);
        }
        try
        {
            thisPc.Update(p => p.WithBackup(backup, FingerprintOf(library.DatabasePath)) with
            {
                // Not those of an earlier restore: another account can have the place now.
                SharedOneDriveFolders = sharedHere,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            // The library is replaced all the same, and callers have to know that. Without
            // the note, the next check at worst asks which library to use.
        }
    }

    // Setup starts over with nothing in the library but this PC's sign-in. The library there
    // was stays in the data folder, and its backup where it is.
    public void StartEmpty()
    {
        lock (_working)
        {
            FinishFolderChoice();
            using var file = new TemporaryFile(_dataFolder);
            _ = new AppStateDatabase(file.Path, thisPc.Current.ComputerId);
            using (var empty = Open(file.Path))
            {
                Execute(empty, "ATTACH $library AS here", ("$library", library.DatabasePath));
                Execute(empty, """
                    INSERT INTO google_token SELECT * FROM here.google_token;
                    INSERT INTO settings SELECT * FROM here.settings WHERE key IN ('SignInBrowser', 'DeveloperCredentialsPath');
                    DETACH here;
                    """);
                // First: an empty library is never to be saved over the backup unasked.
                var before = thisPc.Current;
                StartAfresh();
                Decline();
                try
                {
                    PutInPlaceOfLibrary(empty, LibraryNotChosenPath);
                }
                catch
                {
                    // The library is still the one there was, and goes on being backed up.
                    thisPc.Update(_ => before);
                    throw;
                }
            }
        }
    }

    private void PutInPlaceOfLibrary(SqliteConnection source, string keepLibraryAs)
    {
        using var destination = Open(library.DatabasePath);
        if (library.LoadSettings().SetupCompletedAt is not null)
        {
            using var replaced = new TemporaryFile(_dataFolder);
            Execute(destination, "VACUUM INTO $path", ("$path", replaced.Path));
            File.Copy(replaced.Path, keepLibraryAs, overwrite: true);
        }
        source.BackupDatabase(destination);
    }

    // In a backup, what's in OneDrive is named by its account. Each PC has the account's folder
    // elsewhere, and what's at the same path outside OneDrive on another PC is something else.
    private const string InAccount = "OneDrive:";

    // What the folders of a backup are called here. Of those that aren't here, one at a path
    // that's something else here gets a name of its own, so the two never mix.
    private static Dictionary<string, string> NamesHere(
        IReadOnlyCollection<string> pathsInBackup, Dictionary<string, string> foldersOfAccounts, Dictionary<string, string> oneDriveHere)
    {
        var names = oneDriveHere.ToDictionary(f => InAccount + f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(oneDriveHere.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var (account, folder) in foldersOfAccounts.Where(f => !oneDriveHere.ContainsKey(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            bool isFree = !IsUsed(folder) && !taken.Contains(folder)
                && !oneDriveHere.Values.Any(here => FileActions.IsSameOrInside(folder, here) || FileActions.IsSameOrInside(here, folder));
            names[InAccount + account] = isFree ? folder : NameLike(folder);
            taken.Add(names[InAccount + account]);
        }
        foreach (var here in oneDriveHere.Values.Distinct(StringComparer.OrdinalIgnoreCase).Where(IsUsed))
        {
            names[here] = NameLike(here);
            taken.Add(names[here]);
        }
        return names;

        bool IsUsed(string folder) => pathsInBackup.Any(path => MovedFolders.IsSameOrInside(path, folder));

        string NameLike(string folder)
        {
            for (int number = 2; ; number++)
            {
                var name = $"{Path.TrimEndingDirectorySeparator(folder)} ({number})";
                if (!taken.Contains(name) && !IsUsed(name) && !Directory.Exists(name))
                    return name;
            }
        }
    }

    private Dictionary<string, string> NamesInBackups(string libraryPath)
    {
        using var connection = Open(libraryPath);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Those the library was restored with go first: its paths have them.
        if (Scalar(connection, $"SELECT value FROM settings WHERE key = '{NamesHereSetting}'") is string json)
            foreach (var (inBackup, here) in JsonSerializer.Deserialize<Dictionary<string, string>>(json)!)
                names.TryAdd(here, inBackup);
        foreach (var (account, folder) in oneDriveFolders())
            names.TryAdd(folder, InAccount + account);
        return names;
    }

    // Those of accounts that aren't on this PC too: another one can have them.
    private static Dictionary<string, string> FoldersOfAccounts(Dictionary<string, string> namesInBackups)
    {
        var folders = new Dictionary<string, string>();
        foreach (var (folder, name) in namesInBackups.Where(n => n.Value.StartsWith(InAccount, StringComparison.Ordinal)))
            folders[name[InAccount.Length..]] = folder;
        return folders;
    }

    public void TurnOn(string folder)
    {
        lock (_working)
        {
            Directory.CreateDirectory(folder);
            thisPc.Update(p => TurnedOn(p, folder));
        }
    }

    private static ThisPc TurnedOn(ThisPc pc, string folder)
    {
        bool isSameFolder = string.Equals(folder, pc.BackupFolder, StringComparison.OrdinalIgnoreCase);
        return (isSameFolder ? pc : pc with { LastBackupId = null, LastFingerprint = null, LastBackupAt = null })
            with { IsBackupOn = true, BackupFolder = folder };
    }

    // For a library that starts from nothing, on a new PC or in place of a damaged one: a
    // backup already there is then never replaced without asking.
    public void StartAfresh()
    {
        lock (_working)
            thisPc.Update(p => p with
            {
                IsBackupOn = false, LastBackupId = null, LastFingerprint = null, LastBackupAt = null, BackupBeingSaved = null, MovedFoldersOnceSaved = null,
                SavesOfEachPc = [],
            });
    }

    // On this PC a backup is only used when the user says so, until one is in use again.
    public void Decline()
    {
        lock (_working)
            thisPc.Update(p => p with { AsksBeforeTakingBackup = true });
    }

    public void TurnOff()
    {
        lock (_working)
            thisPc.Update(p => p with { IsBackupOn = false });
    }

    // A folder that can't be reached stays as it is, to delete the backup in it later.
    public LibraryBackupCheck Delete()
    {
        lock (_working)
        {
            if (thisPc.Current.BackupFolder is { } folder)
            {
                if (Directory.Exists(folder))
                    foreach (var file in new[] { Path.Combine(folder, FileName), Path.Combine(folder, ReplacedFileName) }
                        .Concat(WatchedFile.CompanionsOf(Path.Combine(folder, FileName))))
                        File.Delete(file);
                else if (!CanBeMadeAgain(folder))
                    return new(LibraryBackupStatus.FolderMissing);
            }
            thisPc.Update(p => p with
            {
                IsBackupOn = false, BackupFolder = null, AsksBeforeTakingBackup = true, LastBackupId = null, LastFingerprint = null, LastBackupAt = null,
            });
            return new(LibraryBackupStatus.Off);
        }
    }

    // Backup folders that aren't on this PC. A network folder is one place by the same name
    // from any PC, so one that's missing is only not connected.
    public List<string> FoldersMissingHere() =>
        library.LoadSettings().Targets
            .Select(t => t.FolderPath)
            .Where(folder => !folder.StartsWith(@"\\", StringComparison.Ordinal) && !Directory.Exists(folder))
            .ToList();

    // Remembered, so the next library from the other PC is changed without asking.
    // All at once, as one can be where another was.
    public void UseFoldersInstead(IReadOnlyDictionary<string, string> hereByMissingFolder)
    {
        lock (_working)
        {
            FinishFolderChoice();
            var moved = new MovedFolders(hereByMissingFolder);
            // Where folders are here isn't a change to save. Worked out on a copy, so that a
            // change made to the library meanwhile still counts as one.
            string? fingerprintOnceMoved = null;
            using (var copy = new TemporaryFile(_dataFolder))
            {
                using (var source = Open(library.DatabasePath))
                    Execute(source, "VACUUM INTO $path", ("$path", copy.Path));
                if (FingerprintOf(copy.Path) == thisPc.Current.LastFingerprint)
                {
                    new AppStateDatabase(copy.Path, thisPc.Current.ComputerId).MovePaths(moved);
                    fingerprintOnceMoved = FingerprintOf(copy.Path);
                }
            }
            var choice = new FolderChoice(Guid.NewGuid(), hereByMissingFolder.ToDictionary(),
                fingerprintOnceMoved is null ? null : thisPc.Current.LastFingerprint, fingerprintOnceMoved);
            thisPc.Update(p => p with { FolderChoiceBeingMade = choice });
            library.MovePaths(moved, choice.Id);
            FinishFolderChoice();
        }
    }

    // The library and what's noted about this PC are two files. Until both know of the
    // choice, nothing is saved or restored: a backup would have this PC's folder names.
    private void FinishFolderChoice()
    {
        if (thisPc.Current.FolderChoiceBeingMade is not { } choice)
            return;
        bool wasMade = library.WasMovedFor(choice);
        thisPc.Update(p => !wasMade ? p with { FolderChoiceBeingMade = null } : p with
        {
            FolderChoiceBeingMade = null,
            LastFingerprint = choice.FingerprintOnceMoved is { } onceMoved && p.LastFingerprint == choice.FingerprintBefore ? onceMoved : p.LastFingerprint,
            MovedFolders = WithFoldersChosen(p.MovedFolders, choice.HereByMissingFolder),
            MovedFoldersOnceSaved = p.MovedFoldersOnceSaved is { } onceSaved ? WithFoldersChosen(onceSaved, choice.HereByMissingFolder) : null,
        });
    }

    // Kept by the names backups have. One chosen before can be missing in turn, and leads to
    // where it is now.
    private static Dictionary<string, string> WithFoldersChosen(
        Dictionary<string, string> chosenBefore, IReadOnlyDictionary<string, string> hereByMissingFolder)
    {
        var moved = new MovedFolders(hereByMissingFolder);
        var nameInBackup = new MovedFolders(chosenBefore).Reversed();
        var all = chosenBefore.ToDictionary(f => f.Key, f => moved.PathNow(f.Value), StringComparer.OrdinalIgnoreCase);
        foreach (var (missingFolder, folderHere) in hereByMissingFolder)
            all[nameInBackup.PathNow(missingFolder)] = folderHere;
        return all;
    }

    // A folder deleted in OneDrive can be made again; a drive that isn't connected can't, and
    // neither can one in a OneDrive that's no longer on this PC.
    private bool CanBeMadeAgain(string folder) =>
        oneDriveFolders().Values.Any(root => Directory.Exists(root) && FileActions.IsSameOrInside(folder, root));

    // Read from a copy: OneDrive can replace the file at any moment.
    private TemporaryFile? CopyOf(string folder)
    {
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path))
            return null;
        var copy = new TemporaryFile(_dataFolder);
        try
        {
            File.Copy(path, copy.Path);
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    private static bool TryReadInfo(string path, out LibraryBackupInfo info, out bool isNewer)
    {
        info = null!;
        isNewer = false;
        try
        {
            using var connection = Open(path);
            isNewer = Scalar(connection, "PRAGMA user_version") is long version && version > AppStateDatabase.SchemaVersion;
            if (isNewer || Scalar(connection, "PRAGMA quick_check") is not "ok"
                || Scalar(connection, "SELECT json FROM backup_info") is not string json
                || JsonSerializer.Deserialize<LibraryBackupInfo>(json) is not { OneDriveFolders: not null } read)
                return false;
            info = read with { Cleanups = Convert.ToInt32(Scalar(connection, "SELECT COUNT(*) FROM cleanups"), CultureInfo.InvariantCulture) };
            return true;
        }
        catch (Exception ex) when (ex is SqliteException or JsonException)
        {
            return false;
        }
    }

    private static string FingerprintOf(string databasePath)
    {
        using var connection = Open(databasePath);
        return FingerprintOf(connection);
    }

    // Of all the backup holds: the same for two libraries only when nothing differs.
    private static string FingerprintOf(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: true);
        var tables = new List<string>();
        using (var list = connection.CreateCommand())
        {
            list.CommandText = """
                SELECT name FROM sqlite_master
                WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT IN ('google_token', 'backup_info') ORDER BY name
                """;
            using var names = list.ExecuteReader();
            while (names.Read())
                tables.Add(names.GetString(0));
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        foreach (var table in tables)
        {
            writer.Write(table);
            using var rows = connection.CreateCommand();
            rows.CommandText = table == "settings"
                ? $"SELECT key, value FROM settings WHERE key NOT IN ({OwnSettings}) ORDER BY key"
                : $"SELECT * FROM {table} ORDER BY rowid";
            using var reader = rows.ExecuteReader();
            while (reader.Read())
            {
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    writer.Write(!reader.IsDBNull(i));
                    if (!reader.IsDBNull(i))
                        writer.Write(Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)!);
                }
                writer.Flush();
                hash.AppendData(buffer.GetBuffer(), 0, (int)buffer.Length);
                buffer.SetLength(0);
            }
        }
        writer.Flush();
        hash.AppendData(buffer.GetBuffer(), 0, (int)buffer.Length);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        Execute(connection, "PRAGMA busy_timeout = 5000");
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed class TemporaryFile(string folder) : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(folder, $"backup-{Guid.NewGuid():N}.tmp");

        public void Dispose()
        {
            foreach (var companion in new[] { "", "-wal", "-shm", "-journal" })
            {
                try
                {
                    File.Delete(Path + companion);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An antivirus scan, say, has it open; nothing else uses it.
                }
            }
        }
    }
}
