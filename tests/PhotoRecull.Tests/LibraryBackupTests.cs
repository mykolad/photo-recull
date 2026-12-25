using System.Text;
using Microsoft.Data.Sqlite;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.Tests;

public sealed class LibraryBackupTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("photorecull-backup-").FullName;

    // OneDrive's folder is the same one for both PCs, unless a test gives a PC its own.
    private sealed class Pc
    {
        public Pc(string root, string name, string? oneDrive = null)
        {
            DataFolder = Path.Combine(root, name);
            OneDrive = oneDrive ?? Path.Combine(root, "OneDrive");
            Directory.CreateDirectory(OneDrive);
            File = new ThisPcFile(Path.Combine(DataFolder, "this-pc.json"));
            Library = new AppStateDatabase(Path.Combine(DataFolder, "photorecull.db"), File.Current.ComputerId, () => File.Current.FoldersSharedWithOtherPcs());
            Backup = new LibraryBackup(Library, File, name, () =>
            {
                WhileSaving?.Invoke();
                return new() { [OneDriveAccount] = OneDrive };
            });
        }

        // Called once the library was read, before the backup is put in its place.
        public Action? WhileSaving { get; set; }

        public string OneDriveAccount { get; init; } = "account";

        public string DataFolder { get; }
        public string OneDrive { get; }
        public ThisPcFile File { get; }
        public AppStateDatabase Library { get; }
        public LibraryBackup Backup { get; }
        public string BackupFolder => LibraryBackup.SuggestedFolderIn(OneDrive);
        public string BackupFile => Path.Combine(BackupFolder, LibraryBackup.FileName);

        public Pc SetUp()
        {
            Library.SaveSettings(new AppSettings
            {
                Targets = [new("OneDrive", Path.Combine(OneDrive, "Camera Roll"))],
                SetupCompletedAt = DateTimeOffset.UnixEpoch,
                SignInBrowser = "browser of " + DataFolder,
            });
            return this;
        }

        public Pc TurnOn()
        {
            Backup.TurnOn(BackupFolder);
            return this;
        }

        public void UseFolderInstead(string missingFolder, string folderHere) =>
            Backup.UseFoldersInstead(new Dictionary<string, string> { [missingFolder] = folderHere });

        public Cleanup AddCleanup(int month)
        {
            var cleanup = new Cleanup(Guid.NewGuid(), new(2026, month, 1), new(2026, month, 28), CleanupState.ReadyToAct,
                PickedCount: 5, PickedAt: DateTimeOffset.UnixEpoch, LastActivityAt: DateTimeOffset.UnixEpoch)
            { Targets = Library.LoadSettings().Targets };
            Library.SaveCleanup(cleanup);
            return cleanup;
        }

        public List<int> Months => Library.LoadCleanups().Select(c => c.From.Month).ToList();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AMonthOnOnePcThenAnotherOnTheOther_CarriesOnWithoutAsking()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.AddCleanup(1);
        Assert.Equal(LibraryBackupStatus.UpToDate, first.Backup.Save().Status);

        var second = new Pc(_root, "second").TurnOn();
        Assert.Equal("first", second.Backup.Find(second.BackupFolder)!.ComputerName);
        second.Backup.Restore();
        Assert.Equal([1], second.Months);
        Assert.Equal(LibraryBackupStatus.UpToDate, second.Backup.Check().Status);
        second.AddCleanup(2);
        Assert.Equal(LibraryBackupStatus.ReadyToSave, second.Backup.Check().Status);
        second.Backup.Save();

        Assert.Equal(LibraryBackupStatus.ReadyToRestore, first.Backup.Check().Status);
        first.Backup.Restore();
        Assert.Equal([1, 2], first.Months);
        Assert.Equal(LibraryBackupStatus.UpToDate, first.Backup.Check().Status);
    }

    [Fact]
    public void WhenBothPcsChanged_NeitherIsReplacedUntilTheUserChooses()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        first.AddCleanup(1);
        first.Backup.Save();
        second.AddCleanup(2);

        Assert.Equal(LibraryBackupStatus.BothChanged, second.Backup.Save().Status);
        Assert.Equal(1, second.Backup.Find(second.BackupFolder)!.Cleanups);
        Assert.Equal([2], second.Months);

        Assert.Equal(LibraryBackupStatus.UpToDate, second.Backup.Save(toReplace: second.Backup.Check()).Status);
        Assert.True(File.Exists(Path.Combine(second.BackupFolder, LibraryBackup.ReplacedFileName)));
        first.Backup.Restore();
        Assert.Equal([2], first.Months);
        // The library that made way is still there.
        Assert.Equal([1], new AppStateDatabase(first.Backup.LibraryBeforeRestorePath).LoadCleanups().Select(c => c.From.Month));
    }

    [Fact]
    public void TheLibraryNotChosen_IsKeptThroughLaterRestores()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        second.AddCleanup(2);
        second.Backup.Save();
        first.AddCleanup(1);
        Assert.Equal(LibraryBackupStatus.BothChanged, first.Backup.Check().Status);
        first.Backup.Restore(isChosen: true);

        second.AddCleanup(3);
        second.Backup.Save();
        Assert.Equal(LibraryBackupStatus.ReadyToRestore, first.Backup.Check().Status);
        first.Backup.Restore();

        Assert.Equal([1], new AppStateDatabase(first.Backup.LibraryNotChosenPath).LoadCleanups().Select(c => c.From.Month));
        Assert.Equal([2, 3], first.Months);
    }

    [Fact]
    public void ALibraryNotSetUp_NeverTakesABackupsPlace()
    {
        new Pc(_root, "first").SetUp().TurnOn().Backup.Save();
        var second = new Pc(_root, "second").TurnOn();

        Assert.Equal(LibraryBackupStatus.BothChanged, second.Backup.Save(toReplace: second.Backup.Check()).Status);

        Assert.Equal("first", second.Backup.Find(second.BackupFolder)!.ComputerName);
    }

    [Fact]
    public void AnotherPcsBackupArrivingDuringASave_IsNotReplaced()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        second.AddCleanup(2);
        first.AddCleanup(1);
        first.WhileSaving = () =>
        {
            first.WhileSaving = null;
            second.Backup.Save();
        };

        Assert.Equal(LibraryBackupStatus.BothChanged, first.Backup.Save().Status);

        Assert.Equal("second", first.Backup.Find(first.BackupFolder)!.ComputerName);
        Assert.Single(Directory.GetFiles(first.BackupFolder));
    }

    // OneDrive can bring back an old version of the file.
    [Fact]
    public void AnOwnOlderBackupComingBack_IsAskedAbout()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var old = File.ReadAllBytes(first.BackupFile);
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        second.AddCleanup(2);
        second.Backup.Save();
        first.Backup.Restore();
        first.AddCleanup(3);
        File.WriteAllBytes(first.BackupFile, old);

        Assert.Equal(LibraryBackupStatus.BothChanged, first.Backup.Check().Status);
    }

    // Damaged, a library is replaced by an empty one, and set up again on the same PC.
    [Fact]
    public void ALibrarySetUpAgain_AsksBeforeReplacingItsOwnBackup()
    {
        var before = new Pc(_root, "first").SetUp().TurnOn();
        before.AddCleanup(1);
        before.Backup.Save();
        foreach (var file in Directory.GetFiles(before.DataFolder, "photorecull.db*"))
            File.Delete(file);

        var again = new Pc(_root, "first");
        again.Backup.StartAfresh();
        again.SetUp().TurnOn();

        Assert.Equal(LibraryBackupStatus.BothChanged, again.Backup.Save().Status);
        again.Backup.Restore();
        Assert.Equal([1], again.Months);
    }

    [Fact]
    public async Task StartingEmpty_KeepsTheBackup_AndTakesNoneUnaskedUntilOneIsInUseAgain()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        await new SqliteGoogleTokenStore(pc.Library).StoreAsync("user", "token");
        pc.AddCleanup(1);
        pc.Backup.Save();
        var saved = File.ReadAllBytes(pc.BackupFile);

        pc.Backup.StartEmpty();

        Assert.Empty(pc.Months);
        Assert.Null(pc.Library.LoadSettings().SetupCompletedAt);
        Assert.Equal("token", await new SqliteGoogleTokenStore(pc.Library).GetAsync<string>("user"));
        Assert.True(File.Exists(pc.Backup.LibraryNotChosenPath));
        Assert.False(pc.File.Current.TakesBackupUnasked);
        // Set up again with the backup on, the empty library doesn't replace the other.
        pc.SetUp().TurnOn();
        Assert.False(pc.File.Current.TakesBackupUnasked);
        Assert.Equal(LibraryBackupStatus.BothChanged, pc.Backup.Save().Status);
        Assert.Equal(saved, File.ReadAllBytes(pc.BackupFile));

        pc.Backup.Restore(isChosen: true);
        Assert.Equal([1], pc.Months);
        Assert.True(pc.File.Current.TakesBackupUnasked);
    }

    [Fact]
    public void AFetchedBackup_IsRestoredWithoutItsFolder()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.AddCleanup(1);
        first.Backup.Save();
        var second = new Pc(_root, "second");

        using (var fetched = second.Backup.Fetch(second.BackupFolder)!)
        {
            Directory.Move(second.BackupFolder, second.BackupFolder + "-offline");
            second.Backup.RestoreFetched(fetched);
        }
        Directory.Move(second.BackupFolder + "-offline", second.BackupFolder);

        Assert.Equal([1], second.Months);
        Assert.Equal(LibraryBackupStatus.UpToDate, second.Backup.Check().Status);
        Assert.Empty(Directory.GetFiles(second.DataFolder, "*.tmp"));
    }

    [Fact]
    public void AFetchedBackupGivenUpOn_ChangesNothing()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var second = new Pc(_root, "second");
        using var fetched = second.Backup.Fetch(second.BackupFolder);

        // Given up on: Setup starts, and what comes in afterwards changes nothing.
        second.Backup.StartAfresh();

        Assert.False(second.File.Current.IsBackupOn);
        Assert.Null(second.Library.LoadSettings().SetupCompletedAt);
    }

    [Fact]
    public void ABackup_IsTakenUnasked_OnANewPc_ButNotWhereItWasTurnedOff()
    {
        var pc = new Pc(_root, "first");
        Assert.True(pc.File.Current.TakesBackupUnasked);
        pc.SetUp().TurnOn();
        Assert.True(pc.File.Current.TakesBackupUnasked);
        pc.Backup.TurnOff();
        Assert.False(pc.File.Current.TakesBackupUnasked);
        pc.TurnOn().Backup.Delete();
        Assert.False(pc.File.Current.TakesBackupUnasked);

        var declined = new Pc(_root, "declined");
        declined.Backup.Decline();
        Assert.False(declined.File.Current.TakesBackupUnasked);
    }

    [Fact]
    public void WhenStartingEmptyFails_TheLibraryGoesOnBeingBackedUp()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        pc.AddCleanup(1);
        pc.Backup.Save();
        using (new FileStream(pc.Backup.LibraryNotChosenPath, FileMode.Create, FileAccess.Write, FileShare.None))
            Assert.Throws<IOException>(pc.Backup.StartEmpty);

        Assert.Equal([1], pc.Months);
        Assert.True(pc.File.Current.IsBackupOn);
        pc.AddCleanup(2);
        Assert.Equal(LibraryBackupStatus.UpToDate, pc.Backup.Save().Status);
    }

    [Fact]
    public async Task TheGoogleSignInStaysOnItsPc()
    {
        const string token = "encrypted-token-of-the-first-pc";
        var first = new Pc(_root, "first").SetUp().TurnOn();
        await new SqliteGoogleTokenStore(first.Library).StoreAsync("user", token);
        first.Backup.Save();
        var content = Encoding.Latin1.GetString(File.ReadAllBytes(first.BackupFile));
        Assert.DoesNotContain(token, content);
        Assert.DoesNotContain("browser of", content);

        var second = new Pc(_root, "second").SetUp().TurnOn();
        await new SqliteGoogleTokenStore(second.Library).StoreAsync("user", "second");
        second.Backup.Restore();

        Assert.Equal("second", await new SqliteGoogleTokenStore(second.Library).GetAsync<string>("user"));
        Assert.EndsWith("second", second.Library.LoadSettings().SignInBrowser);
        // Signing in changes nothing that's backed up.
        await new SqliteGoogleTokenStore(second.Library).StoreAsync("user", "second again");
        Assert.Equal(LibraryBackupStatus.UpToDate, second.Backup.Check().Status);
    }

    [Fact]
    public void OneDriveInAnotherPlace_TakesEveryPathWithIt()
    {
        var first = new Pc(_root, "first", Path.Combine(_root, "Users", "ann", "OneDrive")).SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        string In(Pc pc, string path) => Path.Combine(pc.OneDrive, path);
        first.Library.SaveCleanup(cleanup with { TakeoutPaths = [In(first, "takeout.zip")] });
        first.Library.SetPhotoKept(cleanup.Id, In(first, @"Camera Roll\фото.jpg"), isKept: true);
        first.Library.SaveCoverPaths(cleanup.Id, [In(first, @"Camera Roll\cover.jpg")]);
        long run = first.Library.StartRun(new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch, CleanupAction.Staged,
            new("OneDrive", In(first, "Camera Roll")), In(first, "Review"), 0, 0, 0));
        first.Library.RecordRunFile(run, new RunFile(In(first, @"Camera Roll\a.heic"), In(first, @"Review\a.heic"),
            In(first, @"Camera Roll\a.mov"), In(first, @"Review\a.mov"), Succeeded: true, null, 1));
        first.Library.FinishInterruptedRuns();
        first.Backup.Save();

        var second = new Pc(_root, "second", Path.Combine(_root, "Users", "bob", "OneDrive")).TurnOn();
        Directory.CreateDirectory(second.BackupFolder);
        File.Copy(first.BackupFile, second.BackupFile);
        second.Backup.Restore();

        Assert.Contains(In(second, @"Camera Roll\фото.jpg"), second.Library.LoadKeptPhotoPaths(cleanup.Id));
        // Kept by a key in capitals: taking it back only works if that moved too.
        second.Library.SetPhotoKept(cleanup.Id, In(second, @"Camera Roll\фото.jpg"), isKept: false);
        Assert.Empty(second.Library.LoadKeptPhotoPaths(cleanup.Id));
        Assert.DoesNotContain(TextsIn(second.Library), text => text.Contains("ann", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(TextsIn(second.Library), text => text.EndsWith("a.mov", StringComparison.Ordinal));
    }

    private static List<string> TextsIn(AppStateDatabase library)
    {
        using var connection = new SqliteConnection($"Data Source={library.DatabasePath};Pooling=False");
        connection.Open();
        List<string> Read(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var texts = new List<string>();
            while (reader.Read())
                for (int i = 0; i < reader.FieldCount; i++)
                    texts.Add(reader.GetValue(i).ToString()!);
            return texts;
        }
        return Read("SELECT name FROM sqlite_master WHERE type = 'table'").SelectMany(table => Read($"SELECT * FROM {table}")).ToList();
    }

    [Fact]
    public void AFolderMissingHere_IsAskedForOnce()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var there = Path.Combine(_root, "there");
        Directory.CreateDirectory(there);
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("Photos", there), new("NAS", @"\\nas\photos")] });
        first.Backup.Save();
        Directory.Delete(there);
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        Assert.Equal([there], second.Backup.FoldersMissingHere());

        second.UseFolderInstead(there, Path.Combine(_root, "here"));
        Assert.Equal(Path.Combine(_root, "here"), second.Library.LoadSettings().Targets[0].FolderPath);
        // Not a change of its own, so another PC's library is still taken without asking.
        first.AddCleanup(1);
        first.Backup.Save();
        Assert.Equal(LibraryBackupStatus.ReadyToRestore, second.Backup.Check().Status);
        second.Backup.Restore();
        Assert.Equal(Path.Combine(_root, "here"), second.Library.LoadSettings().Targets[0].FolderPath);
    }

    [Fact]
    public void AFolderThatMovesAgain_IsFoundAfterTheNextRestore()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var there = Path.Combine(_root, "there");
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("Photos", there)] });
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        second.UseFolderInstead(there, Path.Combine(_root, "here"));
        second.UseFolderInstead(Path.Combine(_root, "here"), Path.Combine(_root, "elsewhere"));

        first.AddCleanup(1);
        first.Backup.Save();
        second.Backup.Restore();

        Assert.Equal(Path.Combine(_root, "elsewhere"), second.Library.LoadSettings().Targets[0].FolderPath);
    }

    [Fact]
    public void FoldersChosenTogether_DontFollowEachOther()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b"), y = Path.Combine(_root, "y");
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("A", a), new("B", b)] });
        var cleanup = first.AddCleanup(1);
        first.Library.SetPhotoKept(cleanup.Id, Path.Combine(a, "1.jpg"), isKept: true);
        first.Library.SetPhotoKept(cleanup.Id, Path.Combine(b, "1.jpg"), isKept: true);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        void AssertEachIsInItsPlace()
        {
            Assert.Equal([b, y], second.Library.LoadSettings().Targets.Select(t => t.FolderPath));
            Assert.Equal([Path.Combine(b, "1.jpg"), Path.Combine(y, "1.jpg")], second.Library.LoadKeptPhotoPaths(cleanup.Id).Order());
        }

        second.Backup.UseFoldersInstead(new Dictionary<string, string> { [a] = b, [b] = y });
        AssertEachIsInItsPlace();

        first.AddCleanup(2);
        first.Backup.Save();
        second.Backup.Restore();
        AssertEachIsInItsPlace();

        // There and back: the first PC has its own folders, and the second one's again.
        second.AddCleanup(3);
        second.Backup.Save();
        first.Backup.Restore();
        Assert.Equal([a, b], first.Library.LoadSettings().Targets.Select(t => t.FolderPath));
        Assert.Equal([Path.Combine(a, "1.jpg"), Path.Combine(b, "1.jpg")], first.Library.LoadKeptPhotoPaths(cleanup.Id).Order());
        first.AddCleanup(4);
        first.Backup.Save();
        second.Backup.Restore();
        AssertEachIsInItsPlace();
    }

    [Fact]
    public void AFolderChosenBefore_IsOnlyForgottenOnceTheBackupIsInPlace()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b");
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("A", a)] });
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        second.UseFolderInstead(a, b);
        void AddTheMissingFolder() => second.Library.SaveSettings(
            second.Library.LoadSettings() with { Targets = [.. second.Library.LoadSettings().Targets, new("New", a)] });

        // The first PC's comes in between: the second one's isn't saved, and restoring
        // still leads to the folder chosen.
        AddTheMissingFolder();
        second.WhileSaving = () =>
        {
            second.WhileSaving = null;
            first.AddCleanup(1);
            first.Backup.Save();
        };
        Assert.Equal(LibraryBackupStatus.BothChanged, second.Backup.Save().Status);
        second.Backup.Restore();
        Assert.Equal([b], second.Library.LoadSettings().Targets.Select(t => t.FolderPath));

        // Saved, but cut off before that was noted.
        AddTheMissingFolder();
        var before = second.File.Current;
        var saved = second.Backup.Save().Backup!;
        Assert.Empty(second.File.Current.MovedFolders);
        second.File.Update(p => before with { BackupBeingSaved = saved.Id, MovedFoldersOnceSaved = p.MovedFolders });
        Assert.Equal(LibraryBackupStatus.UpToDate, second.Backup.Check().Status);
        Assert.Empty(second.File.Current.MovedFolders);
        Assert.Null(second.File.Current.MovedFoldersOnceSaved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFolderChoiceCutOff_IsFinishedOrForgotten_BeforeAnythingIsSaved(bool wasLibraryMoved)
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b");
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("A", a)] });
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        List<string> FoldersOf(Pc pc) => pc.Library.LoadSettings().Targets.Select(t => t.FolderPath).ToList();

        // Can't be noted: the library isn't changed either.
        var inTheWay = Directory.CreateDirectory(Path.Combine(second.DataFolder, "this-pc.json.new"));
        Assert.ThrowsAny<Exception>(() => second.UseFolderInstead(a, b));
        Assert.Equal([a], FoldersOf(second));

        var choice = new FolderChoice(Guid.NewGuid(), new() { [a] = b }, null, null);
        inTheWay.Delete();
        second.File.Update(p => p with { FolderChoiceBeingMade = choice });
        if (wasLibraryMoved)
            second.Library.MovePaths(new MovedFolders(choice.HereByMissingFolder), choice.Id);
        second.AddCleanup(1);
        inTheWay.Create();
        Assert.ThrowsAny<Exception>(() => second.Backup.Save());
        Assert.Equal("first", second.Backup.Find(second.BackupFolder)!.ComputerName);

        inTheWay.Delete();
        Assert.Equal(LibraryBackupStatus.UpToDate, second.Backup.Save().Status);
        Assert.Null(second.File.Current.FolderChoiceBeingMade);
        first.Backup.Restore();
        Assert.Equal([a], FoldersOf(first));
        Assert.Equal([1], first.Months);
        first.AddCleanup(2);
        first.Backup.Save();
        second.Backup.Restore();
        Assert.Equal([wasLibraryMoved ? b : a], FoldersOf(second));
    }

    [Fact]
    public void ABackupMadeWithoutThisPcsLastSave_IsAskedAbout()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        var backupBefore = File.ReadAllBytes(first.BackupFile);
        first.AddCleanup(1);
        first.Backup.Save();

        // OneDrive hasn't brought the first PC's save when the second one saves its own.
        File.WriteAllBytes(first.BackupFile, backupBefore);
        second.AddCleanup(2);
        Assert.Equal(LibraryBackupStatus.UpToDate, second.Backup.Save().Status);

        var check = first.Backup.Check();
        Assert.Equal(LibraryBackupStatus.BothChanged, check.Status);
        Assert.Equal(LibraryBackupStatus.BothChanged, first.Backup.Save().Status);

        // Once chosen, the other PC isn't asked in turn, and it goes on as usual.
        Assert.Equal(LibraryBackupStatus.UpToDate, first.Backup.Save(toReplace: check).Status);
        Assert.Equal(LibraryBackupStatus.ReadyToRestore, second.Backup.Check().Status);
        second.Backup.Restore();
        second.AddCleanup(3);
        second.Backup.Save();
        Assert.Equal(LibraryBackupStatus.ReadyToRestore, first.Backup.Check().Status);
    }

    [Fact]
    public void FoldersOfAnAccountThatIsntHere_StayThatAccounts()
    {
        // The first PC's account and the second one's are both at the same path.
        string samePath = Path.Combine(_root, "OneDrive"), backups = Path.Combine(_root, "backups");
        var first = new Pc(_root, "first", samePath) { OneDriveAccount = "x" }.SetUp();
        first.Backup.TurnOn(backups);
        var cleanup = first.AddCleanup(1);
        first.Library.SetPhotoKept(cleanup.Id, Path.Combine(samePath, "Camera Roll", "1.jpg"), isKept: true);
        first.Backup.Save();

        var second = new Pc(_root, "second", samePath) { OneDriveAccount = "y" };
        second.Backup.TurnOn(backups);
        second.Backup.Restore();
        Directory.CreateDirectory(Path.Combine(samePath, "Camera Roll"));
        var theirs = Assert.Single(second.Library.LoadSettings().Targets);
        Assert.Equal([theirs.FolderPath], second.Backup.FoldersMissingHere());
        second.Library.SaveSettings(second.Library.LoadSettings() with { Targets = [theirs, new("Y", Path.Combine(samePath, "Camera Roll"))] });
        second.Backup.Save();

        // A third PC has only the second one's account, a fourth has both.
        var third = new Pc(_root, "third", Path.Combine(_root, "third y")) { OneDriveAccount = "y" };
        third.Backup.TurnOn(backups);
        third.Backup.Restore();
        Assert.Equal([theirs.FolderPath, Path.Combine(third.OneDrive, "Camera Roll")], third.Library.LoadSettings().Targets.Select(t => t.FolderPath));
        third.AddCleanup(2);
        third.Backup.Save();

        first.Backup.Restore();
        Assert.Equal(Path.Combine(samePath, "Camera Roll"), first.Library.LoadSettings().Targets[0].FolderPath);
        Assert.NotEqual(Path.Combine(samePath, "Camera Roll"), first.Library.LoadSettings().Targets[1].FolderPath);
        Assert.Equal([Path.Combine(samePath, "Camera Roll", "1.jpg")], first.Library.LoadKeptPhotoPaths(cleanup.Id));
    }

    [Theory]
    [InlineData(CleanupAction.MovedBack)]
    [InlineData(CleanupAction.Deleted)]
    public void WhatAnotherPcDidWithAPhoto_IsKnown_WithoutItsHistoryEntry(CleanupAction action)
    {
        var staged = Path.Combine(_root, "review", "a.heic");
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        RunOn(first, cleanup, CleanupAction.Staged, 1, staged);
        RunOn(first, cleanup, action, 2, staged);
        first.Library.RemoveRun(first.Library.LoadRunsNewestFirst().First(r => r.Action == action).Id);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();

        Assert.Single(StagedPhotos.SettleStagedCleanups(second.Library));
    }

    [Theory]
    [InlineData(CleanupAction.MovedBack, "photo")]
    [InlineData(CleanupAction.MovedBack, "another size")]
    [InlineData(CleanupAction.Deleted, "photo")]
    [InlineData(CleanupAction.Deleted, "another size")]
    public void AFileWhereAnotherPcsPhotoWas_IsntTakenForIt_OnceThatIsGone(CleanupAction action, string contentHere)
    {
        var staged = Path.Combine(_root, "review", "a.heic");
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        RunOn(first, cleanup, CleanupAction.Staged, 1, staged);
        RunOn(first, cleanup, action, 2, staged);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
        File.WriteAllText(staged, contentHere);

        Assert.True(StagedPhotos.Load(second.Library, cleanup.Id).IsVerifiedEmpty);
        Assert.Single(StagedPhotos.SettleStagedCleanups(second.Library));
    }

    [Fact]
    public void WhatWasDeletedBeforeUpgrading_IsKnownToBeGone()
    {
        string deleted = Path.Combine(_root, "review", "a.heic"), stagedAgain = Path.Combine(_root, "review", "b.heic");
        var pc = new Pc(_root, "first").SetUp();
        var cleanup = pc.AddCleanup(1);
        RunOn(pc, cleanup, CleanupAction.Staged, 1, deleted);
        RunOn(pc, cleanup, CleanupAction.Staged, 1, stagedAgain);
        RunOn(pc, cleanup, CleanupAction.Deleted, 2, deleted);
        RunOn(pc, cleanup, CleanupAction.Deleted, 2, stagedAgain);
        RunOn(pc, cleanup, CleanupAction.Staged, 3, stagedAgain);
        using (var connection = new SqliteConnection($"Data Source={pc.Library.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                ALTER TABLE run_files DROP COLUMN video_bytes;
                ALTER TABLE review_folder_files DROP COLUMN is_gone;
                ALTER TABLE cleanups DROP COLUMN last_day_in_export;
                ALTER TABLE cleanups DROP COLUMN media;
                PRAGMA user_version = {AppStateDatabase.SchemaVersion - 3};
                """;
            command.ExecuteNonQuery();
        }

        var upgraded = new AppStateDatabase(pc.Library.DatabasePath, pc.File.Current.ComputerId);

        Assert.Equal([(deleted, true), (stagedAgain, false)], upgraded.LoadReviewFolderFiles().Select(f => (f.Path, f.IsGone)).Order());
    }

    [Fact]
    public void ALockedPhotoOfAnotherPc_CanBeDeletedAgain_WhenItsVideoIsGoneAlready()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        string target = cleanup.Targets![0].FolderPath, reviewFolder = Path.Combine(_root, "review");
        Directory.CreateDirectory(target);
        string still = Path.Combine(target, "a.heic"), video = Path.Combine(target, "a.mov");
        File.WriteAllText(still, "still");
        File.WriteAllText(video, "the video");
        void Act(Pc pc, CleanupAction action, int day, Func<Action<RunFile>, FileActionResult> act)
        {
            var run = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch.AddDays(day), action, cleanup.Targets![0],
                action == CleanupAction.Staged ? reviewFolder : null, 0, 0, 0);
            long id = pc.Library.StartRun(run);
            var result = act(file => pc.Library.RecordRunFile(id, file));
            pc.Library.CompleteRunsWithCleanup(cleanup with { State = CleanupState.Staged, StagedCount = 1 },
                [run with { Id = id, SucceededCount = result.SucceededCount, FailedCount = result.Failures.Count }]);
        }
        PhotoFile Photo(string path, string? itsVideo) =>
            new(path, Path.GetFileName(path), null, IsIphone: true, TimestampSource: null) { LivePhotoVideoPath = itsVideo };
        Act(first, CleanupAction.Staged, 1, onDone => FileActions.MoveToStageFolder([Photo(still, video)], reviewFolder, target, onDone));
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();

        var listed = Assert.Single(StagedPhotos.Load(second.Library, cleanup.Id).Photos);
        Assert.NotNull(listed.StagedVideoPath);
        using (File.Open(listed.StagedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Act(second, CleanupAction.Deleted, 2, onDone => FileActions.DeletePermanently([Photo(listed.StagedPath, listed.StagedVideoPath)], onDone));
        Assert.False(File.Exists(listed.StagedVideoPath));

        var inventory = StagedPhotos.Load(second.Library, cleanup.Id);
        Assert.Empty(inventory.UnreachableFolders);
        var left = Assert.Single(inventory.Photos);
        Assert.Equal((listed.StagedPath, null), (left.StagedPath, left.StagedVideoPath));
        Act(second, CleanupAction.Deleted, 3, onDone => FileActions.DeletePermanently([Photo(left.StagedPath, null)], onDone));
        Assert.Single(StagedPhotos.SettleStagedCleanups(second.Library));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("photo")]
    [InlineData("another size")]
    public void AFolderOutsideOneDrive_IsntTakenForTheOneInOneDrive_AtTheSamePathOnAnotherPc(string? contentHere)
    {
        // The first PC's review folder has the path that OneDrive has on the second one.
        string firstOneDrive = Path.Combine(_root, "first OneDrive"), secondOneDrive = Path.Combine(_root, "OneDrive");
        string backups = Path.Combine(_root, "backups"), staged = Path.Combine(secondOneDrive, "Review", "a.heic");
        var first = new Pc(_root, "first", firstOneDrive).SetUp();
        first.Backup.TurnOn(backups);
        var cleanup = first.AddCleanup(1);
        RunOn(first, cleanup, CleanupAction.Staged, 1, staged);
        first.Backup.Save();
        var second = new Pc(_root, "second", secondOneDrive);
        second.Backup.TurnOn(backups);
        Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
        if (contentHere is not null)
            File.WriteAllText(staged, contentHere);
        second.Backup.Restore();

        var onSecond = StagedPhotos.Load(second.Library, cleanup.Id);
        Assert.Empty(onSecond.Photos);
        Assert.Single(onSecond.UnreachableFolders);
        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));
        Assert.Equal(Path.Combine(secondOneDrive, "Camera Roll"), second.Library.LoadSettings().Targets[0].FolderPath);

        // Both PCs find their own again, after the second one's has been there too.
        var ofSecond = second.AddCleanup(2);
        var stagedOnSecond = Path.Combine(secondOneDrive, "Review", "b.heic");
        RunOn(second, ofSecond, CleanupAction.Staged, 2, stagedOnSecond);
        second.Backup.Save();
        File.Delete(staged);
        first.Backup.Restore();
        File.WriteAllText(staged, "photo");
        Assert.Equal(staged, Assert.Single(StagedPhotos.Load(first.Library, cleanup.Id).Photos).StagedPath);
        Assert.Equal(Path.Combine(firstOneDrive, "Review"),
            first.Library.LoadRunsNewestFirst().Single(r => r.CleanupId == ofSecond.Id).Destination);
        first.AddCleanup(3);
        first.Backup.Save();
        second.Backup.Restore();
        File.WriteAllText(stagedOnSecond, "photo");
        Assert.Equal(stagedOnSecond, Assert.Single(StagedPhotos.Load(second.Library, ofSecond.Id).Photos).StagedPath);
    }

    [Theory]
    [InlineData("/")]
    [InlineData(@"\\")]
    [InlineData(@"\.\")]
    public void AFolderInOneDrive_IsFoundOnAnotherPc_HoweverItWasTyped(string separator)
    {
        var first = new Pc(_root, "first", Path.Combine(_root, "first OneDrive")).SetUp();
        var typed = $"{first.OneDrive}{separator}Photos";
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("Typed", typed)] });
        var cleanup = first.AddCleanup(1);
        first.Library.SetPhotoKept(cleanup.Id, Path.Combine(typed, "1.jpg"), isKept: true);
        var backups = Path.Combine(_root, "backups");
        first.Backup.TurnOn(backups);
        first.Backup.Save();
        var second = new Pc(_root, "second", Path.Combine(_root, "second OneDrive"));
        second.Backup.TurnOn(backups);
        second.Backup.Restore();

        Assert.Equal(Path.Combine(second.OneDrive, "Photos"), second.Library.LoadSettings().Targets[0].FolderPath);
        Assert.Equal([Path.Combine(second.OneDrive, "Photos", "1.jpg")], second.Library.LoadKeptPhotoPaths(cleanup.Id));
    }

    [Theory]
    [InlineData(@"Review")]
    [InlineData(@"Review\2026")]
    public void APhotoOneDriveHasntBroughtYet_IsntTakenForGone(string folderThatIsHere)
    {
        var backups = Path.Combine(_root, "backups");
        var first = new Pc(_root, "first", Path.Combine(_root, "first OneDrive")).SetUp();
        first.Backup.TurnOn(backups);
        var cleanup = first.AddCleanup(1);
        var staged = Path.Combine("Review", "2026", "a.heic");
        RunOn(first, cleanup, CleanupAction.Staged, 1, Path.Combine(first.OneDrive, staged));
        first.Backup.Save();
        var second = new Pc(_root, "second", Path.Combine(_root, "second OneDrive"));
        second.Backup.TurnOn(backups);
        second.Backup.Restore();
        Directory.CreateDirectory(Path.Combine(second.OneDrive, folderThatIsHere));

        Assert.Single(StagedPhotos.Load(second.Library, cleanup.Id).UnreachableFolders);
        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));

        // Once it's here it's listed, and gone once deleted.
        Directory.CreateDirectory(Path.Combine(second.OneDrive, "Review", "2026"));
        File.WriteAllText(Path.Combine(second.OneDrive, staged), "photo");
        var photo = Assert.Single(StagedPhotos.Load(second.Library, cleanup.Id).Photos);
        File.Delete(photo.StagedPath);
        RunOn(second, cleanup, CleanupAction.Deleted, 2, photo.StagedPath);
        Assert.Single(StagedPhotos.SettleStagedCleanups(second.Library));
    }

    [Fact]
    public void AMissingFolderThatIsUsedLater_StaysApartFromTheOneChosenForIt()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b"), y = Path.Combine(_root, "y");
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("A", a), new("B", b)] });
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        second.Backup.UseFoldersInstead(new Dictionary<string, string> { [a] = b, [b] = y });

        var settings = second.Library.LoadSettings();
        second.Library.SaveSettings(settings with { Targets = [.. settings.Targets, new("New", a)] });
        second.Backup.Save();
        first.Backup.Restore();
        first.AddCleanup(1);
        first.Backup.Save();
        second.Backup.Restore();

        Assert.Equal([b, y, a], second.Library.LoadSettings().Targets.Select(t => t.FolderPath));
    }

    [Fact]
    public void AChangeMadeBeforeChoosingAFolder_IsStillSaved()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        pc.Backup.Save();
        pc.AddCleanup(1);
        pc.UseFolderInstead(Path.Combine(_root, "there"), Path.Combine(_root, "here"));

        Assert.Equal(LibraryBackupStatus.ReadyToSave, pc.Backup.Check().Status);
    }

    [Fact]
    public void AnotherOneDriveAccount_DoesntGetTheFolders()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var photos = Path.Combine(first.OneDrive, "Photos");
        first.Library.SaveSettings(first.Library.LoadSettings() with { Targets = [new("Work photos", photos)] });
        first.Backup.Save();
        var second = new Pc(_root, "second") { OneDriveAccount = "another company's" }.TurnOn();
        second.Backup.Restore();

        // Both accounts' folders have the same path: the user is asked where this one is.
        var theirs = second.Library.LoadSettings().Targets[0].FolderPath;
        Assert.False(FileActions.IsSameOrInside(theirs, second.OneDrive));
        Assert.Equal([theirs], second.Backup.FoldersMissingHere());
    }

    [Fact]
    public void AChoiceAboutOneBackup_DoesntReachTheNext()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        second.AddCleanup(2);
        second.Backup.Save();
        first.AddCleanup(1);
        var seen = first.Backup.Check();
        second.AddCleanup(3);
        second.Backup.Save();

        Assert.Null(first.Backup.Restore(seen.Backup, isChosen: true));
        Assert.Equal(LibraryBackupStatus.BothChanged, first.Backup.Save(toReplace: seen).Status);

        Assert.Equal([1], first.Months);
        Assert.Equal(2, first.Backup.Find(first.BackupFolder)!.Cleanups);
    }

    [Fact]
    public void ARestoreThatCantBeNoted_IsStillARestore()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.AddCleanup(1);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        // In the way of the file it's written to first.
        Directory.CreateDirectory(Path.Combine(second.DataFolder, "this-pc.json.new"));

        Assert.NotNull(second.Backup.Restore());
        Assert.Equal([1], second.Months);
    }

    [Fact]
    public void ABackupLeftByASaveCutOff_IsKeptUntilTheBackupIsDeleted()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        pc.Backup.Save();
        File.WriteAllText(pc.BackupFile + ".replaced.tmp", "another PC's");
        pc.AddCleanup(1);
        pc.Backup.Save();

        Assert.Equal("another PC's", File.ReadAllText(Assert.Single(Directory.GetFiles(pc.BackupFolder, "*.recovered-*"))));
        pc.Backup.Delete();
        Assert.Empty(Directory.GetFiles(pc.BackupFolder));
    }

    [Fact]
    public void ReplacingADamagedBackup_DoesntReachAnotherDamagedOne()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        pc.Backup.Save();
        var previous = Path.Combine(pc.BackupFolder, LibraryBackup.ReplacedFileName);
        File.WriteAllText(previous, "not chosen before");
        File.WriteAllText(pc.BackupFile, "damaged");
        var seen = pc.Backup.Check();
        File.WriteAllText(pc.BackupFile, "damaged too");

        var check = pc.Backup.Save(toReplace: seen);
        Assert.Equal(LibraryBackupStatus.Damaged, check.Status);
        Assert.Equal("damaged too", File.ReadAllText(pc.BackupFile));

        Assert.Equal(LibraryBackupStatus.UpToDate, pc.Backup.Save(toReplace: check).Status);
        Assert.Equal("not chosen before", File.ReadAllText(previous));
        Assert.Equal("damaged too", File.ReadAllText(Assert.Single(Directory.GetFiles(pc.BackupFolder, "*.recovered-*"))));
    }

    // Two OneDrive accounts whose folders have each other's place on the other PC.
    [Fact]
    public void FoldersThatTradePlaces_KeepTheirPhotos()
    {
        var pc = new Pc(_root, "first").SetUp();
        var cleanup = pc.AddCleanup(1);
        string[] kept = [@"C:\A\1.jpg", @"C:\B\1.jpg", @"C:\A\2.jpg"];
        foreach (var path in kept)
            pc.Library.SetPhotoKept(cleanup.Id, path, isKept: true);

        pc.Library.MovePaths(new MovedFolders([new(@"C:\A", @"C:\B"), new(@"C:\B", @"C:\A")]));

        Assert.Equal([@"C:\A\1.jpg", @"C:\B\1.jpg", @"C:\B\2.jpg"], pc.Library.LoadKeptPhotoPaths(cleanup.Id).Order());
        pc.Library.SetPhotoKept(cleanup.Id, @"C:\B\2.jpg", isKept: false);
        Assert.Equal(2, pc.Library.LoadKeptPhotoPaths(cleanup.Id).Count);
    }

    // Emptied and not synced yet look the same from here: only the PC that moved the photos knows.
    [Fact]
    public void AReviewFolderInOneDrive_IsTheSameOneOnAnotherPc()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        var reviewFolder = Path.Combine(first.OneDrive, "review");
        var run = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch, CleanupAction.Staged, cleanup.Targets![0], reviewFolder, 0, 0, 0);
        long id = first.Library.StartRun(run);
        first.Library.RecordRunFile(id, new RunFile(Path.Combine(first.OneDrive, "a.heic"), Path.Combine(reviewFolder, "a.heic"), null, null, true, null, 1));
        first.Library.CompleteRunsWithCleanup(cleanup with { State = CleanupState.Staged, StagedCount = 1 }, [run with { Id = id, SucceededCount = 1 }]);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();

        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));
        Directory.CreateDirectory(reviewFolder);
        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));
        Assert.Single(StagedPhotos.SettleStagedCleanups(first.Library));
    }

    [Fact]
    public void AnotherPcsPath_OnlyCountsForThePhotoItself()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        var reviewFolder = Path.Combine(_root, "review on the first pc");
        var (original, staged) = (Path.Combine(first.OneDrive, "a.heic"), Path.Combine(reviewFolder, "a.heic"));
        var run = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch, CleanupAction.Staged, cleanup.Targets![0], reviewFolder, 0, 0, 0);
        long id = first.Library.StartRun(run);
        first.Library.RecordRunFile(id, new RunFile(original, staged, null, null, true, null, Bytes: 5));
        first.Library.CompleteRunsWithCleanup(cleanup with { State = CleanupState.Staged, StagedCount = 1 }, [run with { Id = id, SucceededCount = 1 }]);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        Directory.CreateDirectory(reviewFolder);

        // An empty folder there, then another file of that name.
        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));
        File.WriteAllText(staged, "someone's own");
        var inventory = StagedPhotos.Load(second.Library, cleanup.Id);
        Assert.Empty(inventory.Photos);
        Assert.Equal([reviewFolder], inventory.UnreachableFolders);

        // The photo itself, on a drive moved to this PC.
        File.WriteAllText(staged, "photo");
        Assert.Equal(staged, Assert.Single(StagedPhotos.Load(second.Library, cleanup.Id).Photos).StagedPath);

        File.Delete(staged);
        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));
        var delete = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch.AddDays(1), CleanupAction.Deleted, cleanup.Targets[0], null, 0, 0, 0);
        long deleteId = second.Library.StartRun(delete);
        second.Library.RecordRunFile(deleteId, new RunFile(staged, null, null, null, true, null, 5));
        second.Library.FinishInterruptedRuns();
        Assert.Single(StagedPhotos.SettleStagedCleanups(second.Library));
    }

    [Fact]
    public void TheSamePathOnTwoPcs_IsTwoPlaces()
    {
        var reviewFolder = Path.Combine(_root, "review");
        var staged = Path.Combine(reviewFolder, "a.heic");
        void Run(Pc pc, Cleanup cleanup, CleanupAction action, int day) => RunOn(pc, cleanup, action, day, staged);
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var ofFirst = first.AddCleanup(1);
        Run(first, ofFirst, CleanupAction.Staged, 1);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        var ofSecond = second.AddCleanup(2);
        Run(second, ofSecond, CleanupAction.Staged, 2);
        Directory.CreateDirectory(reviewFolder);
        File.WriteAllText(staged, "photo");

        // The second PC's own photo, even of the size of the first one's.
        Assert.Single(StagedPhotos.Load(second.Library, ofSecond.Id).Photos);
        Assert.Empty(StagedPhotos.Load(second.Library, ofFirst.Id).Photos);
        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));

        // On the first PC, it's the other way round.
        second.Backup.Save();
        first.Backup.Restore();
        Assert.Single(StagedPhotos.Load(first.Library, ofFirst.Id).Photos);
        Assert.Empty(StagedPhotos.Load(first.Library, ofSecond.Id).Photos);

        File.Delete(staged);
        Run(second, ofSecond, CleanupAction.Deleted, 3);
        Assert.Equal([ofSecond.Id], StagedPhotos.SettleStagedCleanups(second.Library).Select(c => c.Id));
    }

    // The same photo can be moved on both PCs, or another one of its name.
    [Theory]
    [InlineData("a.heic")]
    [InlineData("other.heic")]
    public void OneCleanupsPhotosAtTheSamePathOnTwoPcs_AreHandledSeparately(string originalOnSecond)
    {
        var staged = Path.Combine(_root, "review", "a.heic");
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        RunOn(first, cleanup, CleanupAction.Staged, 1, staged);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        RunOn(second, cleanup, CleanupAction.Staged, 2, staged, originalOnSecond);
        Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
        File.WriteAllText(staged, "photo");
        Assert.Single(StagedPhotos.Load(second.Library, cleanup.Id).Photos);

        // Deleted on the second PC: the first one's is still there.
        File.Delete(staged);
        RunOn(second, cleanup, CleanupAction.Deleted, 3, staged);
        Assert.Single(StagedPhotos.Load(second.Library, cleanup.Id).UnreachableFolders);
        Assert.Empty(StagedPhotos.SettleStagedCleanups(second.Library));

        second.Backup.Save();
        first.Backup.Restore();
        File.WriteAllText(staged, "photo");
        var onFirst = StagedPhotos.Load(first.Library, cleanup.Id);
        Assert.Single(onFirst.Photos);
        Assert.Empty(onFirst.UnreachableFolders);

        File.Delete(staged);
        RunOn(first, cleanup, CleanupAction.Deleted, 4, staged);
        Assert.Single(StagedPhotos.SettleStagedCleanups(first.Library));
    }

    [Theory]
    [InlineData(true, CleanupState.KeptEverything)]
    [InlineData(false, CleanupState.Done)]
    public void PhotosAtTheSamePathOnTwoPcs_AreAllKept_OnlyOnceBothWentBack(bool wentBackOnFirst, CleanupState expected)
    {
        var staged = Path.Combine(_root, "review", "a.heic");
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        RunOn(first, cleanup, CleanupAction.Staged, 1, staged);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        RunOn(second, cleanup, CleanupAction.Staged, 2, staged, "other.heic");
        RunOn(second, cleanup, CleanupAction.MovedBack, 3, staged, "other.heic");
        second.Backup.Save();
        first.Backup.Restore();
        if (wentBackOnFirst)
            RunOn(first, cleanup, CleanupAction.MovedBack, 4, staged);

        // Else deleted in File Explorer.
        Assert.Equal(expected, Assert.Single(StagedPhotos.SettleStagedCleanups(first.Library)).State);
    }

    [Fact]
    public void APhotoInASharedReviewFolder_IsOneOnBothPcs()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        RunOn(first, cleanup, CleanupAction.Staged, 1, Path.Combine(first.OneDrive, "review", "a.heic"));
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        var stagedOnSecond = Path.Combine(second.OneDrive, "review", "a.heic");
        RunOn(second, cleanup, CleanupAction.Staged, 2, stagedOnSecond);
        Assert.False(second.Library.WentEveryFileBack(cleanup.Id));

        RunOn(second, cleanup, CleanupAction.MovedBack, 3, stagedOnSecond);

        Assert.True(second.Library.WentEveryFileBack(cleanup.Id));
    }

    private static void RunOn(Pc pc, Cleanup cleanup, CleanupAction action, int day, string staged, string originalName = "a.heic")
    {
        var original = Path.Combine(pc.OneDrive, originalName);
        bool isStage = action == CleanupAction.Staged;
        var run = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch.AddDays(day), action, cleanup.Targets![0],
            isStage ? Path.GetDirectoryName(staged) : null, 0, 0, 0);
        long id = pc.Library.StartRun(run);
        pc.Library.RecordRunFile(id, new RunFile(isStage ? original : staged,
            isStage ? staged : action == CleanupAction.MovedBack ? original : null, null, null, true, null, 5));
        pc.Library.CompleteRunsWithCleanup(cleanup with { State = CleanupState.Staged, StagedCount = 1 }, [run with { Id = id, SucceededCount = 1 }]);
    }

    [Fact]
    public void OneDriveOfAnEarlierRestore_IsntTrustedForTheNext()
    {
        var first = new Pc(_root, "first").SetUp().TurnOn();
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        Assert.Equal([second.OneDrive], second.File.Current.SharedOneDriveFolders);

        var third = new Pc(_root, "third") { OneDriveAccount = "another" }.SetUp().TurnOn();
        third.AddCleanup(1);
        third.Backup.Save(toReplace: third.Backup.Check());

        // Not saved, so nothing is replaced either.
        var inTheWay = Directory.CreateDirectory(Path.Combine(second.DataFolder, "this-pc.json.new"));
        Assert.ThrowsAny<Exception>(() => second.Backup.Restore());
        Assert.Empty(second.Months);
        inTheWay.Delete();

        second.Backup.Restore();
        Assert.Equal([1], second.Months);
        Assert.Empty(second.File.Current.SharedOneDriveFolders);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PhotosMovedAgainByThisPc_CountAsGoneOnceDeleted_IfTheOtherPcMovedThemBack(bool wasMovedBack)
    {
        var staged = Path.Combine(_root, "review", "a.heic");
        var first = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = first.AddCleanup(1);
        RunOn(first, cleanup, CleanupAction.Staged, 1, staged);
        if (wasMovedBack)
            RunOn(first, cleanup, CleanupAction.MovedBack, 2, staged);
        first.Backup.Save();
        var second = new Pc(_root, "second").TurnOn();
        second.Backup.Restore();
        RunOn(second, cleanup, CleanupAction.Staged, 3, staged);
        second.Backup.Save();
        first.Backup.Restore();

        Assert.Empty(StagedPhotos.SettleStagedCleanups(first.Library));
        Assert.Equal(wasMovedBack ? 1 : 0, StagedPhotos.SettleStagedCleanups(second.Library).Count);
    }

    [Fact]
    public void ABackupThisAppCantRead_IsLeftAlone()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        pc.Backup.Save();
        using (var backup = new SqliteConnection($"Data Source={pc.BackupFile};Pooling=False"))
        {
            backup.Open();
            using var command = backup.CreateCommand();
            command.CommandText = "PRAGMA user_version = 9999";
            command.ExecuteNonQuery();
        }
        pc.AddCleanup(1);
        Assert.Equal(LibraryBackupStatus.NeedsNewerApp, pc.Backup.Save(toReplace: pc.Backup.Check()).Status);

        File.WriteAllText(pc.BackupFile, "not a database, but long enough to be read as one");
        Assert.Equal(LibraryBackupStatus.Damaged, pc.Backup.Save().Status);
        Assert.Equal(LibraryBackupStatus.UpToDate, pc.Backup.Save(toReplace: pc.Backup.Check()).Status);
    }

    [Fact]
    public void WhilePhotosAreBeingMoved_NothingIsSaved()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        var cleanup = pc.AddCleanup(1);
        pc.Library.StartRun(new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch, CleanupAction.Deleted, cleanup.Targets![0], null, 0, 0, 0));

        pc.Backup.Save();

        Assert.False(File.Exists(pc.BackupFile));
    }

    [Fact]
    public void TurnedOff_TheCopyStaysUntilItsDeleted()
    {
        var pc = new Pc(_root, "first").SetUp().TurnOn();
        pc.Backup.Save();
        pc.Backup.TurnOff();
        pc.AddCleanup(1);
        Assert.Equal(LibraryBackupStatus.Off, pc.Backup.Save().Status);
        Assert.Equal(0, pc.Backup.Find(pc.BackupFolder)!.Cleanups);

        // On again, it's still this PC's own copy.
        Assert.Equal(LibraryBackupStatus.UpToDate, pc.TurnOn().Backup.Save().Status);
        pc.Backup.Delete();
        Assert.Empty(Directory.GetFiles(pc.BackupFolder));
        Assert.False(pc.File.Current.IsBackupOn);
        Assert.DoesNotContain(Directory.GetFiles(pc.DataFolder), file => file.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void ADriveThatIsGone_IsSaidNotRecreated()
    {
        var pc = new Pc(_root, "first").SetUp();
        var folder = Path.Combine(_root, "usb", "backup");
        pc.Backup.TurnOn(folder);
        Directory.Delete(folder);
        Assert.Equal(LibraryBackupStatus.FolderMissing, pc.Backup.Save().Status);
        Assert.False(Directory.Exists(folder));
        // Its backup can't be deleted now, so where it is isn't forgotten.
        Assert.Equal(LibraryBackupStatus.FolderMissing, pc.Backup.Delete().Status);
        Assert.Equal(folder, pc.File.Current.BackupFolder);
    }
}
