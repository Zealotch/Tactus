using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed partial class TactusDb
{
    public IReadOnlyList<TierListRecord> GetAllTierLists()
    {
        var list = new List<TierListRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, CreatedAtUtc, UpdatedAtUtc, TiersMetadataJson
            FROM TierLists
            ORDER BY Id ASC;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadTierListRecord(reader));

        return list;
    }

    public TierListDetail? GetTierListDetail(long tierListId)
    {
        using var conn = OpenConnection();
        TierListRecord? listRecord = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT Id, Name, CreatedAtUtc, UpdatedAtUtc, TiersMetadataJson
                FROM TierLists
                WHERE Id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", tierListId);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                listRecord = ReadTierListRecord(reader);
        }

        if (listRecord is null)
            return null;

        var entries = new List<TierListEntryRecord>();
        using (var entriesCmd = conn.CreateCommand())
        {
            entriesCmd.CommandText = """
                SELECT Id, TierListId, GameId, TierKey, SortOrder
                FROM TierListEntries
                WHERE TierListId = @tierListId
                ORDER BY TierKey ASC, SortOrder ASC, Id ASC;
                """;
            entriesCmd.Parameters.AddWithValue("@tierListId", tierListId);
            using var reader = entriesCmd.ExecuteReader();
            while (reader.Read())
            {
                entries.Add(new TierListEntryRecord
                {
                    Id = reader.GetInt64(0),
                    TierListId = reader.GetInt64(1),
                    GameId = reader.GetInt64(2),
                    TierKey = reader.GetString(3),
                    SortOrder = reader.GetInt32(4)
                });
            }
        }

        return new TierListDetail
        {
            List = listRecord,
            Entries = entries
        };
    }

    public TierListRecord CreateTierList(
        string name,
        IReadOnlyList<TierDefinition>? tiers = null,
        DateTimeOffset? utcNow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmedName = name.Trim();
        if (trimmedName.Length > 80)
            trimmedName = trimmedName[..80];

        var normalizedTiers = TierListDefaults.NormalizeTiers(tiers);
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var json = JsonSerializer.Serialize(normalizedTiers.ToList(), TactusJsonContext.Default.ListTierDefinition);

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO TierLists (Name, CreatedAtUtc, UpdatedAtUtc, TiersMetadataJson)
            VALUES (@name, @createdAtUtc, @updatedAtUtc, @tiersMetadataJson);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("@name", trimmedName);
        cmd.Parameters.AddWithValue("@createdAtUtc", FormatUtc(nowUtc));
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatUtc(nowUtc));
        cmd.Parameters.AddWithValue("@tiersMetadataJson", json);

        var id = Convert.ToInt64(cmd.ExecuteScalar());
        return new TierListRecord
        {
            Id = id,
            Name = trimmedName,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            Tiers = normalizedTiers
        };
    }

    public bool RenameTierList(long tierListId, string newName, DateTimeOffset? utcNow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        var trimmedName = newName.Trim();
        if (trimmedName.Length > 80)
            trimmedName = trimmedName[..80];

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE TierLists
            SET Name = @name,
                UpdatedAtUtc = @updatedAtUtc
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", tierListId);
        cmd.Parameters.AddWithValue("@name", trimmedName);
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatUtc(nowUtc));
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool UpdateTierListMetadata(
        long tierListId,
        IReadOnlyList<TierDefinition> tiers,
        DateTimeOffset? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        var normalizedTiers = TierListDefaults.NormalizeTiers(tiers);
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var json = JsonSerializer.Serialize(normalizedTiers.ToList(), TactusJsonContext.Default.ListTierDefinition);

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE TierLists
            SET TiersMetadataJson = @tiersMetadataJson,
                UpdatedAtUtc = @updatedAtUtc
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", tierListId);
        cmd.Parameters.AddWithValue("@tiersMetadataJson", json);
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatUtc(nowUtc));
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool DeleteTierList(long tierListId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM TierLists WHERE Id = @id;";
        cmd.Parameters.AddWithValue("@id", tierListId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public void SaveTierListEntries(
        long tierListId,
        IReadOnlyList<(long GameId, string TierKey, int SortOrder)> entries,
        DateTimeOffset? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        using (var delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM TierListEntries WHERE TierListId = @tierListId;";
            delCmd.Parameters.AddWithValue("@tierListId", tierListId);
            delCmd.ExecuteNonQuery();
        }

        if (entries.Count > 0)
        {
            using var insCmd = conn.CreateCommand();
            insCmd.Transaction = tx;
            insCmd.CommandText = """
                INSERT INTO TierListEntries (TierListId, GameId, TierKey, SortOrder)
                VALUES (@tierListId, @gameId, @tierKey, @sortOrder);
                """;
            var pListId = insCmd.Parameters.Add("@tierListId", SqliteType.Integer);
            var pGameId = insCmd.Parameters.Add("@gameId", SqliteType.Integer);
            var pTierKey = insCmd.Parameters.Add("@tierKey", SqliteType.Text);
            var pSortOrder = insCmd.Parameters.Add("@sortOrder", SqliteType.Integer);
            pListId.Value = tierListId;

            var seenGames = new HashSet<long>();
            foreach (var (gameId, tierKey, sortOrder) in entries)
            {
                if (string.IsNullOrWhiteSpace(tierKey) || !seenGames.Add(gameId))
                    continue;

                pGameId.Value = gameId;
                pTierKey.Value = tierKey.Trim().ToUpperInvariant();
                pSortOrder.Value = Math.Max(0, sortOrder);
                insCmd.ExecuteNonQuery();
            }
        }

        using (var touchCmd = conn.CreateCommand())
        {
            touchCmd.Transaction = tx;
            touchCmd.CommandText = "UPDATE TierLists SET UpdatedAtUtc = @updatedAtUtc WHERE Id = @id;";
            touchCmd.Parameters.AddWithValue("@id", tierListId);
            touchCmd.Parameters.AddWithValue("@updatedAtUtc", FormatUtc(nowUtc));
            touchCmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static TierListRecord ReadTierListRecord(SqliteDataReader reader)
    {
        var tiersJson = reader.IsDBNull(4) ? null : reader.GetString(4);
        IReadOnlyList<TierDefinition> tiers;
        if (string.IsNullOrWhiteSpace(tiersJson))
        {
            tiers = TierListDefaults.CreateDefaultTiers();
        }
        else
        {
            try
            {
                var parsed = JsonSerializer.Deserialize(tiersJson, TactusJsonContext.Default.ListTierDefinition);
                tiers = TierListDefaults.NormalizeTiers(parsed);
            }
            catch (JsonException)
            {
                tiers = TierListDefaults.CreateDefaultTiers();
            }
        }

        return new TierListRecord
        {
            Id = reader.GetInt64(0),
            Name = reader.GetString(1),
            CreatedAtUtc = ParseUtc(reader.GetString(2)),
            UpdatedAtUtc = ParseUtc(reader.GetString(3)),
            Tiers = tiers
        };
    }
}
