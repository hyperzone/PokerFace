using Microsoft.AspNetCore.SignalR.Client;
using PokerFace.Shared;

namespace PokerFace.Client.Services;

public class PokerRealTimeService(ILogger<PokerRealTimeService> logger) : IAsyncDisposable
{
    private HubConnection? _hubConnection;
    private record Membership(string HubUrl, Guid TableId, string Token);
    private Membership? _membership;

    public event Func<Guid, string, bool, int, Task>? OnUserJoined;
    public event Func<Guid, Task>? OnUserConnected;
    public event Func<Guid, Task>? OnUserDisconnected;
    public event Func<Guid, Task>? OnUserLeft;
    public event Func<Guid, string, Task>? OnModeratorChanged;
    public event Func<Guid, string, Task>? OnUserUpdated;
    public event Func<Guid, Task>? OnUserVoted;
    public event Func<SessionDto, Task>? OnSessionStarted;
    public event Func<SessionDto, Task>? OnSessionEnded;
    public event Func<Guid, Guid, string, Task>? OnEmojiThrown;
    public event Func<Task>? OnRejoined;
    public event Func<Task>? OnConnectionLost;

    public async Task Connect(string hubUrl, Guid tableId, string token)
    {
        await DisconnectAsync();
        _membership = new Membership(hubUrl, tableId, token);
        var connection = new HubConnectionBuilder()
            .WithUrl(hubUrl)
            .WithAutomaticReconnect()
            .Build();
        _hubConnection = connection;

        connection.On<Guid, string, bool, int>("UserJoined", (id, name, observer, avatarId) => OnUserJoined?.Invoke(id, name, observer, avatarId) ?? Task.CompletedTask);
        connection.On<Guid, string>("UserUpdated", (id, name) => OnUserUpdated?.Invoke(id, name) ?? Task.CompletedTask);
        connection.On<Guid>("UserConnected", id => OnUserConnected?.Invoke(id) ?? Task.CompletedTask);
        connection.On<Guid>("UserDisconnected", id => OnUserDisconnected?.Invoke(id) ?? Task.CompletedTask);
        connection.On<Guid>("UserLeft", id => OnUserLeft?.Invoke(id) ?? Task.CompletedTask);
        connection.On<Guid, string>("ModeratorChanged", (id, name) => OnModeratorChanged?.Invoke(id, name) ?? Task.CompletedTask);
        connection.On<Guid>("UserVoted", id => OnUserVoted?.Invoke(id) ?? Task.CompletedTask);
        connection.On<SessionDto>("SessionStarted", session => OnSessionStarted?.Invoke(session) ?? Task.CompletedTask);
        connection.On<SessionDto>("SessionEnded", session => OnSessionEnded?.Invoke(session) ?? Task.CompletedTask);
        connection.On<Guid, Guid, string>("EmojiThrown", (sender, target, emoji) => OnEmojiThrown?.Invoke(sender, target, emoji) ?? Task.CompletedTask);

        connection.Reconnected += async _ =>
        {
            if (_hubConnection != connection) return;
            try
            {
                await connection.InvokeAsync("JoinTableGroup", tableId, token);
                if (OnRejoined != null) await OnRejoined();
            }
            catch (Exception ex)
            {
                await ReportConnectionLost(connection, ex);
            }
        };
        connection.Closed += ex => ReportConnectionLost(connection, ex);
        await connection.StartAsync();
        await connection.InvokeAsync("JoinTableGroup", tableId, token);
    }

    private async Task ReportConnectionLost(HubConnection? connection, Exception? ex)
    {
        if (_hubConnection != connection || _membership == null) return;
        logger.LogWarning(ex, "Lost the connection to the poker table");
        if (OnConnectionLost != null) await OnConnectionLost();
    }

    public async Task DisconnectAsync()
    {
        var connection = Interlocked.Exchange(ref _hubConnection, null);
        if (connection != null) await connection.DisposeAsync();
    }

    public async Task ReconnectAsync()
    {
        if (_membership is not { } member) return;
        try
        {
            await Connect(member.HubUrl, member.TableId, member.Token);
            if (OnRejoined != null) await OnRejoined();
        }
        catch (Exception ex)
        {
            await ReportConnectionLost(_hubConnection, ex);
        }
    }

    public async Task ThrowEmoji(Guid targetId, string emoji)
    {
        if (_hubConnection is not { State: HubConnectionState.Connected } connection) return;
        try
        {
            await connection.InvokeAsync("ThrowEmoji", targetId, emoji);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or
            IOException or HttpRequestException or Microsoft.AspNetCore.SignalR.HubException ||
            connection.State != HubConnectionState.Connected)
        {
            logger.LogDebug(ex, "Dropped a throw during a connection interruption");
        }
    }

    public async ValueTask DisposeAsync()
    {
        _membership = null;
        await DisconnectAsync();
    }
}
