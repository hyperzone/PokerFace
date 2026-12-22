using Microsoft.AspNetCore.SignalR;
using PokerFace.Api.Services;

namespace PokerFace.Api.Hubs;

public class PokerHub(ITableService tables) : Hub
{
    private sealed record Membership(Guid TableId, Guid ParticipantId)
    {
        public string Group => TableId.ToString();
    }

    private Membership? Member => Context.Items.TryGetValue(nameof(Membership), out var value)
        ? value as Membership : null;

    public async Task JoinTableGroup(Guid tableId, string participantToken)
    {
        if (Member != null) throw new HubException("Already joined a table.");

        var id = tables.Connect(tableId, participantToken, Context.ConnectionId)
            ?? throw new HubException("Invalid table or participant.");
        var member = new Membership(tableId, id);
        Context.Items[nameof(Membership)] = member;
        await Groups.AddToGroupAsync(Context.ConnectionId, member.Group);
        await Clients.Group(member.Group).SendAsync("UserConnected", id);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Member is { } member && tables.Disconnect(member.TableId, member.ParticipantId, Context.ConnectionId))
        {
            var group = Clients.Group(member.Group);
            await group.SendAsync("UserDisconnected", member.ParticipantId);
            await Task.Delay(TimeSpan.FromSeconds(3));

            // Only the connection that started this timer may remove the participant.
            if (tables.RemoveDisconnected(member.TableId, member.ParticipantId, Context.ConnectionId, out var moderator))
            {
                await group.SendAsync("UserLeft", member.ParticipantId);
                if (moderator != null)
                    await group.SendAsync("ModeratorChanged", moderator.Id, moderator.DisplayName);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public Task ThrowEmoji(Guid targetId, string emoji)
    {
        if (Member is { } member &&
            tables.TryThrowEmoji(member.TableId, member.ParticipantId, Context.ConnectionId, targetId, emoji))
        {
            return Clients.Group(member.Group).SendAsync("EmojiThrown", member.ParticipantId, targetId, emoji);
        }

        return Task.CompletedTask;
    }
}
