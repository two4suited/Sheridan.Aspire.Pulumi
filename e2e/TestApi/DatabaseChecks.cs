using Microsoft.Data.SqlClient;
using Npgsql;

namespace TestApi;

/// <summary>The database round trips, shared with the Functions test app: create a table, read it back, drop it.</summary>
internal static class DatabaseChecks
{
    public static async Task PostgresAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        // The table name is generated here, so it is safe to put in the statement.
        var table = $"e2e{Guid.NewGuid():N}";
        await using (var create = dataSource.CreateCommand($"CREATE TABLE {table} (value text); INSERT INTO {table} VALUES ('{table}')"))
        {
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                await using var select = dataSource.CreateCommand($"SELECT value FROM {table}");
                Expect(table, (string?)await select.ExecuteScalarAsync(cancellationToken));
            },
            async token =>
            {
                await using var drop = dataSource.CreateCommand($"DROP TABLE {table}");
                await drop.ExecuteNonQueryAsync(token);
            });
    }

    public static async Task SqlAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await connection.OpenAsync(cancellationToken);
        // The table name is generated here, so it is safe to put in the statement.
        var table = $"e2e{Guid.NewGuid():N}";
        await using (var create = new SqlCommand($"CREATE TABLE {table} (value nvarchar(100)); INSERT INTO {table} VALUES ('{table}')", connection))
        {
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        await Cleanup.ThenDeleteAsync(
            async () =>
            {
                await using var select = new SqlCommand($"SELECT value FROM {table}", connection);
                Expect(table, (string?)await select.ExecuteScalarAsync(cancellationToken));
            },
            async token =>
            {
                await using var drop = new SqlCommand($"DROP TABLE {table}", connection);
                await drop.ExecuteNonQueryAsync(token);
            });
    }

    private static void Expect(string expected, string? actual)
    {
        if (actual != expected)
        {
            throw new InvalidOperationException($"Read '{actual}', not what was written.");
        }
    }
}

internal static class Cleanup
{
    // Deletes with a token of its own, so that a timed out check still cleans up, and never lets a failed
    // delete replace the fault of the round trip.
    public static async Task ThenDeleteAsync(Func<Task> roundTrip, Func<CancellationToken, Task> delete)
    {
        var passed = false;
        try
        {
            await roundTrip();
            passed = true;
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await delete(timeout.Token);
            }
            catch (Exception) when (!passed)
            {
            }
        }
    }
}
