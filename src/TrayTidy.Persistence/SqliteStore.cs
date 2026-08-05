using System.Text.Json;
using Microsoft.Data.Sqlite;
using TrayTidy.Core;

namespace TrayTidy.Persistence;

public sealed class SqliteStore : IAppRuleRepository, IAppDecisionHistoryRepository, ICleanupHistoryRepository,
    IManualGroupRepository, ISettingsRepository, IAiInsightCacheRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SqliteDatabase _database;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public SqliteStore(SqliteDatabase database) => _database = database;

    public async Task<IReadOnlyDictionary<string, AppRule>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT AppKey, DisplayNameOverride, Category, Policy, AllowForceKill, SnoozeUntilUtc, ManualGroupId, UpdatedAtUtc FROM AppRules;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var item = ReadRule(reader);
            result[item.AppKey] = item;
        }
        return result;
    }

    async Task<AppRule?> IAppRuleRepository.GetAsync(string appKey, CancellationToken cancellationToken)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT AppKey, DisplayNameOverride, Category, Policy, AllowForceKill, SnoozeUntilUtc, ManualGroupId, UpdatedAtUtc FROM AppRules WHERE AppKey=$key;";
        command.Parameters.AddWithValue("$key", appKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRule(reader) : null;
    }

    public Task UpsertAsync(AppRule rule, CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO AppRules(AppKey, DisplayNameOverride, Category, Policy, AllowForceKill, SnoozeUntilUtc, ManualGroupId, UpdatedAtUtc)
            VALUES($key,$name,$category,$policy,$force,$snooze,$manual,$updated)
            ON CONFLICT(AppKey) DO UPDATE SET DisplayNameOverride=excluded.DisplayNameOverride, Category=excluded.Category,
              Policy=excluded.Policy, AllowForceKill=excluded.AllowForceKill, SnoozeUntilUtc=excluded.SnoozeUntilUtc,
              ManualGroupId=excluded.ManualGroupId, UpdatedAtUtc=excluded.UpdatedAtUtc;
            """;
        Add(command, "$key", rule.AppKey); Add(command, "$name", rule.DisplayNameOverride);
        Add(command, "$category", (int)rule.Category); Add(command, "$policy", (int)rule.Policy);
        Add(command, "$force", rule.AllowForceKill ? 1 : 0); Add(command, "$snooze", Format(rule.SnoozeUntilUtc));
        Add(command, "$manual", rule.ManualGroupId); Add(command, "$updated", rule.UpdatedAtUtc.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    public Task DeleteAsync(string appKey, CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM AppRules WHERE AppKey=$key;";
        command.Parameters.AddWithValue("$key", appKey);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    async Task<IReadOnlyDictionary<string, AppDecisionHistory>> IAppDecisionHistoryRepository.GetAllAsync(CancellationToken cancellationToken)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT AppKey, CloseCount, KeepCount, IgnoredCount, LastClosedAtUtc, LastKeptAtUtc, LastDecisionAtUtc FROM AppDecisionHistory;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, AppDecisionHistory>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var item = new AppDecisionHistory
            {
                AppKey = reader.GetString(0),
                CloseCount = reader.GetInt32(1),
                KeepCount = reader.GetInt32(2),
                IgnoredCount = reader.GetInt32(3),
                LastClosedAtUtc = ParseNullable(reader, 4),
                LastKeptAtUtc = ParseNullable(reader, 5),
                LastDecisionAtUtc = ParseNullable(reader, 6)
            };
            result[item.AppKey] = item;
        }
        return result;
    }

    public Task RecordAsync(string appKey, UserDecision decision, DateTimeOffset atUtc, CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        var close = decision == UserDecision.Close ? 1 : 0;
        var keep = decision == UserDecision.Keep ? 1 : 0;
        var ignore = decision == UserDecision.Ignore ? 1 : 0;
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO AppDecisionHistory(AppKey,CloseCount,KeepCount,IgnoredCount,LastClosedAtUtc,LastKeptAtUtc,LastDecisionAtUtc)
            VALUES($key,$close,$keep,$ignore,$lastClose,$lastKeep,$at)
            ON CONFLICT(AppKey) DO UPDATE SET
              CloseCount=CloseCount+$close, KeepCount=KeepCount+$keep, IgnoredCount=IgnoredCount+$ignore,
              LastClosedAtUtc=CASE WHEN $close=1 THEN $at ELSE LastClosedAtUtc END,
              LastKeptAtUtc=CASE WHEN $keep=1 THEN $at ELSE LastKeptAtUtc END,
              LastDecisionAtUtc=$at;
            """;
        Add(command, "$key", appKey); Add(command, "$close", close); Add(command, "$keep", keep); Add(command, "$ignore", ignore);
        Add(command, "$lastClose", close == 1 ? atUtc.ToString("O") : null);
        Add(command, "$lastKeep", keep == 1 ? atUtc.ToString("O") : null); Add(command, "$at", atUtc.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    async Task IAppDecisionHistoryRepository.ClearAsync(string appKey, CancellationToken cancellationToken) =>
        await WriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM AppDecisionHistory WHERE AppKey=$key;";
            command.Parameters.AddWithValue("$key", appKey);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

    public Task AddAsync(CleanupHistoryEntry entry, CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO CleanupHistory(SessionId,StartedAtUtc,CompletedAtUtc,AppKey,DisplayName,Action,ResultCode,BeforeWorkingSetBytes,ErrorSummary)
            VALUES($session,$started,$completed,$key,$name,$action,$result,$memory,$error);
            """;
        Add(command, "$session", entry.SessionId); Add(command, "$started", entry.StartedAtUtc.ToString("O"));
        Add(command, "$completed", Format(entry.CompletedAtUtc)); Add(command, "$key", entry.AppKey); Add(command, "$name", entry.DisplayName);
        Add(command, "$action", (int)entry.Action); Add(command, "$result", (int)entry.ResultCode);
        Add(command, "$memory", entry.BeforeWorkingSetBytes); Add(command, "$error", entry.ErrorSummary);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    public async Task<IReadOnlyList<CleanupHistoryEntry>> GetRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id,SessionId,StartedAtUtc,CompletedAtUtc,AppKey,DisplayName,Action,ResultCode,BeforeWorkingSetBytes,ErrorSummary FROM CleanupHistory ORDER BY StartedAtUtc DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<CleanupHistoryEntry>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new CleanupHistoryEntry(reader.GetInt64(0), reader.GetString(1), Parse(reader.GetString(2)),
                ParseNullable(reader, 3), reader.GetString(4), reader.GetString(5), (CleanupAction)reader.GetInt32(6),
                (TerminationResultCode)reader.GetInt32(7), reader.GetInt64(8), reader.IsDBNull(9) ? null : reader.GetString(9)));
        return result;
    }

    public Task DeleteOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM CleanupHistory WHERE StartedAtUtc < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", cutoffUtc.ToString("O")); await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    async Task ICleanupHistoryRepository.ClearAsync(CancellationToken cancellationToken) => await WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM CleanupHistory;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken).ConfigureAwait(false);

    async Task<IReadOnlyList<ManualGroupEntry>> IManualGroupRepository.GetAllAsync(CancellationToken cancellationToken)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = _database.CreateConnection(); await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(); command.CommandText = "SELECT ManualGroupId,AppKey,ExecutableIdentity,CreatedAtUtc FROM ManualGroups;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false); var result = new List<ManualGroupEntry>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), Parse(reader.GetString(3))));
        return result;
    }

    public Task ReplaceAsync(string manualGroupId, IReadOnlyCollection<ManualGroupEntry> entries, CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var delete = connection.CreateCommand()) { delete.Transaction = (SqliteTransaction)transaction; delete.CommandText = "DELETE FROM ManualGroups WHERE ManualGroupId=$id;"; delete.Parameters.AddWithValue("$id", manualGroupId); await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false); }
        foreach (var entry in entries)
        {
            await using var insert = connection.CreateCommand(); insert.Transaction = (SqliteTransaction)transaction;
            insert.CommandText = "INSERT INTO ManualGroups(ManualGroupId,AppKey,ExecutableIdentity,CreatedAtUtc) VALUES($id,$key,$exe,$at);";
            Add(insert, "$id", manualGroupId); Add(insert, "$key", entry.AppKey); Add(insert, "$exe", entry.ExecutableIdentity); Add(insert, "$at", entry.CreatedAtUtc.ToString("O"));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    async Task IManualGroupRepository.ClearAsync(CancellationToken cancellationToken) => await WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM ManualGroups;"; await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken).ConfigureAwait(false);

    async Task<AppSettings> ISettingsRepository.GetAsync(CancellationToken cancellationToken)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = _database.CreateConnection(); await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(); command.CommandText = "SELECT Json FROM Settings WHERE Id=1;";
        var json = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        if (string.IsNullOrWhiteSpace(json)) return AppSettings.Default;
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? AppSettings.Default;
            return settings with { AiAdvisor = settings.AiAdvisor?.Normalize() ?? AiAdvisorSettings.Default };
        }
        catch (JsonException) { return AppSettings.Default; }
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand(); command.CommandText = """
            INSERT INTO Settings(Id,Json,UpdatedAtUtc) VALUES(1,$json,$at)
            ON CONFLICT(Id) DO UPDATE SET Json=excluded.Json, UpdatedAtUtc=excluded.UpdatedAtUtc;
            """;
        var normalized = settings with { AiAdvisor = settings.AiAdvisor?.Normalize() ?? AiAdvisorSettings.Default };
        Add(command, "$json", JsonSerializer.Serialize(normalized, JsonOptions)); Add(command, "$at", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    public async Task<AiInsightCacheEntry?> GetAsync(
        string cacheKey,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT AppKey,ProviderFingerprint,InsightJson,CreatedAtUtc,ExpiresAtUtc FROM AiInsightCache WHERE CacheKey=$key;";
        command.Parameters.AddWithValue("$key", cacheKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        var expiresAt = Parse(reader.GetString(4));
        if (expiresAt <= nowUtc) return null;
        try
        {
            var insight = JsonSerializer.Deserialize<AiApplicationInsight>(reader.GetString(2), JsonOptions);
            if (!IsValidCachedInsight(insight)) return null;
            return new AiInsightCacheEntry(cacheKey, reader.GetString(0), reader.GetString(1), insight!,
                Parse(reader.GetString(3)), expiresAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task UpsertAsync(AiInsightCacheEntry entry, CancellationToken cancellationToken = default) =>
        WriteAsync(async connection =>
        {
            if (!IsValidCachedInsight(entry.Insight))
                throw new ArgumentException("AI insight failed local validation.", nameof(entry));
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO AiInsightCache(CacheKey,AppKey,ProviderFingerprint,InsightJson,CreatedAtUtc,ExpiresAtUtc)
                VALUES($key,$appKey,$provider,$json,$created,$expires)
                ON CONFLICT(CacheKey) DO UPDATE SET AppKey=excluded.AppKey,
                  ProviderFingerprint=excluded.ProviderFingerprint, InsightJson=excluded.InsightJson,
                  CreatedAtUtc=excluded.CreatedAtUtc, ExpiresAtUtc=excluded.ExpiresAtUtc;
                """;
            Add(command, "$key", entry.CacheKey);
            Add(command, "$appKey", entry.AppKey);
            Add(command, "$provider", entry.ProviderFingerprint);
            Add(command, "$json", JsonSerializer.Serialize(entry.Insight, JsonOptions));
            Add(command, "$created", entry.CreatedAtUtc.ToString("O"));
            Add(command, "$expires", entry.ExpiresAtUtc.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task DeleteExpiredAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        WriteAsync(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM AiInsightCache WHERE ExpiresAtUtc <= $now;";
            command.Parameters.AddWithValue("$now", nowUtc.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task ClearAsync(CancellationToken cancellationToken = default) => WriteAsync(async connection =>
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM AiInsightCache;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    private async Task WriteAsync(Func<SqliteConnection, Task> action, CancellationToken cancellationToken)
    {
        await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await action(connection).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    private static AppRule ReadRule(SqliteDataReader reader) => new()
    {
        AppKey = reader.GetString(0),
        DisplayNameOverride = reader.IsDBNull(1) ? null : reader.GetString(1),
        Category = (AppCategory)reader.GetInt32(2),
        Policy = (AppCleanupPolicy)reader.GetInt32(3),
        AllowForceKill = reader.GetInt32(4) != 0,
        SnoozeUntilUtc = ParseNullable(reader, 5),
        ManualGroupId = reader.IsDBNull(6) ? null : reader.GetString(6),
        UpdatedAtUtc = Parse(reader.GetString(7))
    };

    private static void Add(SqliteCommand command, string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    private static bool IsValidCachedInsight(AiApplicationInsight? insight) => insight is not null &&
        !string.IsNullOrWhiteSpace(insight.AppKey) && insight.AppKey.Length <= 1024 &&
        !string.IsNullOrWhiteSpace(insight.IdentifiedName) && insight.IdentifiedName.Length <= 120 &&
        !string.IsNullOrWhiteSpace(insight.Description) && insight.Description.Length <= 360 &&
        !string.IsNullOrWhiteSpace(insight.AdviceText) && insight.AdviceText.Length <= 280 &&
        Enum.IsDefined(insight.Advice) && Enum.IsDefined(insight.Confidence) &&
        insight.Cautions.Count <= 2 && insight.Cautions.All(value => value.Length <= 160) &&
        !string.IsNullOrWhiteSpace(insight.ProviderFingerprint) && insight.ProviderFingerprint.Length <= 128;
    private static string? Format(DateTimeOffset? value) => value?.ToString("O");
    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, null, System.Globalization.DateTimeStyles.RoundtripKind);
    private static DateTimeOffset? ParseNullable(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : Parse(reader.GetString(ordinal));
}
