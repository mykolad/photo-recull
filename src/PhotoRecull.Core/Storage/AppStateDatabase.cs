using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.Core.Storage;

// The Windows app's state (settings, cleanups, picks, Google sign-in) in one
// SQLite file. Writes that belong together share a transaction, so the app never
// sees, say, a new pick next to the old cleanup details after an interruption.
public sealed partial class AppStateDatabase
{
    private const string DayFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly string _connectionString;
    private readonly string _computerId;
    private readonly Func<List<string>> _foldersSharedWithOtherPcs;

    // computerId tells this PC's runs from those of a library restored from another PC.
    public AppStateDatabase(string databasePath, string computerId = "", Func<List<string>>? foldersSharedWithOtherPcs = null)
    {
        _computerId = computerId;
        _foldersSharedWithOtherPcs = foldersSharedWithOtherPcs ?? (() => []);
        DatabasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        OpenOrRecreateIfDamaged();
        // Runs saved before the PC was recorded: no library could come from another one then.
        Execute("""
            UPDATE runs SET computer_id = $computer WHERE computer_id IS NULL;
            UPDATE review_folder_files SET computer_id = $computer WHERE computer_id IS NULL;
            """, ("$computer", _computerId));
    }

    public string DatabasePath { get; }

    // ------------------------------------------------------------------ settings

    public AppSettings LoadSettings()
    {
        using var connection = Open();
        var values = new Dictionary<string, string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT key, value FROM settings";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                values[reader.GetString(0)] = reader.GetString(1);
        }

        return new AppSettings
        {
            SignInBrowser = values.GetValueOrDefault(nameof(AppSettings.SignInBrowser)),
            Targets = values.TryGetValue(nameof(AppSettings.Targets), out var targets)
                ? JsonSerializer.Deserialize<List<TargetSettings>>(targets, JsonOptions) ?? []
                : [],
            TakeoutFolder = values.GetValueOrDefault(nameof(AppSettings.TakeoutFolder)),
            ShowCaptureTimesInUtc = values.GetValueOrDefault(nameof(AppSettings.ShowCaptureTimesInUtc)) == "true",
            DeveloperCredentialsPath = values.GetValueOrDefault(nameof(AppSettings.DeveloperCredentialsPath)),
            SetupCompletedAt = values.TryGetValue(nameof(AppSettings.SetupCompletedAt), out var completed)
                ? DateTimeOffset.Parse(completed, CultureInfo.InvariantCulture)
                : null,
        };
    }

    public void SaveSettings(AppSettings settings)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        SetOrRemoveSetting(transaction, nameof(AppSettings.SignInBrowser), settings.SignInBrowser);
        SetOrRemoveSetting(transaction, nameof(AppSettings.Targets), JsonSerializer.Serialize(settings.Targets, JsonOptions));
        SetOrRemoveSetting(transaction, nameof(AppSettings.TakeoutFolder), settings.TakeoutFolder);
        SetOrRemoveSetting(transaction, nameof(AppSettings.ShowCaptureTimesInUtc), settings.ShowCaptureTimesInUtc ? "true" : "false");
        SetOrRemoveSetting(transaction, nameof(AppSettings.DeveloperCredentialsPath), settings.DeveloperCredentialsPath);
        SetOrRemoveSetting(transaction, nameof(AppSettings.SetupCompletedAt),
            settings.SetupCompletedAt?.ToString("O", CultureInfo.InvariantCulture));
        transaction.Commit();
    }

    // ------------------------------------------------------------------ cleanups

    public List<Cleanup> LoadCleanups()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, from_day, to_day, state, picked_count, picked_at, last_activity_at, targets,
                   earliest_picked_day, latest_picked_day, to_remove_count, kept_by_user_count,
                   staged_count, removed_count, freed_bytes,
                   has_ever_run, first_run_at, to_remove_bytes, takeout_paths, cameras, last_day_in_export, media
            FROM cleanups
            ORDER BY from_day, to_day
            """;
        using var reader = command.ExecuteReader();
        var cleanups = new List<Cleanup>();
        while (reader.Read())
        {
            cleanups.Add(new Cleanup(
                Guid.Parse(reader.GetString(0)),
                ParseDay(reader.GetString(1)),
                ParseDay(reader.GetString(2)),
                Enum.Parse<CleanupState>(reader.GetString(3)),
                reader.GetInt32(4),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture))
            {
                Targets = reader.IsDBNull(7) ? null : JsonSerializer.Deserialize<List<TargetSettings>>(reader.GetString(7), JsonOptions),
                EarliestPickedDay = reader.IsDBNull(8) ? null : ParseDay(reader.GetString(8)),
                LatestPickedDay = reader.IsDBNull(9) ? null : ParseDay(reader.GetString(9)),
                ToRemoveCount = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                KeptByUserCount = reader.GetInt32(11),
                StagedCount = reader.GetInt32(12),
                RemovedCount = reader.GetInt32(13),
                FreedBytes = reader.GetInt64(14),
                HasEverRun = reader.GetBoolean(15),
                FirstRunAt = reader.IsDBNull(16) ? null : DateTimeOffset.Parse(reader.GetString(16), CultureInfo.InvariantCulture),
                ToRemoveBytes = reader.IsDBNull(17) ? null : reader.GetInt64(17),
                TakeoutPaths = reader.IsDBNull(18) ? null : JsonSerializer.Deserialize<List<string>>(reader.GetString(18), JsonOptions),
                Cameras = Enum.Parse<PhotoFilter>(reader.GetString(19)),
                LastDayInExport = reader.IsDBNull(20) ? null : ParseDay(reader.GetString(20)),
                Media = Enum.Parse<MediaFilter>(reader.GetString(21)),
            });
        }
        return cleanups;
    }

    public void SaveCleanup(Cleanup cleanup)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        UpsertCleanup(transaction, cleanup);
        transaction.Commit();
    }

    // Marks a Staged cleanup finished (Done or KeptEverything) once its staged photos were
    // all found gone, changing
    // nothing else, and only if no run of it started after lastRunId or is still going:
    // such a run (a delete or move back from Review staged, a stage that hasn't recorded
    // its first photo yet) may have changed its photos and counts since they were
    // checked. Returns whether it was marked.
    public bool SettleStagedCleanup(Guid cleanupId, CleanupState finishedState, long lastRunId, DateTimeOffset settledAt) =>
        ScalarOrNull("""
            UPDATE cleanups SET state = $finished, staged_count = 0, last_activity_at = $settledAt
            WHERE id = $id AND state = 'Staged'
              AND COALESCE((SELECT MAX(id) FROM runs WHERE cleanup_id = $id), 0) = $lastRunId
              AND NOT EXISTS (SELECT 1 FROM runs WHERE cleanup_id = $id AND status IN ('InProgress', 'Interrupting'));
            SELECT changes();
            """,
            ("$id", cleanupId.ToString()), ("$finished", finishedState.ToString()), ("$lastRunId", lastRunId),
            ("$settledAt", settledAt.ToString("O", CultureInfo.InvariantCulture))) == "1";

    // ------------------------------------------------------------------ picks

    // The picked photos taken on the cleanup's days, as the scan matches them: a pick can
    // reach past them (a whole Takeout, or a range narrowed since). Counted from the capture
    // times: the saved first and last days are in the time zone of when they were picked.
    public int CountPickedInRange(Cleanup cleanup, TimeZoneInfo captureDayTimeZone)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT SUM(captured_at_utc_ticks >= $from AND captured_at_utc_ticks < $until)
            FROM picked_photos WHERE cleanup_id = $cleanupId
            """;
        command.Parameters.AddWithValue("$cleanupId", cleanup.Id.ToString());
        command.Parameters.AddWithValue("$from", DateRangeFilter.StartOfDay(cleanup.From, captureDayTimeZone).UtcTicks);
        command.Parameters.AddWithValue("$until", DateRangeFilter.StartOfDay(cleanup.To.AddDays(1), captureDayTimeZone).UtcTicks);
        // No pick saved: its count is all there is.
        return command.ExecuteScalar() is long inRange ? (int)inRange : cleanup.PickedCount;
    }

    public PickCacheData? LoadPick(Guid cleanupId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.captured_at_utc_ticks, c.picked_at, c.earliest_picked_day, c.latest_picked_day
            FROM picked_photos p JOIN cleanups c ON c.id = p.cleanup_id
            WHERE p.cleanup_id = $cleanupId
            """;
        command.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
        using var reader = command.ExecuteReader();

        var timestamps = new List<DateTimeOffset>();
        DateTimeOffset pickedAt = default;
        DateOnly? earliest = null, latest = null;
        while (reader.Read())
        {
            timestamps.Add(new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero));
            pickedAt = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture);
            earliest = reader.IsDBNull(2) ? null : ParseDay(reader.GetString(2));
            latest = reader.IsDBNull(3) ? null : ParseDay(reader.GetString(3));
        }
        return timestamps.Count == 0 ? null : new PickCacheData(pickedAt.ToUniversalTime(), earliest, latest, timestamps);
    }

    // The pick and the cleanup that describes it are replaced together.
    // A new pick starts the cleanup's review afresh: the photos kept in the
    // previous one were kept against that pick, so they go with it.
    public void SavePickWithCleanup(Cleanup cleanup, IReadOnlyCollection<DateTimeOffset> pickedTimestamps)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        UpsertCleanup(transaction, cleanup);

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM picked_photos WHERE cleanup_id = $cleanupId;
                DELETE FROM kept_photos WHERE cleanup_id = $cleanupId;
                """;
            delete.Parameters.AddWithValue("$cleanupId", cleanup.Id.ToString());
            delete.ExecuteNonQuery();
        }

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO picked_photos (cleanup_id, captured_at_utc_ticks) VALUES ($cleanupId, $ticks)";
            insert.Parameters.AddWithValue("$cleanupId", cleanup.Id.ToString());
            var ticks = insert.Parameters.Add("$ticks", SqliteType.Integer);
            foreach (var timestamp in pickedTimestamps)
            {
                ticks.Value = timestamp.UtcTicks;
                insert.ExecuteNonQuery();
            }
        }
        transaction.Commit();
    }

    // ------------------------------------------------------------------ photos the user chose to keep

    public HashSet<string> LoadKeptPhotoPaths(Guid cleanupId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT file_path FROM kept_photos WHERE cleanup_id = $cleanupId";
        command.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
        using var reader = command.ExecuteReader();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
            paths.Add(reader.GetString(0));
        return paths;
    }

    // Windows paths are case-insensitive for all letters, not only ASCII as SQLite's
    // NOCASE is, so photos are keyed by the same upper-casing OrdinalIgnoreCase uses.
    public void SetPhotoKept(Guid cleanupId, string filePath, bool isKept) =>
        Execute(isKept
                ? "INSERT OR IGNORE INTO kept_photos (cleanup_id, path_key, file_path) VALUES ($cleanupId, $key, $path)"
                : "DELETE FROM kept_photos WHERE cleanup_id = $cleanupId AND path_key = $key",
            ("$cleanupId", cleanupId.ToString()), ("$key", filePath.ToUpperInvariant()), ("$path", filePath));

    // ------------------------------------------------------------------ cover photos

    // Replaces the cleanup's covers: each scan picks them again.
    public void SaveCoverPaths(Guid cleanupId, IReadOnlyList<string> paths)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM cleanup_covers WHERE cleanup_id = $cleanupId";
            delete.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
            delete.ExecuteNonQuery();
        }
        for (int position = 0; position < paths.Count; position++)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO cleanup_covers (cleanup_id, position, file_path) VALUES ($cleanupId, $position, $path)";
            insert.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
            insert.Parameters.AddWithValue("$position", position);
            insert.Parameters.AddWithValue("$path", paths[position]);
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // Replaces the cleanup's counts: a scan again counts every day of its range anew.
    public void SaveDayCounts(Guid cleanupId, IReadOnlyDictionary<DateOnly, int> counts)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM cleanup_day_counts WHERE cleanup_id = $cleanupId";
            delete.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
            delete.ExecuteNonQuery();
        }
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO cleanup_day_counts (cleanup_id, day, photos) VALUES ($cleanupId, $day, $photos)";
        foreach (var (day, photos) in counts)
        {
            insert.Parameters.Clear();
            insert.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
            insert.Parameters.AddWithValue("$day", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$photos", photos);
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public Dictionary<Guid, Dictionary<DateOnly, int>> LoadDayCounts()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cleanup_id, day, photos FROM cleanup_day_counts";
        using var reader = command.ExecuteReader();
        var counts = new Dictionary<Guid, Dictionary<DateOnly, int>>();
        while (reader.Read())
        {
            var cleanupId = Guid.Parse(reader.GetString(0));
            if (!counts.TryGetValue(cleanupId, out var days))
                counts[cleanupId] = days = [];
            days[DateOnly.ParseExact(reader.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture)] = reader.GetInt32(2);
        }
        return counts;
    }

    public Dictionary<Guid, List<string>> LoadCoverPaths()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cleanup_id, file_path FROM cleanup_covers ORDER BY cleanup_id, position";
        using var reader = command.ExecuteReader();
        var covers = new Dictionary<Guid, List<string>>();
        while (reader.Read())
        {
            var id = Guid.Parse(reader.GetString(0));
            if (!covers.TryGetValue(id, out var paths))
                covers[id] = paths = [];
            paths.Add(reader.GetString(1));
        }
        return covers;
    }

    // Forgets a cleanup with its pick and the photos kept in it; files are never
    // touched. Checked again here, against what's saved, so a screen opened before
    // a stage or delete can't discard a cleanup that has run one since: its runs
    // stay in History. Returns whether it was discarded.
    public bool DiscardCleanup(Guid cleanupId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM cleanups
            WHERE id = $cleanupId
              AND state IN ('Picked', 'ReadyToAct') AND staged_count = 0 AND removed_count = 0
              AND has_ever_run = 0 AND NOT EXISTS (SELECT 1 FROM runs WHERE runs.cleanup_id = $cleanupId)
            """;
        command.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
        return command.ExecuteNonQuery() > 0;
    }

    // ------------------------------------------------------------------ stage and delete runs

    // The runs and the cleanup's new state (Staged or Done, counts) belong together.
    public void RecordRunsWithCleanup(Cleanup cleanup, IReadOnlyCollection<CleanupRun> runs)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        UpsertCleanup(transaction, cleanup);
        using (var markRun = connection.CreateCommand())
        {
            markRun.Transaction = transaction;
            markRun.CommandText = "UPDATE cleanups SET has_ever_run = 1, first_run_at = COALESCE(first_run_at, $firstRanAt) WHERE id = $cleanupId";
            markRun.Parameters.AddWithValue("$cleanupId", cleanup.Id.ToString());
            markRun.Parameters.AddWithValue("$firstRanAt", runs.Count == 0
                ? DBNull.Value
                : runs.Min(r => r.RanAt).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            markRun.ExecuteNonQuery();
        }
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO runs (cleanup_id, ran_at, action, target_name, target_folder, destination,
                              succeeded_count, failed_count, freed_bytes, computer_id)
            VALUES ($cleanupId, $ranAt, $action, $targetName, $targetFolder, $destination,
                    $succeeded, $failed, $freed, $computer)
            """;
        foreach (var run in runs)
        {
            insert.Parameters.Clear();
            insert.Parameters.AddWithValue("$cleanupId", run.CleanupId.ToString());
            // Stored in UTC so that sorting the text sorts by time, even across a
            // daylight-saving change.
            insert.Parameters.AddWithValue("$ranAt", run.RanAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$action", run.Action.ToString());
            insert.Parameters.AddWithValue("$targetName", run.Target.Name);
            insert.Parameters.AddWithValue("$targetFolder", run.Target.FolderPath);
            insert.Parameters.AddWithValue("$destination", (object?)run.Destination ?? DBNull.Value);
            insert.Parameters.AddWithValue("$succeeded", run.SucceededCount);
            insert.Parameters.AddWithValue("$failed", run.FailedCount);
            insert.Parameters.AddWithValue("$freed", run.FreedBytes);
            insert.Parameters.AddWithValue("$computer", _computerId);
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public List<CleanupRun> LoadRunsNewestFirst()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT cleanup_id, ran_at, action, target_name, target_folder, destination,
                   succeeded_count, failed_count, freed_bytes, id, status, photos_recorded, went_to_recycle_bin, computer_id
            FROM runs ORDER BY ran_at DESC, id DESC
            """;
        using var reader = command.ExecuteReader();
        var runs = new List<CleanupRun>();
        var sharedFolders = _foldersSharedWithOtherPcs();
        while (reader.Read())
        {
            bool ranOnThisPc = reader.IsDBNull(13) || reader.GetString(13) == _computerId;
            runs.Add(new CleanupRun(
                Guid.Parse(reader.GetString(0)),
                DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                Enum.Parse<CleanupAction>(reader.GetString(2)),
                new TargetSettings(reader.GetString(3), reader.GetString(4)),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetInt64(8))
            {
                Id = reader.GetInt64(9),
                Status = Enum.Parse<RunStatus>(reader.GetString(10)),
                PhotosRecorded = reader.GetBoolean(11),
                WentToRecycleBin = reader.IsDBNull(12) ? null : reader.GetBoolean(12),
                RanOnThisPc = ranOnThisPc,
                ComputerId = reader.IsDBNull(13) ? "" : reader.GetString(13),
                IsDestinationKnownHere = ranOnThisPc || (!reader.IsDBNull(5) && IsSamePlaceOnEveryPc(reader.GetString(5), sharedFolders)),
            });
        }
        return runs;
    }

    // A network folder is one place by the same name from any PC; a mapped drive isn't.
    private static bool IsSamePlaceOnEveryPc(string folder, List<string> sharedFolders) =>
        (folder.StartsWith(@"\\", StringComparison.Ordinal) && folder is not [_, _, '?' or '.', '\\', ..])
            || sharedFolders.Exists(shared => FileActions.IsSameOrInside(folder, shared));

    // ------------------------------------------------------------------ the run log, written as a run goes

    // Saved before the first file is touched. Counts start at zero; the photos'
    // outcomes follow one by one, and CompleteRunsWithCleanup sums them up.
    public long StartRun(CleanupRun run)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE cleanups SET has_ever_run = 1, first_run_at = COALESCE(first_run_at, $ranAt) WHERE id = $cleanupId;
            INSERT INTO runs (cleanup_id, ran_at, action, target_name, target_folder, destination,
                              succeeded_count, failed_count, freed_bytes, status, photos_recorded, went_to_recycle_bin, computer_id)
            VALUES ($cleanupId, $ranAt, $action, $targetName, $targetFolder, $destination, 0, 0, 0, 'InProgress', 1, $recycled, $computer);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$cleanupId", run.CleanupId.ToString());
        command.Parameters.AddWithValue("$ranAt", run.RanAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$action", run.Action.ToString());
        command.Parameters.AddWithValue("$targetName", run.Target.Name);
        command.Parameters.AddWithValue("$targetFolder", run.Target.FolderPath);
        command.Parameters.AddWithValue("$recycled", run.WentToRecycleBin is { } recycled ? (object)(recycled ? 1 : 0) : DBNull.Value);
        command.Parameters.AddWithValue("$destination", (object?)run.Destination ?? DBNull.Value);
        command.Parameters.AddWithValue("$computer", _computerId);
        return (long)command.ExecuteScalar()!;
    }

    // Each photo is saved as soon as it's done, so a crash loses at most the one
    // being moved at that moment. keptFor marks a photo that went back (to where
    // file.Destination says) as kept in that cleanup, in the same transaction, with
    // alsoKept: the still a Live Photo's video belongs to, when only the video went back.
    public void RecordRunFile(long runId, RunFile file, Guid? keptFor = null, string? alsoKept = null)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO run_files (run_id, path, destination, video_path, video_destination, succeeded, failure_reason, bytes,
                    photo, photo_copies, video_bytes)
                VALUES ($runId, $path, $destination, $videoPath, $videoDestination, $succeeded, $reason, $bytes, $photo, $photoCopies, $videoBytes)
                """;
            insert.Parameters.AddWithValue("$runId", runId);
            insert.Parameters.AddWithValue("$path", file.Path);
            insert.Parameters.AddWithValue("$destination", (object?)file.Destination ?? DBNull.Value);
            insert.Parameters.AddWithValue("$videoPath", (object?)file.VideoPath ?? DBNull.Value);
            insert.Parameters.AddWithValue("$videoDestination", (object?)file.VideoDestination ?? DBNull.Value);
            insert.Parameters.AddWithValue("$succeeded", file.Succeeded ? 1 : 0);
            insert.Parameters.AddWithValue("$reason", (object?)file.FailureReason ?? DBNull.Value);
            insert.Parameters.AddWithValue("$bytes", file.Bytes);
            insert.Parameters.AddWithValue("$videoBytes", (object?)file.VideoBytes ?? DBNull.Value);
            insert.Parameters.AddWithValue("$photo", (object?)file.Photo?.Number ?? DBNull.Value);
            insert.Parameters.AddWithValue("$photoCopies", (object?)file.Photo?.Copies ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }
        if (keptFor is { } cleanupId && file.Succeeded && file.Destination is { } keptPath)
        {
            foreach (var path in alsoKept is null ? [keptPath] : new[] { keptPath, alsoKept })
            {
                using var keep = connection.CreateCommand();
                keep.Transaction = transaction;
                keep.CommandText = "INSERT OR IGNORE INTO kept_photos (cleanup_id, path_key, file_path) VALUES ($cleanupId, $key, $path)";
                keep.Parameters.AddWithValue("$cleanupId", cleanupId.ToString());
                keep.Parameters.AddWithValue("$key", path.ToUpperInvariant());
                keep.Parameters.AddWithValue("$path", path);
                keep.ExecuteNonQuery();
            }
        }
        SaveWhatIsInTheReviewFolder(transaction, runId, file);
        transaction.Commit();
    }

    // Outlives the runs' History entries. Per file, unlike what's kept: of a Live Photo's two
    // files, only one may go. With files of several PCs at one path, a PC acts on its own.
    private void SaveWhatIsInTheReviewFolder(SqliteTransaction transaction, long runId, RunFile file)
    {
        var sharedFolders = _foldersSharedWithOtherPcs();
        foreach (var (from, to, isGone) in new[]
        {
            (file.Path, file.Destination, file.Succeeded),
            (file.VideoPath, file.VideoDestination, file.Succeeded || file.VideoBytes is not null),
        })
        {
            if (from is null || (to is null && !isGone))
                continue;
            using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM review_folder_files
                    WHERE $isToShared AND path = $to AND cleanup_id = (SELECT cleanup_id FROM runs WHERE id = $runId AND action = 'Staged');
                INSERT OR REPLACE INTO review_folder_files (cleanup_id, path, computer_id, went_back)
                    SELECT cleanup_id, $to, CASE WHEN $isToShared THEN '' ELSE $computer END, 0
                    FROM runs WHERE id = $runId AND action = 'Staged' AND $to IS NOT NULL;
                UPDATE review_folder_files SET went_back = $to IS NOT NULL, is_gone = 1
                    WHERE path = $from AND NOT is_gone
                        AND cleanup_id = (SELECT cleanup_id FROM runs WHERE id = $runId AND action IN ('MovedBack', 'Deleted'))
                        AND ($isFromShared OR computer_id = $computer OR 1 = (
                            SELECT COUNT(*) FROM review_folder_files AS f
                            WHERE f.path = $from AND f.cleanup_id = review_folder_files.cleanup_id AND NOT f.is_gone));
                """;
            command.Parameters.AddWithValue("$computer", _computerId);
            command.Parameters.AddWithValue("$isFromShared", IsSamePlaceOnEveryPc(from, sharedFolders) ? 1 : 0);
            command.Parameters.AddWithValue("$isToShared", to is not null && IsSamePlaceOnEveryPc(to, sharedFolders) ? 1 : 0);
            command.Parameters.AddWithValue("$runId", runId);
            command.Parameters.AddWithValue("$from", from);
            command.Parameters.AddWithValue("$to", (object?)to ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
    }

    public List<ReviewFolderFile> LoadReviewFolderFiles()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cleanup_id, path, computer_id, is_gone FROM review_folder_files";
        using var reader = command.ExecuteReader();
        var files = new List<ReviewFolderFile>();
        while (reader.Read())
            files.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
        return files;
    }

    // Whether the app moved every file it ever put in the cleanup's review folder back.
    public bool WentEveryFileBack(Guid cleanupId) =>
        ScalarOrNull("SELECT MIN(went_back) FROM review_folder_files WHERE cleanup_id = $id", ("$id", cleanupId.ToString())) == "1";

    public List<RunFile> LoadRunFiles(long runId) => LoadRunFiles(runId, onlySucceeded: false, limit: -1);

    // A few of the files the run did act on, e.g. for History's thumbnails.
    public List<RunFile> LoadSucceededRunFiles(long runId, int limit) => LoadRunFiles(runId, onlySucceeded: true, limit);

    private List<RunFile> LoadRunFiles(long runId, bool onlySucceeded, int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT path, destination, video_path, video_destination, succeeded, failure_reason, bytes, video_bytes
            FROM run_files WHERE run_id = $runId {(onlySucceeded ? "AND succeeded = 1" : "")} ORDER BY rowid LIMIT $limit
            """;
        command.Parameters.AddWithValue("$runId", runId);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var files = new List<RunFile>();
        while (reader.Read())
        {
            files.Add(new RunFile(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetBoolean(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt64(6))
            {
                VideoBytes = reader.IsDBNull(7) ? null : reader.GetInt64(7),
            });
        }
        return files;
    }

    // The runs' totals and the cleanup's new state (Staged or Done, counts) are
    // saved together, as one step.
    public void CompleteRunsWithCleanup(Cleanup cleanup, IReadOnlyCollection<CleanupRun> runs)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        UpsertCleanup(transaction, cleanup);
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE runs SET succeeded_count = $succeeded, failed_count = $failed, freed_bytes = $freed,
                photos_completed = $photos, status = 'Complete'
            WHERE id = $id
            """;
        foreach (var run in runs)
        {
            update.Parameters.Clear();
            update.Parameters.AddWithValue("$id", run.Id);
            update.Parameters.AddWithValue("$succeeded", run.SucceededCount);
            update.Parameters.AddWithValue("$failed", run.FailedCount);
            update.Parameters.AddWithValue("$photos", (object?)run.PhotosCompleted ?? DBNull.Value);
            update.Parameters.AddWithValue("$freed", run.FreedBytes);
            update.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // At startup, a run still in progress was cut off by a crash or power loss
    // (only one PhotoRecull runs per data folder). Its totals come from the photos
    // it recorded, and its cleanup's counts take them in; the cleanup stays as it
    // was (Ready to act), so the rest can be done when it's opened again.
    // Returns how many runs were interrupted.
    public int FinishInterruptedRuns()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE runs SET
                succeeded_count = (SELECT COALESCE(SUM(succeeded), 0) FROM run_files WHERE run_id = runs.id),
                failed_count    = (SELECT COUNT(*) - COALESCE(SUM(succeeded), 0) FROM run_files WHERE run_id = runs.id),
                freed_bytes     = CASE action WHEN 'Deleted'
                                  THEN (SELECT COALESCE(SUM(bytes), 0) FROM run_files WHERE run_id = runs.id) ELSE 0 END,
                status = 'Interrupting'
            WHERE status = 'InProgress';
            """;
        command.ExecuteNonQuery();
        SavePhotosCompletedOfInterruptedRuns(transaction);

        command.CommandText = """
            UPDATE cleanups SET
                staged_count  = staged_count  + (SELECT COALESCE(SUM(succeeded_count), 0) FROM runs
                                                 WHERE cleanup_id = cleanups.id AND status = 'Interrupting' AND action = 'Staged'),
                removed_count = removed_count + (SELECT COALESCE(SUM(COALESCE(photos_completed, succeeded_count)), 0) FROM runs
                                                 WHERE cleanup_id = cleanups.id AND status = 'Interrupting' AND action = 'Deleted'),
                freed_bytes   = freed_bytes   + (SELECT COALESCE(SUM(freed_bytes), 0) FROM runs
                                                 WHERE cleanup_id = cleanups.id AND status = 'Interrupting'),
                to_remove_bytes = NULL,
                -- Photos, as the count is saved: one with a copy left on another backup still counts.
                to_remove_count = CASE WHEN to_remove_count IS NULL THEN NULL ELSE MAX(0, to_remove_count
                                  - (SELECT COALESCE(SUM(COALESCE(photos_completed, succeeded_count)), 0) FROM runs
                                     WHERE cleanup_id = cleanups.id AND status = 'Interrupting'
                                       AND action IN ('Staged', 'Deleted'))) END,
                -- Photos moved back were kept as each one went back.
                kept_by_user_count = kept_by_user_count + (SELECT COALESCE(SUM(succeeded_count), 0) FROM runs
                                     WHERE cleanup_id = cleanups.id AND status = 'Interrupting' AND action = 'MovedBack')
            WHERE id IN (SELECT cleanup_id FROM runs WHERE status = 'Interrupting');

            UPDATE runs SET status = 'Interrupted' WHERE status = 'Interrupting';
            SELECT changes();
            """;
        int interrupted = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        transaction.Commit();
        return interrupted;
    }

    // A crash leaves every run of the act it cut off in progress: each photo counts in the
    // run that completed its last copy, so trying the rest again later counts it once.
    private static void SavePhotosCompletedOfInterruptedRuns(SqliteTransaction transaction)
    {
        var acts = new Dictionary<(string CleanupId, string RanAt), List<(long RunId, ActPhoto? Photo, bool Succeeded)>>();
        using (var select = transaction.Connection!.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT r.cleanup_id, r.ran_at, f.run_id, f.photo, f.photo_copies, f.succeeded
                FROM run_files f JOIN runs r ON r.id = f.run_id
                WHERE r.status = 'Interrupting' ORDER BY f.rowid
                """;
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var act = (reader.GetString(0), reader.GetString(1));
                if (!acts.TryGetValue(act, out var files))
                    acts[act] = files = [];
                files.Add((reader.GetInt64(2),
                    reader.IsDBNull(3) || reader.IsDBNull(4) ? null : new ActPhoto(reader.GetInt32(3), reader.GetInt32(4)),
                    reader.GetBoolean(5)));
            }
        }
        using var update = transaction.Connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE runs SET photos_completed = $photos WHERE id = $id";
        foreach (var files in acts.Values)
        {
            foreach (var (runId, photos) in PhotosCompleted.PerRun(files) ?? [])
            {
                update.Parameters.Clear();
                update.Parameters.AddWithValue("$id", runId);
                update.Parameters.AddWithValue("$photos", photos);
                update.ExecuteNonQuery();
            }
        }
    }

    // Forgets a run in History: only the record goes, never any file.
    // What a delete freed stays in Library's yearly total: only the History entry goes.
    public void RemoveRun(long runId) => Execute("""
        BEGIN;
        INSERT INTO removed_deletes (cleanup_id, ran_at, succeeded_count, freed_bytes, photos_completed)
            SELECT cleanup_id, ran_at, succeeded_count, freed_bytes, photos_completed FROM runs WHERE id = $id AND action = 'Deleted';
        DELETE FROM runs WHERE id = $id;
        COMMIT;
        """, ("$id", runId));

    // Every delete, including those since removed from History.
    public List<FreedByDelete> LoadFreedByDeletes()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT cleanup_id, ran_at, COALESCE(photos_completed, succeeded_count), freed_bytes FROM runs WHERE action = 'Deleted'
            UNION ALL
            SELECT cleanup_id, ran_at, COALESCE(photos_completed, succeeded_count), freed_bytes FROM removed_deletes
            """;
        using var reader = command.ExecuteReader();
        var deletes = new List<FreedByDelete>();
        while (reader.Read())
            deletes.Add(new FreedByDelete(
                Guid.Parse(reader.GetString(0)),
                DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                reader.GetInt32(2),
                reader.GetInt64(3)));
        return deletes;
    }

    // ------------------------------------------------------------------ key/value used by the Google token store

    public string? GetGoogleTokenValue(string key) =>
        ScalarOrNull("SELECT value FROM google_token WHERE key = $key", ("$key", key));

    public void SetGoogleTokenValue(string key, string value) =>
        Execute("INSERT INTO google_token (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$key", key), ("$value", value));

    public void DeleteGoogleTokenValue(string key) =>
        Execute("DELETE FROM google_token WHERE key = $key", ("$key", key));

    public void ClearGoogleToken() => Execute("DELETE FROM google_token");

    public bool HasGoogleToken() => ScalarOrNull("SELECT 1 FROM google_token LIMIT 1") is not null;

    // ------------------------------------------------------------------ plumbing

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragmas = connection.CreateCommand();
        pragmas.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragmas.ExecuteNonQuery();
        return connection;
    }

    // A file that isn't a usable database (not SQLite at all, or a damaged page
    // that only shows up once a table is read) is moved aside and a fresh one
    // created, so the app can still start; the old files are kept for recovery.
    private void OpenOrRecreateIfDamaged()
    {
        bool isUsable;
        try
        {
            CreateOrMigrateSchema();
            isUsable = ScalarOrNull("PRAGMA quick_check") == "ok";
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26) // SQLITE_CORRUPT, SQLITE_NOTADB
        {
            isUsable = false;
        }

        if (!isUsable)
        {
            SetDamagedFilesAside();
            CreateOrMigrateSchema();
        }
    }

    // The write-ahead log and shared-memory files go too: a log left next to a
    // fresh database could otherwise be replayed into it.
    private void SetDamagedFilesAside()
    {
        SqliteConnection.ClearAllPools();
        var suffix = $".damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
        foreach (var companion in new[] { "", "-wal", "-shm" })
        {
            var path = DatabasePath + companion;
            if (File.Exists(path))
                File.Move(path, path + suffix, overwrite: true);
        }
    }

    private void CreateOrMigrateSchema()
    {
        using var connection = Open();
        using (var walMode = connection.CreateCommand())
        {
            walMode.CommandText = "PRAGMA journal_mode = WAL";
            walMode.ExecuteNonQuery();
        }

        int version = Convert.ToInt32(ScalarOrNull(connection, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        for (; version < SchemaMigrations.Length; version++)
        {
            using var transaction = connection.BeginTransaction();
            using var migrate = connection.CreateCommand();
            migrate.Transaction = transaction;
            migrate.CommandText = $"{SchemaMigrations[version]}{Environment.NewLine}PRAGMA user_version = {version + 1};";
            migrate.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    internal static int SchemaVersion => SchemaMigrations.Length;

    // Applied in order; a database at user_version n runs migrations n.. onwards.
    // Never edit a released migration: add a new one instead.
    private static readonly string[] SchemaMigrations =
    [
        """
        CREATE TABLE settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL);

        CREATE TABLE cleanups (
            id                  TEXT PRIMARY KEY,
            from_day            TEXT NOT NULL,
            to_day              TEXT NOT NULL,
            state               TEXT NOT NULL,
            picked_count        INTEGER NOT NULL,
            picked_at           TEXT NOT NULL,
            last_activity_at    TEXT NOT NULL,
            targets             TEXT,
            earliest_picked_day TEXT,
            latest_picked_day   TEXT,
            to_remove_count     INTEGER,
            kept_by_user_count  INTEGER NOT NULL DEFAULT 0,
            staged_count        INTEGER NOT NULL DEFAULT 0,
            removed_count       INTEGER NOT NULL DEFAULT 0,
            freed_bytes         INTEGER NOT NULL DEFAULT 0);

        CREATE TABLE picked_photos (
            cleanup_id            TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            captured_at_utc_ticks INTEGER NOT NULL);
        CREATE INDEX picked_photos_by_cleanup ON picked_photos (cleanup_id);

        CREATE TABLE google_token (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL);
        """,
        """
        CREATE TABLE kept_photos (
            cleanup_id TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            path_key   TEXT NOT NULL,
            file_path  TEXT NOT NULL,
            PRIMARY KEY (cleanup_id, path_key));

        CREATE TABLE runs (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            cleanup_id      TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            ran_at          TEXT NOT NULL,
            action          TEXT NOT NULL,
            target_kind     TEXT NOT NULL,
            target_folder   TEXT NOT NULL,
            destination     TEXT,
            succeeded_count INTEGER NOT NULL,
            failed_count    INTEGER NOT NULL,
            freed_bytes     INTEGER NOT NULL);
        CREATE INDEX runs_by_time ON runs (ran_at);
        """,
        """
        CREATE INDEX runs_by_cleanup ON runs (cleanup_id);
        """,
        """
        ALTER TABLE runs ADD COLUMN status TEXT NOT NULL DEFAULT 'Complete';

        CREATE TABLE run_files (
            run_id            INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
            path              TEXT NOT NULL,
            destination       TEXT,
            video_path        TEXT,
            video_destination TEXT,
            succeeded         INTEGER NOT NULL,
            failure_reason    TEXT,
            bytes             INTEGER NOT NULL);
        CREATE INDEX run_files_by_run ON run_files (run_id);
        """,
        """
        ALTER TABLE cleanups ADD COLUMN has_ever_run INTEGER NOT NULL DEFAULT 0;
        UPDATE cleanups SET has_ever_run = 1 WHERE EXISTS (SELECT 1 FROM runs WHERE runs.cleanup_id = cleanups.id);
        """,
        """
        -- Runs saved before photos were recorded one by one have none to read.
        ALTER TABLE runs ADD COLUMN photos_recorded INTEGER NOT NULL DEFAULT 0;
        -- What a delete did; null for runs saved before it was recorded.
        ALTER TABLE runs ADD COLUMN went_to_recycle_bin INTEGER;
        """,
        """
        -- A target is any folder, with a name, rather than one of two kinds: the
        -- OneDrive and Synology Photos targets keep those names.
        ALTER TABLE runs RENAME COLUMN target_kind TO target_name;
        UPDATE runs SET target_name = 'Synology Photos' WHERE target_name = 'SynologyPhotos';

        UPDATE settings SET value = (
            SELECT json_group_array(json_object(
                'Name', CASE json_extract(target.value, '$.Kind') WHEN 'SynologyPhotos' THEN 'Synology Photos' ELSE json_extract(target.value, '$.Kind') END,
                'FolderPath', json_extract(target.value, '$.FolderPath')))
            FROM json_each(settings.value) AS target)
        WHERE key = 'Targets';

        UPDATE cleanups SET targets = (
            SELECT json_group_array(json_object(
                'Name', CASE json_extract(target.value, '$.Kind') WHEN 'SynologyPhotos' THEN 'Synology Photos' ELSE json_extract(target.value, '$.Kind') END,
                'FolderPath', json_extract(target.value, '$.FolderPath')))
            FROM json_each(cleanups.targets) AS target)
        WHERE targets IS NOT NULL;
        """,
        """
        -- When the cleanup's first stage or delete started, kept like has_ever_run after
        -- its runs are removed from History. The Store build's free trial is the cleanup
        -- that ran first.
        ALTER TABLE cleanups ADD COLUMN first_run_at TEXT;
        UPDATE cleanups SET first_run_at = (SELECT MIN(ran_at) FROM runs WHERE runs.cleanup_id = cleanups.id);
        """,
        """
        -- A few photos that stayed, for the cleanup's card in Library.
        CREATE TABLE cleanup_covers (
            cleanup_id TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            position   INTEGER NOT NULL,
            file_path  TEXT NOT NULL,
            PRIMARY KEY (cleanup_id, position));
        """,
        """
        -- Deletes removed from History, for Library's yearly total of space freed.
        CREATE TABLE removed_deletes (
            cleanup_id      TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            ran_at          TEXT NOT NULL,
            succeeded_count INTEGER NOT NULL,
            freed_bytes     INTEGER NOT NULL);
        """,
        """
        -- Photos rather than files: one deleted from two backups is one photo.
        ALTER TABLE runs ADD COLUMN photos_completed INTEGER;
        ALTER TABLE removed_deletes ADD COLUMN photos_completed INTEGER;
        """,
        """
        -- Which photo of its act each file is, so a crash's runs count photos too.
        ALTER TABLE run_files ADD COLUMN photo INTEGER;
        ALTER TABLE run_files ADD COLUMN photo_copies INTEGER;
        """,
        """
        -- Photos per day of each cleanup's range, counted by its scan, for Photos by day.
        CREATE TABLE cleanup_day_counts (
            cleanup_id TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            day        TEXT NOT NULL,
            photos     INTEGER NOT NULL,
            PRIMARY KEY (cleanup_id, day));
        """,
        """
        -- The size of the photos a scan found to remove, for the Library card.
        ALTER TABLE cleanups ADD COLUMN to_remove_bytes INTEGER;
        """,
        """
        -- Each file ever moved to a cleanup's review folder, by its path there, and whether
        -- it was moved back. Filled from the runs so far, in the order things happened.
        CREATE TABLE review_folder_files (
            cleanup_id TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            path       TEXT NOT NULL COLLATE NOCASE,
            went_back  INTEGER NOT NULL,
            PRIMARY KEY (cleanup_id, path));
        INSERT OR REPLACE INTO review_folder_files (cleanup_id, path, went_back)
            SELECT cleanup_id, path, went_back FROM (
                SELECT r.cleanup_id, f.rowid AS happened, f.destination AS path, 0 AS went_back
                    FROM run_files f JOIN runs r ON r.id = f.run_id WHERE r.action = 'Staged' AND f.destination IS NOT NULL
                UNION ALL
                SELECT r.cleanup_id, f.rowid, f.video_destination, 0
                    FROM run_files f JOIN runs r ON r.id = f.run_id WHERE r.action = 'Staged' AND f.video_destination IS NOT NULL
                UNION ALL
                SELECT r.cleanup_id, f.rowid, f.path, 1
                    FROM run_files f JOIN runs r ON r.id = f.run_id WHERE r.action = 'MovedBack' AND f.destination IS NOT NULL
                UNION ALL
                SELECT r.cleanup_id, f.rowid, f.video_path, 1
                    FROM run_files f JOIN runs r ON r.id = f.run_id WHERE r.action = 'MovedBack' AND f.video_destination IS NOT NULL)
            ORDER BY happened;
        -- Runs from before files were recorded: what they moved isn't known, so never all back.
        INSERT OR IGNORE INTO review_folder_files (cleanup_id, path, went_back)
            SELECT cleanup_id, COALESCE(destination, ''), 0 FROM runs WHERE action = 'Staged' AND photos_recorded = 0;
        """,
        """
        -- The Google Takeout export a pick was read from, so picking again reads it again.
        ALTER TABLE cleanups ADD COLUMN takeout_paths TEXT;
        """,
        """
        -- Whose photos a cleanup's Review shows and removes; until now, a setting of each folder.
        ALTER TABLE cleanups ADD COLUMN cameras TEXT NOT NULL DEFAULT 'Phones';
        """,
        """
        -- The PC a run was on: a review folder missing on another PC wasn't emptied.
        ALTER TABLE runs ADD COLUMN computer_id TEXT;
        """,
        """
        -- The PC each file is on: the same path on two PCs is two files. Empty where both see one.
        CREATE TABLE review_folder_files_by_pc (
            cleanup_id  TEXT NOT NULL REFERENCES cleanups(id) ON DELETE CASCADE,
            path        TEXT NOT NULL COLLATE NOCASE,
            computer_id TEXT,
            went_back   INTEGER NOT NULL,
            PRIMARY KEY (cleanup_id, path, computer_id));
        INSERT INTO review_folder_files_by_pc (cleanup_id, path, went_back)
            SELECT cleanup_id, path, went_back FROM review_folder_files;
        DROP TABLE review_folder_files;
        ALTER TABLE review_folder_files_by_pc RENAME TO review_folder_files;
        """,
        """
        -- Whether each file is gone from the review folder, moved back or deleted, and the size
        -- of a Live Photo's video, which can be gone before its photo is.
        ALTER TABLE run_files ADD COLUMN video_bytes INTEGER;
        ALTER TABLE review_folder_files ADD COLUMN is_gone INTEGER NOT NULL DEFAULT 0;
        UPDATE review_folder_files SET is_gone = 1 WHERE went_back = 1;
        UPDATE review_folder_files SET is_gone = 1 WHERE (cleanup_id, path) IN (
            SELECT cleanup_id, path FROM (
                SELECT cleanup_id, path, is_delete, MAX(happened) FROM (
                    SELECT r.cleanup_id, f.rowid AS happened, f.destination AS path, 0 AS is_delete
                        FROM run_files f JOIN runs r ON r.id = f.run_id WHERE r.action = 'Staged' AND f.destination IS NOT NULL
                    UNION ALL
                    SELECT r.cleanup_id, f.rowid, f.video_destination, 0
                        FROM run_files f JOIN runs r ON r.id = f.run_id WHERE r.action = 'Staged' AND f.video_destination IS NOT NULL
                    UNION ALL
                    SELECT r.cleanup_id, f.rowid, f.path, 1
                        FROM run_files f JOIN runs r ON r.id = f.run_id WHERE r.action = 'Deleted' AND f.succeeded = 1
                    UNION ALL
                    SELECT r.cleanup_id, f.rowid, f.video_path, 1
                        FROM run_files f JOIN runs r ON r.id = f.run_id
                        WHERE r.action = 'Deleted' AND f.video_path IS NOT NULL AND (f.succeeded = 1 OR f.bytes > 0))
                GROUP BY cleanup_id, path COLLATE NOCASE)
            WHERE is_delete = 1);
        """,
        """
        -- For one read before, the day before its last photo is all that's known.
        ALTER TABLE cleanups ADD COLUMN last_day_in_export TEXT;
        UPDATE cleanups SET last_day_in_export = date(latest_picked_day, '-1 day') WHERE takeout_paths IS NOT NULL;
        """,
        """
        ALTER TABLE cleanups ADD COLUMN media TEXT NOT NULL DEFAULT 'PhotosAndVideos';
        """,
    ];

    private static void UpsertCleanup(SqliteTransaction transaction, Cleanup cleanup)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO cleanups (id, from_day, to_day, state, picked_count, picked_at, last_activity_at, targets,
                                  earliest_picked_day, latest_picked_day, to_remove_count, kept_by_user_count,
                                  staged_count, removed_count, freed_bytes, to_remove_bytes, takeout_paths, cameras, last_day_in_export, media)
            VALUES ($id, $from, $to, $state, $pickedCount, $pickedAt, $lastActivityAt, $targets,
                    $earliest, $latest, $toRemove, $keptByUser, $staged, $removed, $freed, $toRemoveBytes, $takeoutPaths, $cameras, $lastDayInExport, $media)
            ON CONFLICT(id) DO UPDATE SET
                from_day = excluded.from_day, to_day = excluded.to_day, state = excluded.state,
                picked_count = excluded.picked_count, picked_at = excluded.picked_at,
                last_activity_at = excluded.last_activity_at, targets = excluded.targets,
                earliest_picked_day = excluded.earliest_picked_day, latest_picked_day = excluded.latest_picked_day,
                to_remove_count = excluded.to_remove_count, kept_by_user_count = excluded.kept_by_user_count,
                staged_count = excluded.staged_count, removed_count = excluded.removed_count,
                freed_bytes = excluded.freed_bytes, to_remove_bytes = excluded.to_remove_bytes,
                takeout_paths = excluded.takeout_paths, cameras = excluded.cameras, last_day_in_export = excluded.last_day_in_export,
                media = excluded.media
            """;
        command.Parameters.AddWithValue("$id", cleanup.Id.ToString());
        command.Parameters.AddWithValue("$from", FormatDay(cleanup.From));
        command.Parameters.AddWithValue("$to", FormatDay(cleanup.To));
        command.Parameters.AddWithValue("$state", cleanup.State.ToString());
        command.Parameters.AddWithValue("$pickedCount", cleanup.PickedCount);
        command.Parameters.AddWithValue("$pickedAt", cleanup.PickedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$lastActivityAt", cleanup.LastActivityAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$targets",
            cleanup.Targets is null ? DBNull.Value : JsonSerializer.Serialize(cleanup.Targets, JsonOptions));
        command.Parameters.AddWithValue("$earliest", cleanup.EarliestPickedDay is { } earliest ? FormatDay(earliest) : DBNull.Value);
        command.Parameters.AddWithValue("$latest", cleanup.LatestPickedDay is { } latest ? FormatDay(latest) : DBNull.Value);
        command.Parameters.AddWithValue("$lastDayInExport", cleanup.LastDayInExport is { } lastDay ? FormatDay(lastDay) : DBNull.Value);
        command.Parameters.AddWithValue("$toRemove", cleanup.ToRemoveCount is { } toRemove ? toRemove : DBNull.Value);
        command.Parameters.AddWithValue("$toRemoveBytes", cleanup.ToRemoveBytes is { } toRemoveBytes ? toRemoveBytes : DBNull.Value);
        command.Parameters.AddWithValue("$takeoutPaths",
            cleanup.TakeoutPaths is null ? DBNull.Value : JsonSerializer.Serialize(cleanup.TakeoutPaths, JsonOptions));
        command.Parameters.AddWithValue("$cameras", cleanup.Cameras.ToString());
        command.Parameters.AddWithValue("$media", cleanup.Media.ToString());
        command.Parameters.AddWithValue("$keptByUser", cleanup.KeptByUserCount);
        command.Parameters.AddWithValue("$staged", cleanup.StagedCount);
        command.Parameters.AddWithValue("$removed", cleanup.RemovedCount);
        command.Parameters.AddWithValue("$freed", cleanup.FreedBytes);
        command.ExecuteNonQuery();
    }

    private static void SetOrRemoveSetting(SqliteTransaction transaction, string key, string? value)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = value is null
            ? "DELETE FROM settings WHERE key = $key"
            : "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
        command.Parameters.AddWithValue("$key", key);
        if (value is not null)
            command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private string? ScalarOrNull(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        return ScalarOrNull(connection, sql, parameters);
    }

    private static string? ScalarOrNull(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command.ExecuteScalar() is { } result and not DBNull
            ? Convert.ToString(result, CultureInfo.InvariantCulture)
            : null;
    }

    private static string FormatDay(DateOnly day) => day.ToString(DayFormat, CultureInfo.InvariantCulture);

    private static DateOnly ParseDay(string day) => DateOnly.ParseExact(day, DayFormat, CultureInfo.InvariantCulture);
}
