using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace eThangAgent.Storage.ACL.Ef;

/// <summary>Gives the <c>dotnet ef</c> commands a context to model against without a running
///     host. The path resolves exactly as the app resolves it, so a migration is generated
///     against the same file the app opens.</summary>
public sealed class AppDbContextDesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
  /// <summary>Builds the design-time context over the resolved app database path.</summary>
  /// <param name="args">Command-line arguments the tooling passes; unused.</param>
  /// <returns>A context over the app database path.</returns>
  public AppDbContext CreateDbContext(string[] args)
  {
    DbContextOptionsBuilder<AppDbContext> builder = new();
    _ = builder.UseSqlite($"Data Source={AppDatabase.ResolveDatabasePath()}");
    return new AppDbContext(builder.Options);
  }
}
