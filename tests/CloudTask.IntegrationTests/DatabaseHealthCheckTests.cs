using System.Net;

using CloudTask.IntegrationTests.Infrastructure;

namespace CloudTask.IntegrationTests;

[Collection(DatabaseTestGroup.Name)]
public sealed class DatabaseHealthCheckTests(PostgresDatabaseFixture database)
{
    [Fact]
    public async Task Ready_WhenDatabaseIsAvailable_ReturnsHealthy()
    {
        await using var factory = new CloudTaskApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", body);
    }
}