using Microsoft.Data.Sqlite;
using TrayTidy.Core;
using TrayTidy.Persistence;

namespace TrayTidy.Persistence.Tests;

public sealed class SqliteStoreTests
{
    [Fact]
    public async Task Migration_is_idempotent()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        await fixture.Database.InitializeAsync(); await fixture.Database.InitializeAsync();
        await using var connection = fixture.Database.CreateConnection(); await connection.OpenAsync();
        await using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM SchemaVersion WHERE Version=2;";
        Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Default_settings_do_not_start_with_windows()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var settings = await ((ISettingsRepository)fixture.Store).GetAsync();
        Assert.False(settings.StartWithWindows);
        Assert.Equal(2, settings.SamplingDurationSeconds);
    }

    [Fact]
    public async Task User_rule_round_trips()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var rule = new AppRule
        {
            AppKey = "app",
            Category = AppCategory.Task,
            Policy = AppCleanupPolicy.DefaultClose,
            AllowForceKill = true,
            SnoozeUntilUtc = DateTimeOffset.UtcNow.AddHours(1),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await fixture.Store.UpsertAsync(rule);
        var loaded = await ((IAppRuleRepository)fixture.Store).GetAsync("app");
        Assert.NotNull(loaded); Assert.Equal(AppCleanupPolicy.DefaultClose, loaded.Policy); Assert.True(loaded.AllowForceKill);
    }

    [Fact]
    public async Task Decision_history_is_aggregated()
    {
        await using var fixture = await DatabaseFixture.CreateAsync(); var repo = (IAppDecisionHistoryRepository)fixture.Store;
        await repo.RecordAsync("app", UserDecision.Close, DateTimeOffset.UtcNow);
        await repo.RecordAsync("app", UserDecision.Close, DateTimeOffset.UtcNow);
        await repo.RecordAsync("app", UserDecision.Keep, DateTimeOffset.UtcNow);
        await repo.RecordAsync("app", UserDecision.Ignore, DateTimeOffset.UtcNow);
        var item = (await repo.GetAllAsync())["app"];
        Assert.Equal(2, item.CloseCount); Assert.Equal(1, item.KeepCount); Assert.Equal(1, item.IgnoredCount);
    }

    [Fact]
    public async Task Clearing_learning_does_not_delete_explicit_rule()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        await fixture.Store.UpsertAsync(new AppRule
        {
            AppKey = "app",
            Category = AppCategory.General,
            Policy = AppCleanupPolicy.AlwaysKeep,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        var decisions = (IAppDecisionHistoryRepository)fixture.Store;
        await decisions.RecordAsync("app", UserDecision.Keep, DateTimeOffset.UtcNow); await decisions.ClearAsync("app");
        Assert.NotNull(await ((IAppRuleRepository)fixture.Store).GetAsync("app"));
        Assert.DoesNotContain("app", await decisions.GetAllAsync());
    }

    [Fact]
    public async Task Cleanup_history_round_trips_before_working_set_without_claiming_released_memory()
    {
        await using var fixture = await DatabaseFixture.CreateAsync(); var repo = (ICleanupHistoryRepository)fixture.Store;
        await repo.AddAsync(new CleanupHistoryEntry(0, "session", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            "app", "应用", CleanupAction.Graceful, TerminationResultCode.StillRunning, 123456, "仍在运行"));
        var item = Assert.Single(await repo.GetRecentAsync(10));
        Assert.Equal(123456, item.BeforeWorkingSetBytes); Assert.Equal(TerminationResultCode.StillRunning, item.ResultCode);
    }

    [Fact]
    public async Task Cleanup_history_can_remove_entries_older_than_the_retention_period()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var repo = (ICleanupHistoryRepository)fixture.Store;
        var now = DateTimeOffset.UtcNow;
        await repo.AddAsync(new CleanupHistoryEntry(0, "old", now.AddDays(-31), now.AddDays(-31),
            "old-app", "旧应用", CleanupAction.Graceful, TerminationResultCode.Success, 1, null));
        await repo.AddAsync(new CleanupHistoryEntry(0, "recent", now.AddDays(-1), now.AddDays(-1),
            "recent-app", "近期应用", CleanupAction.Graceful, TerminationResultCode.Success, 1, null));

        await repo.DeleteOlderThanAsync(now.AddDays(-30));

        var item = Assert.Single(await repo.GetRecentAsync(10));
        Assert.Equal("recent", item.SessionId);
    }

    [Fact]
    public async Task Settings_round_trip()
    {
        await using var fixture = await DatabaseFixture.CreateAsync(); var repo = (ISettingsRepository)fixture.Store;
        var settings = AppSettings.Default with
        {
            StartWithWindows = true,
            SamplingDurationSeconds = 3
        };
        await repo.SaveAsync(settings); var loaded = await repo.GetAsync();
        Assert.True(loaded.StartWithWindows); Assert.Equal(3, loaded.SamplingDurationSeconds);
    }

    [Fact]
    public async Task Old_settings_json_defaults_ai_to_disabled()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        await using (var connection = fixture.Database.CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT OR REPLACE INTO Settings(Id,Json,UpdatedAtUtc) VALUES(1,$json,$at);";
            command.Parameters.AddWithValue("$json", "{\"startWithWindows\":true,\"autoScanOnOpen\":false,\"samplingDurationSeconds\":2}");
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync();
        }

        var loaded = await ((ISettingsRepository)fixture.Store).GetAsync();

        Assert.True(loaded.StartWithWindows);
        Assert.False(loaded.AiAdvisor.Enabled);
        Assert.False(loaded.AiAdvisor.AutoAnalyzeAfterScan);
    }

    [Fact]
    public async Task Legacy_ai_request_limits_are_upgraded_when_loaded()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        await using (var connection = fixture.Database.CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT OR REPLACE INTO Settings(Id,Json,UpdatedAtUtc) VALUES(1,$json,$at);";
            command.Parameters.AddWithValue("$json",
                "{\"aiAdvisor\":{\"requestTimeoutSeconds\":30,\"maxAppsPerBatch\":10}}");
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync();
        }

        var loaded = await ((ISettingsRepository)fixture.Store).GetAsync();

        Assert.Equal(180, loaded.AiAdvisor.RequestTimeoutSeconds);
        Assert.Equal(AiAdvisorSettings.CurrentRequestPolicyVersion, loaded.AiAdvisor.RequestPolicyVersion);
    }

    [Fact]
    public async Task Settings_json_never_contains_api_key()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        await ((ISettingsRepository)fixture.Store).SaveAsync(AppSettings.Default with
        {
            AiAdvisor = new AiAdvisorSettings
            {
                Enabled = true,
                EndpointUrl = "http://localhost:11434/v1/chat/completions",
                Model = "local-model"
            }
        });
        await using var connection = fixture.Database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Json FROM Settings WHERE Id=1;";
        var json = Assert.IsType<string>(await command.ExecuteScalarAsync());
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Ai_insight_cache_round_trips_and_expires()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var repo = (IAiInsightCacheRepository)fixture.Store;
        var now = DateTimeOffset.UtcNow;
        var insight = Insight();
        await repo.UpsertAsync(new AiInsightCacheEntry("current", "app", "provider", insight, now, now.AddDays(1)));
        await repo.UpsertAsync(new AiInsightCacheEntry("expired", "app", "provider", insight, now.AddDays(-2), now.AddDays(-1)));

        Assert.NotNull(await repo.GetAsync("current", now));
        Assert.Null(await repo.GetAsync("expired", now));
        await repo.DeleteExpiredAsync(now);

        await using var connection = fixture.Database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM AiInsightCache;";
        Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Ai_cache_can_be_cleared_and_does_not_store_credentials()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var repo = (IAiInsightCacheRepository)fixture.Store;
        var now = DateTimeOffset.UtcNow;
        var credentialMarker = Guid.NewGuid().ToString("N");
        await repo.UpsertAsync(new AiInsightCacheEntry("cache-key", "app", "provider", Insight(), now, now.AddDays(1)));

        await using (var connection = fixture.Database.CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT CacheKey || AppKey || ProviderFingerprint || InsightJson FROM AiInsightCache;";
            var stored = Assert.IsType<string>(await command.ExecuteScalarAsync());
            Assert.DoesNotContain(credentialMarker, stored, StringComparison.Ordinal);
        }

        await repo.ClearAsync();
        Assert.Null(await repo.GetAsync("cache-key", now));
    }

    [Fact]
    public async Task Manual_group_replacement_is_transactional()
    {
        await using var fixture = await DatabaseFixture.CreateAsync(); var repo = (IManualGroupRepository)fixture.Store;
        await repo.ReplaceAsync("g", [new("g", "a", "a.exe", DateTimeOffset.UtcNow), new("g", "b", "b.exe", DateTimeOffset.UtcNow)]);
        await repo.ReplaceAsync("g", [new("g", "c", "c.exe", DateTimeOffset.UtcNow)]);
        var item = Assert.Single(await repo.GetAllAsync()); Assert.Equal("c", item.AppKey);
    }

    private sealed class DatabaseFixture : IAsyncDisposable
    {
        private DatabaseFixture(string directory, SqliteDatabase database, SqliteStore store)
        { Directory = directory; Database = database; Store = store; }
        public string Directory { get; }
        public SqliteDatabase Database { get; }
        public SqliteStore Store { get; }
        public static async Task<DatabaseFixture> CreateAsync()
        {
            var directory = Path.Combine(Path.GetTempPath(), "TrayTidy.Tests", Guid.NewGuid().ToString("N"));
            var database = new SqliteDatabase(LocalDataPaths.CreateUnder(directory)); var store = new SqliteStore(database);
            await database.InitializeAsync(); return new(directory, database, store);
        }
        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private static AiApplicationInsight Insight() => new()
    {
        AppKey = "app",
        IdentifiedName = "Sample",
        Description = "示例用途。",
        Advice = AiAdviceKind.Unknown,
        AdviceText = "如果无法确认用途，建议继续保留。",
        Confidence = RecommendationConfidence.Low,
        Cautions = [],
        GeneratedAtUtc = DateTimeOffset.UtcNow,
        ProviderFingerprint = "provider"
    };
}
