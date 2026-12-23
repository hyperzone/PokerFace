using PokerFace.Shared;

namespace PokerFace.Client.Services;

// Each guest has its own participant token and hub connection, just like a browser.
public sealed class TableDemo(HttpClient http, ILoggerFactory logs) : IAsyncDisposable
{
    private static readonly string[] Names = ["Mia", "Leo", "Nina", "Tom", "Ari", "Liv", "Sam", "Zoe", "Max", "Ben", "Noa"];
    private static readonly string[] Estimates = ["3", "5", "8", "5", "5", "5", "3", "5", "8", "5", "5"];
    private readonly List<(PokerService Player, PokerRealTimeService Hub)> guests = [];
    public Guid TableId { get; private set; }

    public async Task SeatPlayers(PokerService host)
    {
        var table = await host.CreateTable(new() { TableName = "Sprint 24", ModeratorName = "Scout V" });
        TableId = table.TableId;
        var url = new Uri(http.BaseAddress!, "pokerhub").ToString();
        foreach (var name in Names)
        {
            var guest = new PokerService(http);
            var hub = new PokerRealTimeService(logs.CreateLogger<PokerRealTimeService>());
            guests.Add((guest, hub));
            var joined = await guest.JoinTable(TableId, new() { DisplayName = name });
            await hub.Connect(url, TableId, joined.Token);
        }
    }

    public async Task Play(SessionDto round, Guid host, CancellationToken token)
    {
        var splitVote = round.RoundNumber % 2 == 1 && round.AttemptNumber == 1;
        var order = guests.ToArray();
        Random.Shared.Shuffle(order);
        for (var i = 0; i < order.Length; i++)
        {
            // Vary the pace so the demo shows both pending and submitted votes.
            await Task.Delay(i switch { 0 => 1900, 5 => 2250, 10 => 3300, _ => 1200 }, token);
            var (player, hub) = order[i];
            await player.Vote(TableId, splitVote ? Estimates[i] : VoteValues.Five);
            token.ThrowIfCancellationRequested();
            if (i == 2) await hub.ThrowEmoji(order[7].Player.CurrentParticipantId!.Value, EmojiThrows.Allowed[0]);
            if (i == 6) await hub.ThrowEmoji(host, EmojiThrows.Allowed[1]);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(guests.Select(g => g.Hub.DisposeAsync().AsTask()));
        guests.Clear();
    }
}
