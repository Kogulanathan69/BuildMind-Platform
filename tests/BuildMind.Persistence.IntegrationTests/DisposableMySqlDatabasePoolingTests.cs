using BuildMind.Persistence.IntegrationTests.Support;
using MySql.Data.MySqlClient;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class DisposableMySqlDatabasePoolingTests
{
    [Fact]
    public async Task Disposable_schema_connection_does_not_retain_a_per_schema_pool()
    {
        await using var database = await DisposableMySqlDatabase.CreateAsync();
        var settings = new MySqlConnectionStringBuilder(database.ConnectionString);
        Assert.False(settings.Pooling);
        Assert.Equal(database.Name, settings.Database);
    }
}
