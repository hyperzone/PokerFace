using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using PokerFace.Client.Components.Pages;
using PokerFace.Client.Services;
using PokerFace.Shared;

namespace PokerFace.Tests;

// The real Blazor client opens its own SignalR connection, so it needs a loopback URL.
public sealed class ComponentApi : TestApp
{
    public ComponentApi() => UseKestrel(0);
}

public class FrontendTests(ComponentApi api) : IClassFixture<ComponentApi>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private BunitContext Player()
    {
        var ctx = new BunitContext();
        var client = api.CreateClient();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ApiBaseUrl"] = client.BaseAddress!.AbsoluteUri
        }).Build();

        ctx.Services.AddSingleton<IConfiguration>(config);
        ctx.Services.AddSingleton(client);
        ctx.Services.AddScoped<PokerService>();
        ctx.Services.AddScoped<PokerRealTimeService>();
        ctx.SetRendererInfo(new RendererInfo("Server", true));
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        return ctx;
    }

    private static PokerService Service(BunitContext ctx) => ctx.Services.GetRequiredService<PokerService>();
    private static IRenderedComponent<Table> Open(BunitContext ctx, Guid id) =>
        ctx.Render<Table>(parameters => parameters.Add(t => t.TableId, id));

    // A SignalR notification can replace a button between lookup and dispatch.
    // Run both steps on the component dispatcher, as a single UI interaction.
    private static Task Click(IRenderedComponent<Table> page, string selector) =>
        page.InvokeAsync(() => page.Find(selector).ClickAsync());

    private static Task Vote(IRenderedComponent<Table> page, string value) =>
        page.InvokeAsync(() => page.FindAll(".perspective-card")
            .Single(button => button.TextContent.Trim() == value).ClickAsync());

    private static async Task<Guid> Create(BunitContext ctx) =>
        (await Service(ctx).CreateTable(new() { TableName = "Sprint", ModeratorName = "Alice" })).TableId;

    [Fact]
    public async Task HomeCreatesTableAfterCorrectingInvalidName()
    {
        await using var ctx = Player();
        var home = ctx.Render<Home>();
        await home.WaitForAssertionAsync(() => Assert.Contains("Tables Created", home.Markup), Timeout);
        await home.Find("input[placeholder='e.g. Sprint 24 Planning']").ChangeAsync("Sprint");
        await home.Find("input[placeholder='Enter your name']").ChangeAsync("  ");
        await home.Find("form").SubmitAsync();
        Assert.Contains("Unable to create", home.Find("[role=alert]").TextContent);
        Assert.Null(Service(ctx).CurrentTableId);
        await home.Find("input[placeholder='Enter your name']").ChangeAsync("Alice");
        await home.Find("form").SubmitAsync();
        var id = Assert.IsType<Guid>(Service(ctx).CurrentTableId);
        Assert.EndsWith($"/table/{id}", ctx.Services.GetRequiredService<NavigationManager>().Uri);
        Assert.True(Assert.Single(api.Tables.GetTable(id)!.Participants).IsModerator);
    }

    [Fact]
    public async Task HomeRejectsBadLinkThenAcceptsFullInviteWithTrailingSlashAndQuery()
    {
        await using var ctx = Player();
        var id = api.CreateTable().TableId;
        var home = ctx.Render<Home>();
        await home.WaitForAssertionAsync(() => Assert.Contains("Tables Created", home.Markup), Timeout);
        await home.Find("input[placeholder='Enter your name']").ChangeAsync("Bob");
        await home.Find(".switch button:last-child").ClickAsync();
        Assert.Equal("Bob", home.Find("input[placeholder='Enter your name']").GetAttribute("value"));
        const string link = "input[placeholder='Paste link or ID here']";
        await home.Find(link).ChangeAsync("not an invitation");
        await home.Find("form").SubmitAsync();
        Assert.Contains("Invalid table ID", home.Find("[role=alert]").TextContent);
        await home.Find(link).ChangeAsync($"https://localhost/table/{id}/?source=test");
        await home.Find("form").SubmitAsync();
        Assert.Equal(id, Service(ctx).CurrentTableId);
        Assert.EndsWith($"/table/{id}", ctx.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task InviteValidatesNameAndObserverHasNoSeatCardsOrModeratorActions()
    {
        await using var ctx = Player();
        var id = api.CreateTable().TableId;
        api.Tables.StartSession(id, "Story");
        var page = Open(ctx, id);
        await page.Find("form").SubmitAsync();
        Assert.Contains("Enter your name", page.Markup);
        await page.Find("input[placeholder]").ChangeAsync("Observer");
        await page.Find("#joinObserver").ChangeAsync(true);
        await page.Find("form").SubmitAsync();
        await page.WaitForElementAsync("[data-seat]", Timeout);
        Assert.Single(page.FindAll("[data-seat]"));
        Assert.Empty(page.FindAll(".perspective-card"));
        Assert.Contains("Voting in progress", page.Markup);
        Assert.DoesNotContain("Reveal cards", page.Markup);
        Assert.True(api.Tables.GetTable(id)!.Participants.Last().IsObserver);
    }

    [Fact]
    public async Task MissingTableShowsJoinErrorAndLeavesFormAvailable()
    {
        await using var ctx = Player();
        var page = Open(ctx, Guid.NewGuid());
        await page.Find("input[placeholder]").ChangeAsync("Bob");
        await page.Find("form").SubmitAsync();
        Assert.Contains("Unable to join", page.Markup);
        Assert.False(page.Find("button[type=submit]").HasAttribute("disabled"));
        Assert.Null(Service(ctx).ParticipantToken);
    }

    [Fact]
    public async Task ClipboardFailureAndRenameDoNotInterruptVoting()
    {
        await using var ctx = Player();
        var id = await Create(ctx);
        api.Tables.StartSession(id, "Story");
        ctx.JSInterop.SetupVoid("navigator.clipboard.writeText", _ => true)
            .SetException(new JSException("Clipboard permission denied"));
        var page = Open(ctx, id);
        await page.WaitForElementAsync(".perspective-card", Timeout);
        await Click(page, "header button");
        Assert.Contains("Could not copy", page.Find("[role=alert]").TextContent);
        await Click(page, "aside button");
        await page.Find("input[placeholder='Enter new name']").InputAsync("Alicia");
        await page.Find("#profile form").SubmitAsync();
        await page.WaitForAssertionAsync(() => Assert.Contains("Alicia", page.Find("header").TextContent), Timeout);
        Assert.Empty(page.FindAll("[role=alert]"));
        await Vote(page, "8");
        await page.WaitForElementAsync(".tiny.closed", Timeout);
        Assert.Null(Assert.Single(api.Tables.GetTable(id)!.CurrentSession!.Votes).Value);
    }

    [Fact]
    public async Task RoundKeepsLastVotePrivateUntilRevealAndShowsHistory()
    {
        await using var alice = Player();
        await using var bob = Player();
        var id = await Create(alice);
        var host = Open(alice, id);
        await host.WaitForElementAsync("[data-seat]", Timeout);
        await Service(bob).JoinTable(id, new() { DisplayName = "Bob" });
        var guest = Open(bob, id);
        await guest.WaitForElementAsync("[data-seat]", Timeout);
        await host.WaitForAssertionAsync(() => Assert.Equal(2, host.FindAll("[data-seat]").Count), Timeout);
        Assert.Empty(host.FindAll(".start input"));
        Assert.Empty(guest.FindAll(".title-toggle"));
        await Click(host, ".title-toggle");
        await host.Find(".start input").InputAsync("  Export CSV  ");
        await host.Find(".start").SubmitAsync();
        await host.WaitForAssertionAsync(() => Assert.Contains("Voting starting", host.Markup), Timeout);
        Assert.Empty(host.FindAll(".perspective-card"));
        await host.WaitForElementAsync(".perspective-card", Timeout);
        await guest.WaitForElementAsync(".perspective-card", Timeout);
        Assert.DoesNotContain("Reveal cards", guest.Markup);
        Assert.Contains("Export CSV", guest.Find(".story").TextContent);
        Assert.Contains("0 / 2 voted", host.Find(".progress").TextContent);
        Assert.DoesNotContain("Reveal cards", host.Markup);
        await Vote(guest, "5");
        await Vote(guest, "8");
        await host.WaitForElementAsync(".tiny.closed", Timeout);
        Assert.DoesNotContain("Reveal cards", host.Markup);
        await Vote(host, "8");
        await host.WaitForAssertionAsync(() => Assert.Equal(2, host.FindAll(".tiny.closed").Count), Timeout);
        Assert.Contains("2 / 2 voted", host.Find(".progress").TextContent);
        Assert.Equal("8", guest.Find(".perspective-card[aria-pressed=true]").TextContent.Trim());
        Assert.DoesNotContain("Vote Distribution", host.Markup);
        Assert.All(host.FindAll("[data-seat]"), seat => Assert.DoesNotContain("8", seat.TextContent));
        await Click(host, "main section button");
        await guest.WaitForAssertionAsync(() => Assert.Contains("Vote Distribution", guest.Markup), Timeout);
        await host.WaitForAssertionAsync(() => Assert.Contains("New round", host.Markup), Timeout);
        Assert.All(host.FindAll("[data-seat]"), seat => Assert.Contains("8", seat.TextContent));
        Assert.Contains("2 votes", guest.Markup);
        Assert.Contains("Unanimous", host.Find(".round").TextContent);
        Assert.Contains("Export CSV", host.Find("#history").TextContent);
        Assert.Contains("Round #1", host.Markup);
        alice.JSInterop.VerifyInvoke("pokerEffects.playTrumpet");
        Assert.Empty(guest.FindAll(".perspective-card"));
        Assert.Empty(guest.FindAll(".title-toggle"));
        Assert.Empty(host.FindAll(".start input"));
        await Click(host, ".title-toggle");
        await host.Find(".start input").InputAsync("Discard this");
        await Click(host, ".title-toggle");
        Assert.Empty(host.FindAll(".start input"));
        await host.Find(".start").SubmitAsync();
        await host.WaitForAssertionAsync(() =>
        {
            var next = api.Tables.GetTable(id)!.CurrentSession!;
            Assert.True(next.IsActive);
            Assert.True(string.IsNullOrEmpty(next.Topic));
        }, Timeout);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    public async Task ResultsKeepTheOriginalVoteCountUntilTheNextRound(bool guestLeaves, int nextVoters)
    {
        await using var alice = Player();
        await using var bob = Player();
        await using var chris = Player();
        var id = await Create(alice);
        var guest = await Service(bob).JoinTable(id, new() { DisplayName = "Bob" });
        api.Tables.StartSession(id, "Story");
        await Service(alice).Vote(id, "3");
        await Service(bob).Vote(id, "5");
        api.Tables.EndSession(id);

        var host = Open(alice, id);
        await host.WaitForElementAsync(".revote", Timeout);
        if (guestLeaves)
        {
            var other = Open(bob, id);
            await other.WaitForElementAsync($"[data-seat='{guest.ParticipantId}']", Timeout);
            await bob.DisposeComponentsAsync();
        }
        else
        {
            await Service(chris).JoinTable(id, new() { DisplayName = "Chris" });
        }

        await host.WaitForAssertionAsync(() => Assert.Equal(nextVoters, host.FindAll("[data-seat]").Count), Timeout);
        Assert.Contains("2 / 2 votes", host.Find(".progress").TextContent);
        var progress = host.Find(".progress progress");
        Assert.Equal("2", progress.GetAttribute("max"));
        Assert.Equal("2", progress.GetAttribute("value"));
        Assert.Equal("4", host.Find("section .average").TextContent.Trim());
        Assert.Equal(2, host.FindAll("#history .history-vote").Count);

        await host.Find(".start").SubmitAsync();
        await host.WaitForAssertionAsync(() =>
            Assert.Contains($"0 / {nextVoters} voted", host.Find(".progress").TextContent), Timeout);
        Assert.Empty(host.FindAll(".reveal"));
    }

    [Theory]
    [InlineData("coffee", "?", "-", "Range –")]
    [InlineData("coffee", "13", "13", "Range 13")]
    [InlineData("3", "5", "4", "Range 3–5")]
    public async Task ResultsExcludeSpecialCardsFromAverageAndRange(string first, string second, string average, string? range)
    {
        await using var ctx = Player();
        var id = await Create(ctx);
        var bob = api.Tables.JoinTable(id, new() { DisplayName = "Bob" });
        api.Tables.StartSession(id, "Story");
        await Service(ctx).Vote(id, first);
        api.Tables.Vote(id, bob.ParticipantId, second);
        api.Tables.EndSession(id);
        var page = Open(ctx, id);
        await page.WaitForElementAsync("section .average", Timeout);
        Assert.Equal(average, page.Find("section .average").TextContent.Trim());
        Assert.Equal(range, page.FindAll(".range").SingleOrDefault()?.TextContent);
        Assert.Equal(2, page.FindAll(".distribution progress").Count);
        Assert.Contains("Round #1", page.Markup);
        Assert.Contains("Vote Distribution", page.Markup);
    }

    [Fact]
    public async Task ThrowFailureDoesNotPreventTheNextVote()
    {
        await using var alice = Player();
        await using var bob = Player();
        var id = await Create(alice);
        api.Tables.StartSession(id, "Story");
        var guestId = (await Service(bob).JoinTable(id, new() { DisplayName = "Bob" })).ParticipantId;
        var host = Open(alice, id);
        var guest = Open(bob, id);
        await host.WaitForElementAsync(".perspective-card", Timeout);
        await guest.WaitForElementAsync(".perspective-card", Timeout);

        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bob.JSInterop.SetupVoid("pokerEffects.throwEmoji", _ =>
        {
            received.TrySetResult();
            return true;
        }).SetException(new JSException("Simulated failure"));
        await Click(host, "[data-seat].me .chip");
        Assert.Empty(host.FindAll(".emoji-menu-enter"));
        await Click(host, $"[data-seat='{guestId}'] .chip");
        Assert.Equal(EmojiThrows.Allowed, host.FindAll(".emoji-menu-enter button").Select(b => b.TextContent.Trim()));
        await Click(host, ".emoji-menu-enter button");
        await received.Task.WaitAsync(Timeout);
        Assert.Empty(host.FindAll(".emoji-menu-enter"));
        await Click(guest, ".perspective-card");
        await host.WaitForElementAsync(".tiny.closed", Timeout);
        Assert.Empty(guest.FindAll("[role=alert]"));
        bob.JSInterop.VerifyInvoke("pokerEffects.throwEmoji");
    }

    [Fact]
    public async Task ReconnectRestoresMissedRoundAndKeepsPlayerIdentity()
    {
        await using var ctx = Player();
        var id = await Create(ctx);
        var page = Open(ctx, id);
        await page.WaitForElementAsync("[data-seat]", Timeout);
        var realtime = ctx.Services.GetRequiredService<PokerRealTimeService>();
        var circuit = new PokerCircuitHandler(realtime);
        await circuit.OnConnectionDownAsync(null!, CancellationToken.None);
        api.Tables.StartSession(id, "Missed story");
        await circuit.OnConnectionUpAsync(null!, CancellationToken.None);
        await page.WaitForElementAsync(".perspective-card", Timeout);
        Assert.Contains("Missed story", page.Markup);
        Assert.DoesNotContain("Reveal cards", page.Markup);
        await Vote(page, "5");
        await page.WaitForElementAsync(".reveal", Timeout);
        Assert.Equal(Service(ctx).CurrentParticipantId, Assert.Single(api.Tables.GetTable(id)!.Participants).Id);
    }

    [Fact]
    public async Task ReconnectRecoversAttemptAndPreviousVotesOnUntitledStory()
    {
        await using var ctx = Player();
        var id = await Create(ctx);
        var bob = api.Tables.JoinTable(id, new() { DisplayName = "Bob" });
        api.Tables.StartSession(id, null);
        api.Tables.Vote(id, Service(ctx).CurrentParticipantId!.Value, "3");
        api.Tables.Vote(id, bob.ParticipantId, "5");
        var first = api.Tables.EndSession(id);
        var page = Open(ctx, id);
        await page.WaitForElementAsync(".revote", Timeout);
        var circuit = new PokerCircuitHandler(ctx.Services.GetRequiredService<PokerRealTimeService>());
        await circuit.OnConnectionDownAsync(null!, CancellationToken.None);
        api.Tables.StartSession(id, null, first.Id);
        await circuit.OnConnectionUpAsync(null!, CancellationToken.None);
        await page.WaitForElementAsync(".perspective-card", Timeout);
        Assert.Contains("Attempt 2", page.Find(".cap").TextContent);
        Assert.Contains("0 / 2 voted", page.Find(".progress").TextContent);
        Assert.Equal(2, page.FindAll("#history .history-vote").Count);
        Assert.Contains("Avg. 4", page.Find("#history").TextContent);
        Assert.Empty(page.FindAll(".revote"));
    }

    [Fact]
    public async Task LateJoinBlocksAStaleRevealUntilNewVoterPlays()
    {
        await using var ctx = Player();
        var id = await Create(ctx);
        api.Tables.StartSession(id, "Story");
        var page = Open(ctx, id);
        await page.WaitForElementAsync(".perspective-card", Timeout);
        await Vote(page, "5");
        await page.WaitForElementAsync(".reveal", Timeout);

        // Simulate a join committed before the moderator receives the SignalR notification.
        using var http = api.CreateClient();
        var bob = api.Tables.JoinTable(id, new() { DisplayName = "Bob" });
        await Click(page, ".reveal");
        await page.WaitForAssertionAsync(() => Assert.Contains("1 / 2 voted", page.Find(".progress").TextContent), Timeout);
        Assert.Empty(page.FindAll(".reveal"));
        Assert.Empty(page.FindAll(".tiny.shown"));
        Assert.True(api.Tables.GetTable(id)!.CurrentSession!.IsActive);

        http.DefaultRequestHeaders.Add("X-Participant-Token", bob.Token);
        using var result = await http.PostAsJsonAsync($"api/tables/{id}/sessions/current/votes", new VoteRequest { Value = "?" });
        result.EnsureSuccessStatusCode();
        await page.WaitForElementAsync(".reveal", Timeout);
    }

    [Fact]
    public async Task RejectedVoteIsReportedAndDoesNotShowSuccess()
    {
        await using var ctx = Player();
        var id = await Create(ctx);
        api.Tables.StartSession(id, "Story");
        var page = Open(ctx, id);
        await page.WaitForElementAsync(".perspective-card", Timeout);
        // Complete the vote on the server without notifying this page.
        api.Tables.Vote(id, Service(ctx).CurrentParticipantId!.Value, "3");
        api.Tables.EndSession(id);
        await Click(page, ".perspective-card");
        Assert.Contains("Your vote was not recorded", page.Find("[role=alert]").TextContent);
        Assert.Empty(page.FindAll(".tiny.closed"));
        Assert.Empty(page.FindAll(".perspective-card[aria-pressed=true]"));
    }

    [Fact]
    public async Task ReturningAfterRemovalOffersANewJoinAndRestoresTheSeat()
    {
        await using var ctx = Player();
        var id = api.CreateTable().TableId;
        var participant = await Service(ctx).JoinTable(id, new() { DisplayName = "Bob" });
        var page = Open(ctx, id);
        await page.WaitForElementAsync("[data-seat]", Timeout);
        var realtime = ctx.Services.GetRequiredService<PokerRealTimeService>();
        await realtime.DisconnectAsync();
        // Simulate the server expiring the seat without relying on a wall-clock delay.
        api.Tables.Connect(id, participant.Token, "expired");
        api.Tables.Disconnect(id, participant.ParticipantId, "expired");
        Assert.True(api.Tables.RemoveDisconnected(id, participant.ParticipantId, "expired", out _));
        await realtime.ReconnectAsync();
        await page.WaitForElementAsync("form", Timeout);
        Assert.Contains("Connection lost", page.Markup);
        Assert.Empty(page.FindAll("[data-seat]"));
        await page.Find("input[placeholder]").ChangeAsync("Bob");
        await page.Find("form").SubmitAsync();
        await page.WaitForElementAsync("[data-seat]", Timeout);
        Assert.NotEqual(participant.ParticipantId, Service(ctx).CurrentParticipantId);
        Assert.Equal(2, page.FindAll("[data-seat]").Count);
    }

    [Fact]
    public async Task ModeratorDepartureTransfersControlsToTheRemainingPlayer()
    {
        await using var host = Player();
        await using var guest = Player();
        var id = await Create(host);
        var moderator = Open(host, id);
        await moderator.WaitForElementAsync("[data-seat]", Timeout);
        await Service(guest).JoinTable(id, new() { DisplayName = "Bob" });
        var page = Open(guest, id);
        await page.WaitForElementAsync("[data-seat]", Timeout);
        Assert.DoesNotContain("Start round", page.Markup);
        await host.DisposeComponentsAsync();
        await page.WaitForAssertionAsync(() => Assert.Contains("Start round", page.Markup), Timeout);
        Assert.Single(page.FindAll("[data-seat]"));
        Assert.DoesNotContain("Alice", page.Markup);
    }
}
