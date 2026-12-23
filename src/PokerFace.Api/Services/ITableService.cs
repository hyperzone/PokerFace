using PokerFace.Shared;

namespace PokerFace.Api.Services;

public interface ITableService
{
    CreateTableResponse CreateTable(CreateTableRequest request);
    TableDto? GetTable(Guid tableId);
    JoinTableResponse JoinTable(Guid tableId, JoinTableRequest request);
    bool ValidateParticipant(Guid tableId, string token, out Guid participantId);
    bool ValidateModerator(Guid tableId, string token);

    SessionDto StartSession(Guid tableId, string? topic, Guid? revoteOf = null);
    void Vote(Guid tableId, Guid participantId, string value);
    SessionDto EndSession(Guid tableId);
    void UpdateParticipant(Guid tableId, Guid participantId, string displayName);

    Guid? Connect(Guid tableId, string token, string connectionId);
    bool Disconnect(Guid tableId, Guid participantId, string connectionId);
    bool RemoveDisconnected(Guid tableId, Guid participantId, string connectionId, out ParticipantDto? newModerator);
    bool TryThrowEmoji(Guid tableId, Guid senderId, string connectionId, Guid targetId, string emoji);

    void CleanupEmptyTables();
}
