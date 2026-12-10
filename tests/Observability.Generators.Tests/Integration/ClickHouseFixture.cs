using Testcontainers.ClickHouse;

namespace Observability.Generators.Tests.Integration;

public sealed class ClickHouseFixture : IAsyncLifetime
{
    public const string Username = "default";
    public const string Password = "ClickHouseTest123!";

    private readonly ClickHouseContainer _container = new ClickHouseBuilder()
        .WithImage("clickhouse/clickhouse-server:24.3")
        .WithUsername(Username)
        .WithPassword(Password)
        .Build();

    public string ConnectionString => _container.GetConnectionString();
    public string HttpEndpoint =>
        $"http://{_container.Hostname}:{_container.GetMappedPublicPort(8123)}";

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }
}
