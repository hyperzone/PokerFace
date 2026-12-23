using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using PokerFace.Client.Components;
using PokerFace.Client.Services;
using PokerFace.Shared;

namespace PokerFace.Tests;

public class StatisticsTests
{
    [Fact]
    public async Task JoinsAndPeakSurviveRestartAndReconnectDoesNotCountTwice()
    {
        await using var app = new TestApp();
        var directory = Directory.CreateTempSubdirectory("poker-stats-");
        try
        {
            await using (var first = app.WithWebHostBuilder(b => b.UseSetting("StatsDirectory", directory.FullName)))
            {
                using var http = first.CreateClient();
                var host = new PokerService(http);
                var table = await host.CreateTable(new() { TableName = "Test", ModeratorName = "Alice" });
                var tables = first.Services.GetRequiredService<PokerFace.Api.Services.ITableService>();
                tables.Connect(table.TableId, table.ParticipantToken, "old");
                Assert.True(tables.Disconnect(table.TableId, table.ParticipantId, "old"));
                var observer = new PokerService(http);
                await observer.JoinTable(table.TableId, new() { DisplayName = "Bob", IsObserver = true });
                Assert.Equal(1, (await host.GetAppStatsAsync())!.MaxSimultaneousUsersAtTable);
                tables.Connect(table.TableId, table.ParticipantToken, "new");
                await host.StartSession(table.TableId, "First");
                await host.Vote(table.TableId, "3");
                await host.Vote(table.TableId, "5");
                await host.EndSession(table.TableId);
            }

            await using var second = app.WithWebHostBuilder(b => b.UseSetting("StatsDirectory", directory.FullName));
            using var restarted = second.CreateClient();
            var stats = await restarted.GetFromJsonAsync<AppStatsDto>("api/stats");
            Assert.Equal(1, stats!.TotalTablesCreated);
            Assert.Equal(2, stats.TotalPlayersConnected);
            Assert.Equal(2, stats.MaxSimultaneousUsersAtTable);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task DamagedHistoryIsNotOverwrittenAndPendingJoinsAreAddedOnceAfterRepair()
    {
        await using var app = new TestApp();
        var directory = Directory.CreateTempSubdirectory("poker-recovery-");
        try
        {
            var path = Path.Combine(directory.FullName, "stats.json");
            const string damaged = "{\"TotalTablesCreated\":7}";
            await File.WriteAllTextAsync(path, damaged);
            await using var server = app.WithWebHostBuilder(b => b.UseSetting("StatsDirectory", directory.FullName));
            using var http = server.CreateClient();
            var host = new PokerService(http);
            await host.CreateTable(new() { TableName = "Test", ModeratorName = "Alice" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("api/stats")).StatusCode);
            Assert.Equal(damaged, await File.ReadAllTextAsync(path));

            await File.WriteAllTextAsync(path,
                """{"TotalTablesCreated":7,"TotalPlayersConnected":24,"MaxSimultaneousUsersAtTable":9}""");
            Assert.Equal(8, (await host.GetAppStatsAsync())!.TotalTablesCreated);
            var recovered = await host.GetAppStatsAsync();
            Assert.Equal(25, recovered!.TotalPlayersConnected);
            Assert.Equal(9, recovered.MaxSimultaneousUsersAtTable);
            var saved = System.Text.Json.JsonSerializer.Deserialize<AppStatsDto>(await File.ReadAllTextAsync(path));
            Assert.Equal(25, saved!.TotalPlayersConnected);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task FooterRetainsLastKnownCountsAndAllowsRetryAfterFailedRequest()
    {
        await using var ctx = new BunitContext();
        using var handler = new StatsHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        ctx.Services.AddSingleton(new PokerService(http));
        ctx.SetRendererInfo(new RendererInfo("Server", true));
        var footer = ctx.Render<StatsFooter>();
        Assert.Contains("unavailable", footer.Find("[role=status]").TextContent);
        handler.Count = 2;
        await footer.Find("button").ClickAsync();
        Assert.Equal("2", footer.Find("b").TextContent);
        handler.Count = null;
        await footer.Find("button").ClickAsync();
        Assert.Equal("2", footer.Find("b").TextContent);
        Assert.Contains("last known", footer.Find("[role=status]").TextContent);
        handler.Count = 4;
        await footer.Find("button").ClickAsync();
        Assert.Equal("4", footer.Find("b").TextContent);
        Assert.Empty(footer.FindAll("[role=status]"));
    }

    private sealed class StatsHandler : HttpMessageHandler
    {
        public int? Count { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(Count is int n
                ? new HttpResponseMessage { Content = JsonContent.Create(new AppStatsDto { TotalTablesCreated = n }) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
