using PokerFace.Api.Services;
using PokerFace.Shared;

namespace PokerFace.Tests;

public class TableTests(TestApp app) : IClassFixture<TestApp>
{
    private ITableService Tables => app.Tables;

    [Fact]
    public void ConcurrentJoinsGiveVotersDistinctStableCharactersEvenWithObservers()
    {
        var host = app.CreateTable();
        var id = host.TableId;
        Parallel.For(0, 20, i => Tables.JoinTable(id, new() { DisplayName = $"Guest {i}", IsObserver = true }));
        Parallel.For(1, 16, i => Tables.JoinTable(id, new() { DisplayName = $"Player {i}" }));

        int[] Characters() => Tables.GetTable(id)!.Participants.Where(p => !p.IsObserver)
            .Select(p => p.AvatarId).ToArray();

        var original = Characters();
        Assert.Equal(Enumerable.Range(0, 16), original.Order());
        Tables.Connect(id, host.ParticipantToken, "old");
        Tables.StartSession(id, "Story");
        foreach (var voter in Tables.GetTable(id)!.Participants.Where(p => !p.IsObserver))
            Tables.Vote(id, voter.Id, "5");
        Tables.EndSession(id);
        Tables.Disconnect(id, host.ParticipantId, "old");
        Tables.Connect(id, host.ParticipantToken, "new");
        Tables.StartSession(id, "Next");
        Assert.Equal(original, Characters());
    }

    [Fact]
    public void RevoteRequiresDifferentCardsAndConcurrentRequestsCreateOnlyOneAttempt()
    {
        var host = app.CreateTable();
        var id = host.TableId;
        Tables.StartSession(id, null);
        Assert.Throws<InvalidOperationException>(() => Tables.EndSession(id));
        Tables.Vote(id, host.ParticipantId, "5");
        var single = Tables.EndSession(id);
        Assert.Throws<InvalidOperationException>(() => Tables.StartSession(id, null, single.Id));
        var guest = Tables.JoinTable(id, new() { DisplayName = "Bob" });
        Tables.StartSession(id, "Login");
        Tables.Vote(id, host.ParticipantId, "?");
        Tables.Vote(id, guest.ParticipantId, "8");
        var split = Tables.EndSession(id);
        Assert.True(split.CanRevote);
        var started = 0;
        Parallel.For(0, 8, _ =>
        {
            try
            {
                Tables.StartSession(id, null, split.Id);
                Interlocked.Increment(ref started);
            }
            catch (InvalidOperationException) { }
        });
        Assert.Equal(1, started);
        Assert.Equal(3, Tables.GetTable(id)!.TotalSessions);
    }

    [Fact]
    public void ADisconnectedVoterStillCountsUntilRemovedAndOldVotesCannotCoverAnotherSeat()
    {
        var host = app.CreateTable();
        var id = host.TableId;
        var bob = Tables.JoinTable(id, new() { DisplayName = "Bob" });
        Tables.Connect(id, bob.Token, "bob");
        Tables.StartSession(id, "Story");
        Tables.Vote(id, host.ParticipantId, "5");
        Tables.Disconnect(id, bob.ParticipantId, "bob");
        Assert.Throws<InvalidOperationException>(() => Tables.EndSession(id));
        Tables.Connect(id, bob.Token, "again");
        Tables.Vote(id, bob.ParticipantId, "8");
        Tables.Disconnect(id, bob.ParticipantId, "again");
        Tables.RemoveDisconnected(id, bob.ParticipantId, "again", out _);

        var late = Tables.JoinTable(id, new() { DisplayName = "Chris" });
        Tables.Connect(id, late.Token, "late");
        Assert.Throws<InvalidOperationException>(() => Tables.EndSession(id));
        Tables.Disconnect(id, late.ParticipantId, "late");
        Assert.Throws<InvalidOperationException>(() => Tables.EndSession(id));
        Tables.RemoveDisconnected(id, late.ParticipantId, "late", out _);
        Assert.False(Tables.EndSession(id).IsActive);
    }

    [Fact]
    public void BurstIsBoundedPerPlayerAndRecoversAfterInterval()
    {
        var alice = app.CreateTable();
        var id = alice.TableId;
        var bob = Tables.JoinTable(id, new() { DisplayName = "Bob" });
        Tables.Connect(id, alice.ParticipantToken, "a");
        Tables.Connect(id, bob.Token, "b");
        bool Throw() => Tables.TryThrowEmoji(id, alice.ParticipantId, "a", bob.ParticipantId, "⚾");

        int accepted = 0;
        Parallel.For(0, 1000, _ =>
        {
            if (Throw()) Interlocked.Increment(ref accepted);
        });
        Assert.Equal(1, accepted);
        Assert.True(Tables.TryThrowEmoji(id, bob.ParticipantId, "b", alice.ParticipantId, "🏀"));
        app.Clock.Advance(EmojiThrows.Interval - TimeSpan.FromTicks(1));
        Assert.False(Throw());
        app.Clock.Advance(TimeSpan.FromTicks(1));
        Assert.True(Throw());
    }

    [Fact]
    public void InvalidThrowsDoNotConsumeTheNextValidThrow()
    {
        var alice = app.CreateTable();
        var id = alice.TableId;
        var bob = Tables.JoinTable(id, new() { DisplayName = "Bob" });
        Tables.Connect(id, alice.ParticipantToken, "a");
        bool Throw(Guid target, string value = "⚾") =>
            Tables.TryThrowEmoji(id, alice.ParticipantId, "a", target, value);

        Assert.False(Throw(alice.ParticipantId));
        Assert.False(Throw(Guid.NewGuid()));
        Assert.False(Throw(bob.ParticipantId));
        Tables.Connect(id, bob.Token, "b");
        Assert.False(Throw(bob.ParticipantId, "unexpected"));
        Assert.False(Tables.TryThrowEmoji(id, alice.ParticipantId, "old", bob.ParticipantId, "⚾"));
        Tables.Disconnect(id, bob.ParticipantId, "b");
        Assert.False(Throw(bob.ParticipantId));
        Tables.Connect(id, bob.Token, "b2");
        Assert.True(Throw(bob.ParticipantId));
    }

    [Fact]
    public void OldDisconnectOrTimerCannotRemoveReconnectedLastPlayer()
    {
        var player = app.CreateTable();
        var id = player.TableId;
        var user = player.ParticipantId;
        Tables.Connect(id, player.ParticipantToken, "old");
        Assert.True(Tables.Disconnect(id, user, "old"));
        Tables.CleanupEmptyTables();
        Assert.Equal(user, Tables.Connect(id, player.ParticipantToken, "new"));
        Assert.False(Tables.Disconnect(id, user, "old"));
        Assert.True(Assert.Single(Tables.GetTable(id)!.Participants).IsConnected);
        Assert.True(Tables.Disconnect(id, user, "new"));
        Assert.False(Tables.RemoveDisconnected(id, user, "old", out _));
        Assert.True(Tables.RemoveDisconnected(id, user, "new", out _));
        Assert.Null(Tables.GetTable(id));
    }

    [Fact]
    public void ModeratorHandoverRevokesOriginalCredentials()
    {
        var alice = app.CreateTable();
        var id = alice.TableId;
        var bob = Tables.JoinTable(id, new() { DisplayName = "Bob" });
        Tables.Connect(id, alice.ParticipantToken, "a");
        Tables.Connect(id, bob.Token, "b");
        Assert.True(Tables.ValidateModerator(id, alice.ModeratorToken));
        Assert.True(Tables.Disconnect(id, alice.ParticipantId, "a"));
        Assert.True(Tables.RemoveDisconnected(id, alice.ParticipantId, "a", out var next));
        Assert.Equal(bob.ParticipantId, next?.Id);
        Assert.True(Tables.ValidateModerator(id, bob.Token));
        Assert.False(Tables.ValidateModerator(id, alice.ParticipantToken));
        Assert.False(Tables.ValidateModerator(id, alice.ModeratorToken));
    }

    [Fact]
    public void ConcurrentReadersSeeConsistentMaskedVotes()
    {
        var id = app.CreateTable().TableId;
        Tables.StartSession(id, "Story");
        Parallel.For(0, 40, i =>
        {
            var player = Tables.JoinTable(id, new() { DisplayName = $"Player {i}" });
            Tables.Vote(id, player.ParticipantId, "5");
            var snapshot = Tables.GetTable(id)!;
            var votes = snapshot.CurrentSession!.Votes;
            Assert.Equal(votes.Count, snapshot.Participants.Count(p => p.HasVoted));
            Assert.All(votes, vote => Assert.Null(vote.Value));
        });
        Assert.Throws<InvalidOperationException>(() => Tables.EndSession(id));
        Tables.Vote(id, Tables.GetTable(id)!.Participants.Single(p => p.IsModerator).Id, "8");
        Assert.Equal(41, Tables.EndSession(id).Votes.Count);
    }
}
