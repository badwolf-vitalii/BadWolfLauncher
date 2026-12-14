using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace BadWolfLauncher.Core;

public sealed class ShortcutStore
{
    private readonly string _connectionString;

    public ShortcutStore(string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false
        }.ToString();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var versionCommand = connection.CreateCommand())
        {
            versionCommand.Transaction = transaction;
            versionCommand.CommandText = "PRAGMA user_version";
            var version = Convert.ToInt32(versionCommand.ExecuteScalar());
            if (version > 6) throw new InvalidOperationException("This database requires a newer version of BadWolfLauncher.");
            if (version == 0)
            {
                // Both a new database and the original flat schema are migrated
                // in one transaction. Existing IDs and shortcut data are retained.
                Execute(connection, transaction, """
                    CREATE TABLE IF NOT EXISTS shortcut_groups (
                        id TEXT PRIMARY KEY NOT NULL, kind INTEGER NOT NULL,
                        name TEXT NOT NULL, expanded INTEGER NOT NULL, UNIQUE (id, kind)
                    );
                    CREATE TABLE IF NOT EXISTS shortcuts (
                        id TEXT PRIMARY KEY NOT NULL, kind INTEGER NOT NULL,
                        name TEXT NOT NULL, description TEXT NOT NULL, target TEXT NOT NULL,
                        group_id TEXT NULL,
                        FOREIGN KEY (group_id, kind) REFERENCES shortcut_groups (id, kind)
                    );
                    ALTER TABLE shortcut_groups ADD COLUMN parent_id TEXT NULL REFERENCES shortcut_groups(id);
                    ALTER TABLE shortcut_groups ADD COLUMN sort_order INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE shortcuts ADD COLUMN sort_order INTEGER NOT NULL DEFAULT 0;
                    """);
                // Preserve the original initial display: ungrouped shortcuts
                // first, then groups; items were sorted alphabetically.
                Execute(connection, transaction, """
                    WITH nodes AS (
                        SELECT id,kind,group_id AS parent_id,name,0 AS item_type FROM shortcuts
                        UNION ALL
                        SELECT id,kind,parent_id,name,1 AS item_type FROM shortcut_groups
                    ), ranked AS (
                        SELECT id,item_type,ROW_NUMBER() OVER (
                            PARTITION BY kind,parent_id ORDER BY item_type,name COLLATE NOCASE,id
                        ) - 1 AS position FROM nodes
                    )
                    UPDATE shortcuts SET sort_order = (
                        SELECT position FROM ranked WHERE ranked.id = shortcuts.id AND item_type = 0
                    );
                    """);
                // Root groups follow root shortcuts; nested groups do not exist yet.
                Execute(connection, transaction, """
                    WITH ranked AS (
                        SELECT id, kind, ROW_NUMBER() OVER (PARTITION BY kind ORDER BY name COLLATE NOCASE,id) - 1 AS position
                        FROM shortcut_groups
                    )
                    UPDATE shortcut_groups SET sort_order = (
                        SELECT position + (SELECT COUNT(*) FROM shortcuts s WHERE s.kind = ranked.kind AND s.group_id IS NULL)
                        FROM ranked WHERE ranked.id = shortcut_groups.id
                    );
                    PRAGMA user_version = 1;
                    """);
            }
            if (version < 2)
            {
                // A null preference keeps the historic Explorer/Default behavior.
                // Existing records, hierarchy, ordering and descriptions are unchanged.
                Execute(connection, transaction, """
                    ALTER TABLE shortcuts ADD COLUMN preferred_mode INTEGER NULL;
                    PRAGMA user_version = 2;
                    """);
            }
            if (version < 3)
            {
                Execute(connection, transaction, """
                    ALTER TABLE shortcuts ADD COLUMN launch_arguments TEXT NULL;
                    PRAGMA user_version = 3;
                    """);
            }
            if (version < 4)
            {
                Execute(connection, transaction, """
                    ALTER TABLE shortcuts ADD COLUMN last_launch_utc_ticks INTEGER NULL;
                    PRAGMA user_version = 4;
                    """);
            }
            if (version < 5)
            {
                // Older shortcuts have no tags. All other fields and IDs stay intact.
                Execute(connection, transaction, """
                    ALTER TABLE shortcuts ADD COLUMN tags TEXT NULL;
                    PRAGMA user_version = 5;
                    """);
            }
            if (version < 6)
            {
                Execute(connection, transaction, """
                    ALTER TABLE shortcuts ADD COLUMN protected_notes TEXT NULL;
                    PRAGMA user_version = 6;
                    """);
            }
        }
        transaction.Commit();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    public LauncherState Load()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var groups = new List<ShortcutGroup>();
        var shortcuts = new List<Shortcut>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id,kind,name,expanded,parent_id,sort_order FROM shortcut_groups";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                groups.Add(new(Guid.Parse(reader.GetString(0)), (ShortcutKind)reader.GetInt32(1),
                    reader.GetString(2), reader.GetBoolean(3), reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
                    reader.GetInt32(5)));
        }
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id,kind,name,description,target,group_id,sort_order,preferred_mode,launch_arguments,last_launch_utc_ticks,tags,protected_notes FROM shortcuts";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                shortcuts.Add(new(Guid.Parse(reader.GetString(0)), (ShortcutKind)reader.GetInt32(1),
                    reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    reader.IsDBNull(5) ? null : Guid.Parse(reader.GetString(5)), reader.GetInt32(6),
                    reader.IsDBNull(7) ? null : (LaunchMode)reader.GetInt32(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetInt64(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11)));
        }
        transaction.Commit();
        var state = new LauncherState(groups, shortcuts);
        state.Validate();
        return state;
    }

    public void Save(LauncherState state)
    {
        state.Validate();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        // Parent references can point to groups inserted later in the same
        // snapshot. SQLite still validates all foreign keys at commit.
        Execute(connection, transaction, "PRAGMA defer_foreign_keys = ON; DELETE FROM shortcuts; DELETE FROM shortcut_groups;");
        foreach (var group in state.Groups)
            Execute(connection, transaction,
                "INSERT INTO shortcut_groups (id,kind,name,expanded,parent_id,sort_order) VALUES ($id,$kind,$name,$expanded,$parent,$order)",
                ("$id", group.Id.ToString()), ("$kind", (int)group.Kind),
                ("$name", group.Name), ("$expanded", group.IsExpanded ? 1 : 0),
                ("$parent", group.ParentId?.ToString()), ("$order", group.SortOrder));
        foreach (var entry in state.Shortcuts)
            Execute(connection, transaction,
                "INSERT INTO shortcuts (id,kind,name,description,target,group_id,sort_order,preferred_mode,launch_arguments,last_launch_utc_ticks,tags,protected_notes) VALUES ($id,$kind,$name,$description,$target,$group,$order,$mode,$arguments,$lastLaunch,$tags,$notes)",
                ("$id", entry.Id.ToString()), ("$kind", (int)entry.Kind), ("$name", entry.Name),
                ("$description", entry.Description), ("$target", entry.Target), ("$group", entry.GroupId?.ToString()),
                ("$order", entry.SortOrder),
                ("$mode", entry.PreferredMode is LaunchMode mode ? (int?)mode : null),
                ("$arguments", entry.LaunchArguments), ("$lastLaunch", entry.LastLaunchUtcTicks), ("$tags", entry.Tags), ("$notes", entry.ProtectedNotes));
        transaction.Commit();
    }

    public void RecordLaunch(Guid id, long utcTicks)
    {
        if (utcTicks <= 0 || utcTicks > DateTime.MaxValue.Ticks)
            throw new ArgumentOutOfRangeException(nameof(utcTicks));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE shortcuts SET last_launch_utc_ticks = $ticks WHERE id = $id";
        command.Parameters.AddWithValue("$ticks", utcTicks);
        command.Parameters.AddWithValue("$id", id.ToString());
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The launched shortcut no longer exists.");
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
