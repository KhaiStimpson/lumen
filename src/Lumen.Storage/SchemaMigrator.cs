using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Lumen.Storage;

/// <summary>Forward-only migrator: script N (1-based) upgrades the schema to version N.</summary>
internal static class SchemaMigrator
{
    public static IReadOnlyList<string> Migrations { get; } =
    [
        """
        CREATE TABLE ReviewInteractions (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            HeadSha TEXT NOT NULL,
            ReviewPointId TEXT NOT NULL,
            Action TEXT NOT NULL,
            At TEXT NOT NULL,
            Detail TEXT NULL);

        CREATE INDEX IX_ReviewInteractions_Point
            ON ReviewInteractions (Repository, PullRequest, ReviewPointId);

        CREATE TABLE CacheEntries (
            Key TEXT PRIMARY KEY,
            Value TEXT NOT NULL,
            UpdatedAt TEXT NOT NULL);
        """,
        """
        CREATE TABLE AttentionEvaluations (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            HeadSha TEXT NOT NULL,
            ChangeUnitId TEXT NOT NULL,
            CandidateKey TEXT NOT NULL,
            QuestionId TEXT NOT NULL,
            QuestionSchemaVersion TEXT NOT NULL,
            Choice TEXT NOT NULL,
            Probabilities TEXT NULL,
            Model TEXT NOT NULL,
            ResolvedModel TEXT NULL,
            Provider TEXT NOT NULL,
            State TEXT NOT NULL,
            LatencyMs INTEGER NOT NULL,
            At TEXT NOT NULL);

        CREATE INDEX IX_AttentionEvaluations_Head
            ON AttentionEvaluations (Repository, PullRequest, HeadSha);

        CREATE TABLE Investigations (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            HeadSha TEXT NOT NULL,
            CandidateKey TEXT NOT NULL,
            Type TEXT NOT NULL,
            Outcome TEXT NOT NULL,
            Producer TEXT NOT NULL,
            Result TEXT NOT NULL,
            At TEXT NOT NULL);

        CREATE INDEX IX_Investigations_Candidate
            ON Investigations (Repository, PullRequest, HeadSha, CandidateKey, Type);
        """,
        """
        CREATE TABLE PullRequestVisits (
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            LastOpenedAt TEXT NULL,
            LastOpenedHead TEXT NULL,
            LastReviewedAt TEXT NULL,
            LastReviewedHead TEXT NULL,
            PRIMARY KEY (Repository, PullRequest));

        CREATE TABLE Walkthroughs (
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            HeadSha TEXT NOT NULL,
            Scope TEXT NOT NULL,
            SettingsHash TEXT NOT NULL,
            Result TEXT NOT NULL,
            At TEXT NOT NULL,
            PRIMARY KEY (Repository, PullRequest, HeadSha, Scope, SettingsHash));
        """,
        """
        -- Triage results. The integration branch once shipped this as migration 3, so the tables of both
        -- migration 3s are created here if missing: a database from either line ends up with all of them.
        CREATE TABLE IF NOT EXISTS TriageResults (
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            HeadSha TEXT NOT NULL,
            Version TEXT NOT NULL,
            Result TEXT NOT NULL,
            At TEXT NOT NULL,
            PRIMARY KEY (Repository, PullRequest, HeadSha, Version));

        CREATE TABLE IF NOT EXISTS PullRequestVisits (
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            LastOpenedAt TEXT NULL,
            LastOpenedHead TEXT NULL,
            LastReviewedAt TEXT NULL,
            LastReviewedHead TEXT NULL,
            PRIMARY KEY (Repository, PullRequest));

        CREATE TABLE IF NOT EXISTS Walkthroughs (
            Repository TEXT NOT NULL,
            PullRequest INTEGER NOT NULL,
            HeadSha TEXT NOT NULL,
            Scope TEXT NOT NULL,
            SettingsHash TEXT NOT NULL,
            Result TEXT NOT NULL,
            At TEXT NOT NULL,
            PRIMARY KEY (Repository, PullRequest, HeadSha, Scope, SettingsHash));
        """,
        """
        -- The overhaul: the AI tables go, and what remains is keyed on a review target
        -- ("pr:owner/repo#12" or "local:<clone>|<base>|<head kind>") instead of a pull request number.
        DROP TABLE IF EXISTS AttentionEvaluations;
        DROP TABLE IF EXISTS Investigations;
        DROP TABLE IF EXISTS Walkthroughs;
        DROP TABLE IF EXISTS ReviewInteractions;

        -- Cached triage carried tiers; the classifier version bump recomputes it anyway, so it is not copied.
        DROP TABLE IF EXISTS TriageResults;
        CREATE TABLE TriageResults (
            Target TEXT NOT NULL,
            HeadSha TEXT NOT NULL,
            Version TEXT NOT NULL,
            Result TEXT NOT NULL,
            At TEXT NOT NULL,
            PRIMARY KEY (Target, HeadSha, Version));

        CREATE TABLE Visits (
            Target TEXT PRIMARY KEY,
            LastOpenedAt TEXT NULL,
            LastOpenedHead TEXT NULL,
            LastReviewedAt TEXT NULL,
            LastReviewedHead TEXT NULL);

        INSERT INTO Visits (Target, LastOpenedAt, LastOpenedHead, LastReviewedAt, LastReviewedHead)
            SELECT 'pr:' || Repository || '#' || PullRequest, LastOpenedAt, LastOpenedHead, LastReviewedAt, LastReviewedHead
            FROM PullRequestVisits;
        DROP TABLE PullRequestVisits;

        -- Reviewed marks: one per file or member ("unit"), holding the fingerprint of its normalised changed lines.
        CREATE TABLE Marks (
            Target TEXT NOT NULL,
            Unit TEXT NOT NULL,
            Fingerprint TEXT NOT NULL,
            At TEXT NOT NULL,
            PRIMARY KEY (Target, Unit));
        """,
    ];

    public static int LatestVersion => Migrations.Count;

    public static async Task MigrateAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        // BEGIN IMMEDIATE (deferred: false) serializes concurrent migrators, including other processes.
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);

        await connection.ExecuteAsync(new CommandDefinition(
                "CREATE TABLE IF NOT EXISTS SchemaVersion (Version INTEGER NOT NULL);",
                transaction: transaction,
                cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        int current = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COALESCE(MAX(Version), 0) FROM SchemaVersion;",
                transaction: transaction,
                cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        for (int version = current + 1; version <= Migrations.Count; version++)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                    Migrations[version - 1],
                    transaction: transaction,
                    cancellationToken: cancellationToken))
                .ConfigureAwait(false);

            await connection.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO SchemaVersion (Version) VALUES (@Version);",
                    new { Version = version },
                    transaction: transaction,
                    cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
