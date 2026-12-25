using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.Core.Storage;

public sealed partial class AppStateDatabase
{
    private static readonly (string Table, string Column)[] PathColumns =
    [
        ("cleanup_covers", "file_path"),
        ("runs", "target_folder"),
        ("runs", "destination"),
        ("run_files", "path"),
        ("run_files", "destination"),
        ("run_files", "video_path"),
        ("run_files", "video_destination"),
    ];

    // The FolderChoice the paths were last moved for: says whether one cut off got that far.
    internal const string LastFolderChoiceSetting = "LastFolderChoice";

    public bool WasMovedFor(FolderChoice choice) =>
        ScalarOrNull("SELECT value FROM settings WHERE key = $key", ("$key", LastFolderChoiceSetting)) == choice.Id.ToString();

    // Every path in the library follows its folder, so photos kept in a cleanup stay kept.
    public void MovePaths(MovedFolders moved, Guid? folderChoiceId = null)
    {
        if (moved.IsEmpty)
            return;
        using var connection = Open();
        connection.CreateFunction("path_now", (string? path) => path is null ? null : moved.PathNow(path), isDeterministic: true);
        connection.CreateFunction("path_key", (string path) => path.ToUpperInvariant(), isDeterministic: true);
        connection.CreateFunction("targets_now", (string? targets) => targets is null ? null : TargetsNow(targets, moved), isDeterministic: true);
        connection.CreateFunction("paths_now", (string? paths) => paths is null ? null
            : JsonSerializer.Serialize(JsonSerializer.Deserialize<List<string>>(paths, JsonOptions)!.Select(moved.PathNow), JsonOptions), isDeterministic: true);

        using var transaction = connection.BeginTransaction();
        foreach (var (table, column) in PathColumns)
            Update(transaction, $"UPDATE {table} SET {column} = path_now({column}) WHERE {column} IS NOT NULL");
        UpdateKeys(transaction, "review_folder_files", "path = path_now(path)");
        UpdateKeys(transaction, "kept_photos", "file_path = path_now(file_path), path_key = path_key(path_now(file_path))");
        Update(transaction, "UPDATE cleanups SET targets = targets_now(targets), takeout_paths = paths_now(takeout_paths)");
        Update(transaction, "UPDATE settings SET value = targets_now(value) WHERE key = 'Targets'");
        Update(transaction, "UPDATE settings SET value = path_now(value) WHERE key = 'TakeoutFolder'");
        if (folderChoiceId is { } id)
            SetOrRemoveSetting(transaction, LastFolderChoiceSetting, id.ToString());
        transaction.Commit();
    }

    public HashSet<string> LoadEveryPath()
    {
        using var connection = Open();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, column) in PathColumns.Concat([("review_folder_files", "path"), ("kept_photos", "file_path")]))
            paths.UnionWith(Read($"SELECT DISTINCT {column} FROM {table} WHERE {column} IS NOT NULL"));
        paths.UnionWith(Read("SELECT value FROM settings WHERE key = 'TakeoutFolder' AND value IS NOT NULL"));
        foreach (var targets in Read("SELECT targets FROM cleanups WHERE targets IS NOT NULL UNION SELECT value FROM settings WHERE key = 'Targets'"))
            paths.UnionWith(JsonSerializer.Deserialize<List<TargetSettings>>(targets, JsonOptions)!.Select(t => t.FolderPath));
        foreach (var takeouts in Read("SELECT DISTINCT takeout_paths FROM cleanups WHERE takeout_paths IS NOT NULL"))
            paths.UnionWith(JsonSerializer.Deserialize<List<string>>(takeouts, JsonOptions)!);
        return paths;

        List<string> Read(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var texts = new List<string>();
            while (reader.Read())
                texts.Add(reader.GetString(0));
            return texts;
        }
    }

    // All at once: two folders that trade places would otherwise take each other's rows,
    // one updated before the other.
    private static void UpdateKeys(SqliteTransaction transaction, string table, string changes) =>
        Update(transaction, $"""
            CREATE TEMP TABLE moving AS SELECT * FROM {table};
            UPDATE moving SET {changes};
            DELETE FROM {table};
            INSERT OR REPLACE INTO {table} SELECT * FROM moving;
            DROP TABLE moving;
            """);

    private static string TargetsNow(string targets, MovedFolders moved) =>
        JsonSerializer.Serialize(
            JsonSerializer.Deserialize<List<TargetSettings>>(targets, JsonOptions)!.Select(t => t with { FolderPath = moved.PathNow(t.FolderPath) }),
            JsonOptions);

    private static void Update(SqliteTransaction transaction, string sql)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
