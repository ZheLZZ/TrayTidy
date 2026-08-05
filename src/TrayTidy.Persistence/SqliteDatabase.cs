using Microsoft.Data.Sqlite;

namespace TrayTidy.Persistence;

public sealed class SqliteDatabase
{
    private const int CurrentSchemaVersion = 2;
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private bool _initialized;

    public SqliteDatabase(LocalDataPaths paths)
    {
        Paths = paths;
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public LocalDataPaths Paths { get; }
    public string ConnectionString { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized) return;
        await _initializationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            Directory.CreateDirectory(Paths.RootDirectory);
            Directory.CreateDirectory(Paths.LogsDirectory);
            try
            {
                await MigrateAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
            {
                await BackupCorruptDatabaseAsync(cancellationToken).ConfigureAwait(false);
                await MigrateAsync(cancellationToken).ConfigureAwait(false);
            }
            _initialized = true;
        }
        finally { _initializationGate.Release(); }
    }

    public SqliteConnection CreateConnection() => new(ConnectionString);

    private async Task MigrateAsync(CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "PRAGMA foreign_keys=ON;", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "PRAGMA busy_timeout=5000;", cancellationToken).ConfigureAwait(false);

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS SchemaVersion (
                Version INTEGER NOT NULL PRIMARY KEY,
                AppliedAtUtc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS AppRules (
                AppKey TEXT NOT NULL PRIMARY KEY,
                DisplayNameOverride TEXT NULL,
                Category INTEGER NOT NULL,
                Policy INTEGER NOT NULL,
                AllowForceKill INTEGER NOT NULL,
                SnoozeUntilUtc TEXT NULL,
                ManualGroupId TEXT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS AppDecisionHistory (
                AppKey TEXT NOT NULL PRIMARY KEY,
                CloseCount INTEGER NOT NULL DEFAULT 0,
                KeepCount INTEGER NOT NULL DEFAULT 0,
                IgnoredCount INTEGER NOT NULL DEFAULT 0,
                LastClosedAtUtc TEXT NULL,
                LastKeptAtUtc TEXT NULL,
                LastDecisionAtUtc TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS CleanupHistory (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                SessionId TEXT NOT NULL,
                StartedAtUtc TEXT NOT NULL,
                CompletedAtUtc TEXT NULL,
                AppKey TEXT NOT NULL,
                DisplayName TEXT NOT NULL,
                Action INTEGER NOT NULL,
                ResultCode INTEGER NOT NULL,
                BeforeWorkingSetBytes INTEGER NOT NULL,
                ErrorSummary TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CleanupHistory_StartedAtUtc ON CleanupHistory(StartedAtUtc DESC);
            CREATE TABLE IF NOT EXISTS ManualGroups (
                ManualGroupId TEXT NOT NULL,
                AppKey TEXT NOT NULL,
                ExecutableIdentity TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                PRIMARY KEY (ManualGroupId, AppKey, ExecutableIdentity)
            );
            CREATE TABLE IF NOT EXISTS Settings (
                Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
                Json TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS AiInsightCache (
                CacheKey TEXT NOT NULL PRIMARY KEY,
                AppKey TEXT NOT NULL,
                ProviderFingerprint TEXT NOT NULL,
                InsightJson TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                ExpiresAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_AiInsightCache_ExpiresAtUtc ON AiInsightCache(ExpiresAtUtc);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        command.CommandText = """
            INSERT INTO SchemaVersion(Version, AppliedAtUtc)
            VALUES ($version, $applied)
            ON CONFLICT(Version) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$version", CurrentSchemaVersion);
        command.Parameters.AddWithValue("$applied", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task BackupCorruptDatabaseAsync(CancellationToken cancellationToken)
    {
        SqliteConnection.ClearAllPools();
        if (!File.Exists(Paths.DatabasePath)) return;
        var backup = Path.Combine(Paths.RootDirectory, $"traytidy.corrupt.{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}.db");
        await Task.Run(() => File.Move(Paths.DatabasePath, backup), cancellationToken).ConfigureAwait(false);
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var sidecar = Paths.DatabasePath + suffix;
            if (File.Exists(sidecar)) await Task.Run(() => File.Move(sidecar, backup + suffix), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
