using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using PokerFace.Client.Services;
using PokerFace.Shared;

namespace PokerFace.Tests;

public class ApiTests(TestApp app) : IClassFixture<TestApp>
{
    [Fact]
    public async Task RoundHidesVotesUntilRevealAndKeepsOnlyTheLastVote()
    {
        using var http = app.CreateClient();
        var host = new PokerService(http);
        var guest = new PokerService(http);
        var table = await host.CreateTable(new() { TableName = "Sprint", ModeratorName = "Alice" });
        var id = table.TableId;
        var bob = await guest.JoinTable(id, new() { DisplayName = "Bob" });
        await guest.UpdateParticipant(id, "Robert");
        await host.StartSession(id, "Story");
        await AssertStatus(HttpStatusCode.Conflict, host.StartSession(id, "Duplicate"));
        await guest.Vote(id, "3");
        await guest.Vote(id, "8");
        var snapshot = await host.GetTable(id);
        var player = snapshot.Participants.Single(p => p.Id == bob.ParticipantId);
        Assert.Equal("Robert", player.DisplayName);
        Assert.True(player.HasVoted);
        var vote = Assert.Single(snapshot.CurrentSession!.Votes);
        Assert.Null(vote.Value);
        Assert.Equal("Robert", vote.ParticipantName);
        await AssertStatus(HttpStatusCode.Conflict, host.EndSession(id));
        var stillVoting = await guest.GetTable(id);
        Assert.True(stillVoting.CurrentSession!.IsActive);
        Assert.Empty(stillVoting.PreviousSessions);
        Assert.Null(Assert.Single(stillVoting.CurrentSession.Votes).Value);
        await host.Vote(id, "5");
        await host.EndSession(id);
        var revealed = await guest.GetTable(id);
        Assert.Equal("8", revealed.CurrentSession!.Votes.Single(v => v.ParticipantId == bob.ParticipantId).Value);
        await host.StartSession(id, "Next");
        var next = await guest.GetTable(id);
        Assert.Empty(next.CurrentSession!.Votes);
        Assert.Equal(2, next.CurrentSession.SessionNumber);
        Assert.Equal("8", Assert.Single(next.PreviousSessions).Votes.Single(v => v.ParticipantId == bob.ParticipantId).Value);
        Assert.DoesNotContain(next.Participants, p => p.HasVoted);
    }

    [Theory]
    [InlineData("Export CSV")]
    [InlineData(null)]
    public async Task RevotesPreserveTheStoryAndOnlyAddFreshAttempts(string? topic)
    {
        using var http = app.CreateClient();
        var host = new PokerService(http);
        var guest = new PokerService(http);
        var id = (await host.CreateTable(new() { TableName = "Test", ModeratorName = "Alice" })).TableId;
        await guest.JoinTable(id, new() { DisplayName = "Bob" });
        await AssertStatus(HttpStatusCode.Conflict, host.Revote(id, Guid.NewGuid()));
        await host.StartSession(id, topic);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var snapshot = await guest.GetTable(id);
            var active = snapshot.CurrentSession!;
            Assert.True(active.IsActive);
            Assert.False(active.CanRevote);
            Assert.Equal(1, active.RoundNumber);
            Assert.Equal(attempt, active.AttemptNumber);
            Assert.Equal(topic, active.Topic);
            Assert.Empty(active.Votes);
            Assert.DoesNotContain(snapshot.Participants, p => p.HasVoted);
            Assert.Equal(attempt - 1, snapshot.PreviousSessions.Count);

            await host.Vote(id, "5");
            var pending = (await guest.GetTable(id)).CurrentSession!;
            Assert.Null(Assert.Single(pending.Votes).Value);
            await AssertStatus(HttpStatusCode.Conflict, host.EndSession(id));
            await guest.Vote(id, attempt == 3 ? "5" : "8");
            Assert.False((await guest.GetTable(id)).CurrentSession!.CanRevote);
            await AssertStatus(HttpStatusCode.Conflict, host.Revote(id, active.Id));
            await host.EndSession(id);
            var result = (await host.GetTable(id)).CurrentSession!;
            Assert.Equal(attempt != 3, result.CanRevote);
            await AssertStatus(HttpStatusCode.Forbidden, guest.Revote(id, result.Id));
            if (attempt > 1)
                await AssertStatus(HttpStatusCode.Conflict, host.Revote(id, snapshot.PreviousSessions[0].Id));
            if (attempt == 3)
                await AssertStatus(HttpStatusCode.Conflict, host.Revote(id, result.Id));
            else
                await host.Revote(id, result.Id);
        }

        // Even an identical (or missing) title starts a different story.
        await host.StartSession(id, topic);
        var next = await guest.GetTable(id);
        Assert.Equal(2, next.CurrentSession!.RoundNumber);
        Assert.Equal(1, next.CurrentSession.AttemptNumber);
        Assert.Equal(4, next.CurrentSession.SessionNumber);
        Assert.Equal(3, next.PreviousSessions.Select(s => s.Id).Distinct().Count());
        Assert.Equal([3, 2, 1], next.PreviousSessions.Select(s => s.AttemptNumber));
        Assert.Equal(["5", "8", "8"], next.PreviousSessions.Select(s =>
            s.Votes.Single(v => v.ParticipantName == "Bob").Value));
    }

    [Fact]
    public async Task ObserverModeratorNeedsAtLeastOneVoterAndDoesNotNeedToVote()
    {
        using var http = app.CreateClient();
        var host = new PokerService(http);
        var guest = new PokerService(http);
        var id = (await host.CreateTable(new() { TableName = "Test", ModeratorName = "Alice", IsObserver = true })).TableId;
        await host.StartSession(id, "Story");
        await AssertStatus(HttpStatusCode.Conflict, host.EndSession(id));
        await guest.JoinTable(id, new() { DisplayName = "Bob" });
        await AssertStatus(HttpStatusCode.Conflict, host.EndSession(id));
        await guest.Vote(id, "?");
        await host.EndSession(id);
        Assert.Equal("?", Assert.Single((await host.GetTable(id)).CurrentSession!.Votes).Value);
    }

    [Fact]
    public async Task AccessAndVoteRulesAreEnforcedByApi()
    {
        using var http = app.CreateClient();
        var host = new PokerService(http);
        var guest = new PokerService(http);
        var id = (await host.CreateTable(new() { TableName = "Sprint", ModeratorName = "Alice" })).TableId;
        await guest.JoinTable(id, new() { DisplayName = "Observer", IsObserver = true });
        await AssertStatus(HttpStatusCode.Forbidden, guest.StartSession(id, null));
        await AssertStatus(HttpStatusCode.BadRequest, host.Vote(id, "5"));
        await host.StartSession(id, null);
        await AssertStatus(HttpStatusCode.Forbidden, guest.EndSession(id));
        await AssertStatus(HttpStatusCode.BadRequest, guest.Vote(id, "3"));
        await AssertStatus(HttpStatusCode.BadRequest, host.Vote(id, "999"));
        await AssertStatus(HttpStatusCode.BadRequest, host.UpdateParticipant(id, " "));
        Assert.Empty((await host.GetTable(id)).CurrentSession!.Votes);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync($"api/tables/{id}")).StatusCode);
        var current = $"api/tables/{id}/sessions/current";
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(current)).StatusCode);
        http.DefaultRequestHeaders.Add("X-Participant-Token", guest.ParticipantToken);
        await host.Vote(id, VoteValues.Coffee);
        Assert.Null(Assert.Single((await http.GetFromJsonAsync<SessionDto>(current))!.Votes).Value);
        await host.EndSession(id);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(current)).StatusCode);
    }

    [Fact]
    public async Task InvalidInputDoesNotChangeStatistics()
    {
        using var http = app.CreateClient();
        var host = new PokerService(http);
        var before = (await http.GetFromJsonAsync<AppStatsDto>("api/stats"))!;
        await AssertStatus(HttpStatusCode.BadRequest, host.CreateTable(new() { TableName = "  ", ModeratorName = "Alice" }));
        var id = (await host.CreateTable(new() { TableName = "Test", ModeratorName = "Alice" })).TableId;
        await AssertStatus(HttpStatusCode.BadRequest, host.JoinTable(id, new() { DisplayName = new string('x', 51) }));
        await AssertStatus(HttpStatusCode.BadRequest, host.StartSession(id, new string('x', 501)));
        var guest = new PokerService(http);
        await guest.JoinTable(id, new() { DisplayName = "Bob" });
        var after = (await http.GetFromJsonAsync<AppStatsDto>("api/stats"))!;
        Assert.Equal(before.TotalTablesCreated + 1, after.TotalTablesCreated);
        Assert.Equal(before.TotalPlayersConnected + 2, after.TotalPlayersConnected);
        Assert.True(after.MaxSimultaneousUsersAtTable >= 2);
    }

    [Fact]
    public async Task OpenApiDocumentCanBeGenerated()
    {
        using var http = app.CreateClient();
        var swagger = await http.GetStringAsync("swagger/v1/swagger.json");
        Assert.Contains("/api/Tables/{tableId}/sessions/current/votes", swagger);
    }

    private static async Task AssertStatus(HttpStatusCode expected, Task request)
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => request);
        Assert.Equal(expected, error.StatusCode);
    }

    private HubConnection CreateHub() => new HubConnectionBuilder()
        .WithUrl(new Uri(app.Server.BaseAddress, "/pokerhub"), options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
        }).Build();

    [Fact]
    public async Task SignalRBurstIsFilteredAndVotingStillWorks()
    {
        var alice = app.CreateTable();
        var id = alice.TableId;
        var bob = app.Tables.JoinTable(id, new() { DisplayName = "Bob" });
        await using var a = CreateHub();
        await using var b = CreateHub();
        var events = Channel.CreateUnbounded<string>();
        b.On<Guid, Guid, string>("EmojiThrown", (sender, target, emoji) =>
        {
            events.Writer.TryWrite($"{sender}/{target}/{emoji}");
        });
        b.On<Guid>("UserVoted", voter => { events.Writer.TryWrite($"vote/{voter}"); });
        await Task.WhenAll(a.StartAsync(), b.StartAsync());
        await Assert.ThrowsAsync<HubException>(() => a.InvokeAsync("JoinTableGroup", id, "invalid"));
        await a.InvokeAsync("JoinTableGroup", id, alice.ParticipantToken);
        await b.InvokeAsync("JoinTableGroup", id, bob.Token);
        await Assert.ThrowsAsync<HubException>(() => b.InvokeAsync("JoinTableGroup", id, alice.ParticipantToken));

        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => a.InvokeAsync("ThrowEmoji", bob.ParticipantId, "⚾")));
        app.Clock.Advance(EmojiThrows.Interval);
        await a.InvokeAsync("ThrowEmoji", bob.ParticipantId, "🏀");
        app.Tables.StartSession(id, "Story");
        using var http = app.CreateClient();
        http.DefaultRequestHeaders.Add("X-Participant-Token", alice.ParticipantToken);
        using var vote = await http.PostAsJsonAsync($"api/tables/{id}/sessions/current/votes", new VoteRequest { Value = "5" });
        vote.EnsureSuccessStatusCode();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal($"{alice.ParticipantId}/{bob.ParticipantId}/⚾", await events.Reader.ReadAsync(timeout.Token));
        Assert.Equal($"{alice.ParticipantId}/{bob.ParticipantId}/🏀", await events.Reader.ReadAsync(timeout.Token));
        Assert.Equal($"vote/{alice.ParticipantId}", await events.Reader.ReadAsync(timeout.Token));
    }
}
