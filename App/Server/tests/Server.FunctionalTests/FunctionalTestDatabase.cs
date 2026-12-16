using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Server.FunctionalTests;

/// <summary>
/// Database lifecycle helper for the functional-test fixture.
/// </summary>
/// <remarks>
/// The dev SQL Server database is shared and mutable: <c>__EFMigrationsHistory</c>
/// accumulates rows from every run and branch that touches it, and branches carry
/// divergent migration sets (different migration IDs for the same logical changes).
/// A startup <c>MigrateAsync</c> then re-creates objects that already exist and
/// fails with "There is already an object named ...". The fixture therefore drops
/// the configured database before the app starts, so the startup migration always
/// runs against a clean slate — the same precondition CI gets from a fresh SQL
/// Server container and the Postman targets get from the <c>DbResetForce</c> step.
/// </remarks>
internal static class FunctionalTestDatabase
{
  /// <summary>
  /// Resolves the connection string the functional-test app will use, mirroring the
  /// app's own resolution order: appsettings.json, appsettings.Testing.json, then
  /// environment variables (the Nuke TestServer target sets
  /// <c>ConnectionStrings__DefaultConnection</c>).
  /// </summary>
  internal static string ResolveConnectionString()
  {
    var configuration = new ConfigurationBuilder()
      .SetBasePath(AppContext.BaseDirectory)
      .AddJsonFile("appsettings.json", optional: true)
      .AddJsonFile("appsettings.Testing.json", optional: true)
      .AddEnvironmentVariables()
      .Build();

    return configuration.GetConnectionString("DefaultConnection")
      ?? throw new InvalidOperationException(
        "No 'ConnectionStrings:DefaultConnection' configured for the functional tests.");
  }

  /// <summary>
  /// Drops the database named in the connection string (if it exists), kicking any
  /// stray connections. The app's startup migration recreates it from scratch.
  /// </summary>
  internal static async Task ResetAsync(string connectionString)
  {
    var builder = new SqlConnectionStringBuilder(connectionString);
    var databaseName = builder.InitialCatalog;
    if (string.IsNullOrWhiteSpace(databaseName))
    {
      return;
    }

    builder.InitialCatalog = "master";

    await using var connection = new SqlConnection(builder.ConnectionString);
    await connection.OpenAsync();

    var command = connection.CreateCommand();
    command.CommandText = $"""
      IF DB_ID('{databaseName}') IS NOT NULL
      BEGIN
        ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
        DROP DATABASE [{databaseName}];
      END
      """;

    await command.ExecuteNonQueryAsync();
  }
}
