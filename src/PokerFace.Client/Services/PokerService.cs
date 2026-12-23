using PokerFace.Shared;

namespace PokerFace.Client.Services;

public class PokerService(HttpClient http)
{
    public string? ParticipantToken { get; private set; }
    public Guid? CurrentTableId { get; private set; }
    public Guid? CurrentParticipantId { get; private set; }

    private void SetParticipant(Guid tableId, Guid participantId, string token)
    {
        CurrentTableId = tableId;
        CurrentParticipantId = participantId;
        ParticipantToken = token;
    }

    public async Task<CreateTableResponse> CreateTable(CreateTableRequest request)
    {
        using var response = await http.PostAsJsonAsync("api/tables", request);
        var result = await ReadResponse<CreateTableResponse>(response);
        SetParticipant(result.TableId, result.ParticipantId, result.ParticipantToken);
        return result;
    }

    public async Task<JoinTableResponse> JoinTable(Guid tableId, JoinTableRequest request)
    {
        using var response = await http.PostAsJsonAsync($"api/tables/{tableId}/participants", request);
        var result = await ReadResponse<JoinTableResponse>(response);
        SetParticipant(result.TableId, result.ParticipantId, result.Token);
        return result;
    }

    private static async Task<T> ReadResponse<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>()
            ?? throw new InvalidDataException("Empty response from the poker API.");
    }

    private HttpRequestMessage TableRequest(Guid tableId, HttpMethod method, string path)
    {
        if (tableId != CurrentTableId || ParticipantToken == null)
            throw new InvalidOperationException("Join this table first.");

        var message = new HttpRequestMessage(method, $"api/tables/{tableId}{path}");
        message.Headers.Add("X-Participant-Token", ParticipantToken);
        return message;
    }

    public async Task<TableDto> GetTable(Guid tableId)
    {
        using var message = TableRequest(tableId, HttpMethod.Get, "");
        using var response = await http.SendAsync(message);
        return await ReadResponse<TableDto>(response);
    }

    private async Task Send(Guid tableId, HttpMethod method, string path, object? body = null)
    {
        using var message = TableRequest(tableId, method, path);
        if (body != null) message.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(message);
        response.EnsureSuccessStatusCode();
    }

    public Task UpdateParticipant(Guid tableId, string newName) =>
        Send(tableId, HttpMethod.Put, "/participants/me", new UpdateParticipantRequest { DisplayName = newName });

    public Task StartSession(Guid tableId, string? topic) =>
        Send(tableId, HttpMethod.Post, "/sessions", new StartSessionRequest { Topic = topic });

    public Task Revote(Guid tableId, Guid sessionId) =>
        Send(tableId, HttpMethod.Post, "/sessions", new StartSessionRequest { RevoteOf = sessionId });

    public Task Vote(Guid tableId, string value) =>
        Send(tableId, HttpMethod.Post, "/sessions/current/votes", new VoteRequest { Value = value });

    public Task EndSession(Guid tableId) =>
        Send(tableId, HttpMethod.Put, "/sessions/current/end");

    public async Task<AppStatsDto?> GetAppStatsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await http.GetFromJsonAsync<AppStatsDto>("api/stats", cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
