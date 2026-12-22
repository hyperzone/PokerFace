using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PokerFace.Api.Hubs;
using PokerFace.Api.Services;
using PokerFace.Shared;

namespace PokerFace.Tests;

public sealed class TestClock : TimeProvider
{
    private long timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref timestamp);
    public void Advance(TimeSpan interval) => Interlocked.Add(ref timestamp, interval.Ticks);
}

public class TestApp : WebApplicationFactory<PokerHub>
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("poker-tests-");
    public TestClock Clock { get; } = new();
    public ITableService Tables => Services.GetRequiredService<ITableService>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(root.FullName);
        builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(Clock));
    }

    public CreateTableResponse CreateTable() =>
        Tables.CreateTable(new CreateTableRequest { TableName = "Sprint", ModeratorName = "Alice" });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(root.FullName)) root.Delete(true);
    }
}
