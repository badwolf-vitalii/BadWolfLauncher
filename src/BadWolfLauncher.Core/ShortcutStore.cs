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
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS shortcut_groups (
                id TEXT PRIMARY KEY NOT NULL,
                kind INTEGER NOT NULL,
                name TEXT NOT NULL,
                expanded INTEGER NOT NULL,
                UNIQUE (id, kind)
            );
            CREATE TABLE IF NOT EXISTS shortcuts (
                id TEXT PRIMARY KEY NOT NULL,
                kind INTEGER NOT NULL,
                name TEXT NOT NULL,
                description TEXT NOT NULL,
                target TEXT NOT NULL,
                group_id TEXT NULL,
                FOREIGN KEY (group_id, kind) REFERENCES shortcut_groups (id, kind)
            );
            """;
        command.ExecuteNonQuery();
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
            command.CommandText = "SELECT id, kind, name, expanded FROM shortcut_groups";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                groups.Add(new(Guid.Parse(reader.GetString(0)), (ShortcutKind)reader.GetInt32(1),
                    reader.GetString(2), reader.GetBoolean(3)));
        }
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id, kind, name, description, target, group_id FROM shortcuts";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                shortcuts.Add(new(Guid.Parse(reader.GetString(0)), (ShortcutKind)reader.GetInt32(1),
                    reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    reader.IsDBNull(5) ? null : Guid.Parse(reader.GetString(5))));
        }
        transaction.Commit();
        var state = new LauncherState(groups, shortcuts);
        state.Validate();
        return state;
    }

    // The launcher is a single-instance application. A transaction makes each
    // snapshot update atomic, including moving entries out of a deleted group.
    public void Save(LauncherState state)
    {
        state.Validate();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "DELETE FROM shortcuts; DELETE FROM shortcut_groups;");
        foreach (var group in state.Groups)
            Execute(connection, transaction,
                "INSERT INTO shortcut_groups (id,kind,name,expanded) VALUES ($id,$kind,$name,$expanded)",
                ("$id", group.Id.ToString()), ("$kind", (int)group.Kind),
                ("$name", group.Name), ("$expanded", group.IsExpanded ? 1 : 0));
        foreach (var entry in state.Shortcuts)
            Execute(connection, transaction,
                "INSERT INTO shortcuts (id,kind,name,description,target,group_id) VALUES ($id,$kind,$name,$description,$target,$group)",
                ("$id", entry.Id.ToString()), ("$kind", (int)entry.Kind), ("$name", entry.Name),
                ("$description", entry.Description), ("$target", entry.Target), ("$group", entry.GroupId?.ToString()));
        transaction.Commit();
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
