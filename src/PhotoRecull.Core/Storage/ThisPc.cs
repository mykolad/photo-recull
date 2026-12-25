using System.Text.Json;

namespace PhotoRecull.Core.Storage;

// What only this PC knows, so it's kept beside the library rather than in it: which PC it
// is, and where its library is backed up to.
public sealed record ThisPc
{
    public string ComputerId { get; init; } = Guid.NewGuid().ToString("N");

    public bool IsBackupOn { get; init; }

    // Kept when backing up is turned off: the copy stays there until it's deleted.
    public string? BackupFolder { get; init; }

    // The user started with an empty library, finished Setup without a backup or deleted it.
    public bool AsksBeforeTakingBackup { get; init; }

    // Nor is one taken when backing up was turned off here: the copy left can be an old one.
    public bool TakesBackupUnasked => !AsksBeforeTakingBackup && (IsBackupOn || BackupFolder is null);

    // The backup this PC's library was last the same as, and the library's fingerprint then.
    public Guid? LastBackupId { get; init; }

    public string? LastFingerprint { get; init; }

    public DateTimeOffset? LastBackupAt { get; init; }

    // How many saves of each PC, by its id, the library here has in it. A backup without them
    // all was made from an older one, and replacing this library with it would lose them.
    public Dictionary<string, int> SavesOfEachPc { get; init; } = [];

    // Never used twice, so that a save another PC hasn't seen can't pass for one it has.
    public int LastSaveNumber { get; init; }

    // Noted before the backup is put in place, in case the app is cut off right after.
    public Guid? BackupBeingSaved { get; init; }

    // Folders of the user's other PCs, and where they said they are on this one. Only the
    // library here follows them: a backup has the paths as they were before.
    public Dictionary<string, string> MovedFolders { get; init; } = [];

    // Those that go with BackupBeingSaved: only once it's in place are the others forgotten.
    public Dictionary<string, string>? MovedFoldersOnceSaved { get; init; }

    // Noted before the library's paths are moved, in case the app is cut off before the rest is.
    public FolderChoice? FolderChoiceBeingMade { get; init; }

    // The folders of OneDrive accounts that the library last restored here came from too.
    public List<string> SharedOneDriveFolders { get; init; } = [];

    // What another PC's library says is in these is there: the same place, or the one the
    // user pointed to. Any other path can lead to something else on this PC.
    public List<string> FoldersSharedWithOtherPcs() => [.. SharedOneDriveFolders, .. MovedFolders.Values];

    public Dictionary<string, string> MovedFoldersFor(LibraryBackupInfo backup) =>
        backup.Id == BackupBeingSaved && MovedFoldersOnceSaved is { } onceSaved ? onceSaved : MovedFolders;

    public ThisPc WithBackup(LibraryBackupInfo backup, string fingerprint) => WithoutBackupBeingSaved() with
    {
        AsksBeforeTakingBackup = false,
        LastBackupId = backup.Id,
        LastFingerprint = fingerprint,
        LastBackupAt = backup.SavedAt,
        SavesOfEachPc = backup.SavesOfEachPc,
        MovedFolders = MovedFoldersFor(backup),
    };

    public ThisPc WithoutBackupBeingSaved() => this with { BackupBeingSaved = null, MovedFoldersOnceSaved = null };
}

// FingerprintBefore and FingerprintOnceMoved: of a library with nothing left to save.
public sealed record FolderChoice(Guid Id, Dictionary<string, string> HereByMissingFolder, string? FingerprintBefore, string? FingerprintOnceMoved);

public sealed class ThisPcFile(string path)
{
    private readonly Lock _writing = new();

    public ThisPc Current { get; private set; } = LoadOrCreate(path);

    public void Update(Func<ThisPc, ThisPc> change)
    {
        lock (_writing)
        {
            var changed = change(Current);
            Save(path, changed);
            Current = changed;
        }
    }

    private static ThisPc LoadOrCreate(string path)
    {
        try
        {
            if (JsonSerializer.Deserialize<ThisPc>(File.ReadAllText(path)) is { ComputerId.Length: > 0 } saved)
                return saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Not there yet, or damaged: this PC then counts as a new one, which only means
            // being asked about a backup instead of one being replaced.
        }
        var created = new ThisPc();
        Save(path, created);
        return created;
    }

    private static void Save(string path, ThisPc thisPc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(thisPc));
        File.Move(path + ".new", path, overwrite: true);
    }
}
