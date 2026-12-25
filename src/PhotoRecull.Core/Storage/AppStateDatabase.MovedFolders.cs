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

    // Every path in the library follows its folder, so photos kept in a cleanup stay kept.
    public void MovePaths(MovedFolders moved)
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
        transaction.Commit();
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
