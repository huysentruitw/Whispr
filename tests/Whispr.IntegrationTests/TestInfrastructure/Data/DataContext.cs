using Microsoft.EntityFrameworkCore.Design;

namespace Whispr.IntegrationTests.TestInfrastructure.Data;

public sealed class DataContext(DbContextOptions<DataContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder
            .ApplyConfigurationsFromAssembly(typeof(DataContext).Assembly)
            .AddOutboxMessageEntity(schemaName: "Application", sqlDialect: TestConfiguration.SqlDialect, enableSessions: true);
    }
}

public sealed class DataContextFactory : IDesignTimeDbContextFactory<DataContext>
{
    public DataContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json")
            .AddUserSecrets<AssemblyMarker>()
            .Build();

        var optionsBuilder = new DbContextOptionsBuilder<DataContext>();
        optionsBuilder.UseSqlServer(configuration.GetValue<string>("SqlServer:ConnectionString"));
        return new DataContext(optionsBuilder.Options);
    }
}
