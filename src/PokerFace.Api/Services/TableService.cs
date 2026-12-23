using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using PokerFace.Api.Models;
using PokerFace.Shared;

namespace PokerFace.Api.Services;

public class TableService(AppStatsService stats, TimeProvider clock) : ITableService
{
    private readonly ConcurrentDictionary<Guid, Table> _tables = new();

    private const int AvatarCount = 16;

    // Allocate under the table lock. When the catalogue is full, keep voters distinct first.
    private static int PickAvatar(Table table, bool observer)
    {
        var pool = Enumerable.Range(0, AvatarCount);
        var available = pool.Except(table.Participants.Select(p => p.AvatarId)).ToArray();
        if (available.Length == 0 && !observer)
            available = pool.Except(table.Participants.Where(p => !p.IsObserver).Select(p => p.AvatarId)).ToArray();

        return available.Length == 0 ? Random.Shared.Next(AvatarCount) : available[Random.Shared.Next(available.Length)];
    }

    public CreateTableResponse CreateTable(CreateTableRequest request)
    {
        var table = new Table
        {
            Name = request.TableName,
            ModeratorToken = GenerateToken()
        };

        var moderator = new Participant
        {
            Name = request.ModeratorName,
            AvatarId = PickAvatar(table, request.IsObserver),
            IsModerator = true,
            IsObserver = request.IsObserver,
            Token = GenerateToken()
        };

        table.Participants.Add(moderator);
        _tables[table.Id] = table;

        stats.RecordJoin(1, createdTable: true);

        return new CreateTableResponse
        {
            TableId = table.Id,
            TableName = table.Name,
            ModeratorToken = table.ModeratorToken,
            ParticipantToken = moderator.Token,
            ParticipantId = moderator.Id
        };
    }

    public TableDto? GetTable(Guid tableId)
    {
        if (!_tables.TryGetValue(tableId, out var table)) return null;
        lock (table)
        {
            if (table.IsDeleted) return null;
            var current = table.CurrentSession;
            var previous = table.Sessions.Where(s => s.EndedAt.HasValue)
                .Reverse().Select(MapSessionToDto).ToList();
            var voters = current?.Votes.Select(v => v.ParticipantId).ToHashSet();
            return new TableDto
            {
                TableId = table.Id,
                TableName = table.Name,
                CreatedAt = table.CreatedAt,
                TotalSessions = table.Sessions.Count,
                PreviousSessions = previous,
                CurrentSession = current == null ? previous.FirstOrDefault() : MapSessionToDto(current),
                Participants = table.Participants.Select(p => MapParticipant(p, voters?.Contains(p.Id) == true)).ToList()
            };
        }
    }

    public JoinTableResponse JoinTable(Guid tableId, JoinTableRequest request)
    {
        if (!_tables.TryGetValue(tableId, out var table))
        {
            throw new KeyNotFoundException("Table not found");
        }

        var participant = new Participant
        {
            Name = request.DisplayName,
            IsObserver = request.IsObserver,
            Token = GenerateToken(),
            IsModerator = false
        };

        int playerCount;
        lock (table)
        {
            if (table.IsDeleted) throw new KeyNotFoundException("Table not found");
            participant.AvatarId = PickAvatar(table, request.IsObserver);
            table.Participants.Add(participant);

            playerCount = table.Participants.Count(p => p.DisconnectedAt == null);
        }

        stats.RecordJoin(playerCount);
        return new JoinTableResponse
        {
            ParticipantId = participant.Id,
            AvatarId = participant.AvatarId,
            Token = participant.Token,
            TableId = table.Id,
            TableName = table.Name,
            IsModerator = false
        };
    }

    public bool ValidateParticipant(Guid tableId, string token, out Guid participantId)
    {
        participantId = default;
        if (!_tables.TryGetValue(tableId, out var table)) return false;
        lock (table)
        {
            var participant = table.Participants.Find(p => p.Token == token);
            if (table.IsDeleted || participant == null) return false;
            participantId = participant.Id;
            return true;
        }
    }

    public bool ValidateModerator(Guid tableId, string token)
    {
        if (!_tables.TryGetValue(tableId, out var table)) return false;
        lock (table)
        {
            return !table.IsDeleted && !string.IsNullOrEmpty(token) &&
                (table.ModeratorToken == token || table.Participants.Exists(p => p.IsModerator && p.Token == token));
        }
    }

    public SessionDto StartSession(Guid tableId, string? topic, Guid? revoteOf = null)
    {
        if (!_tables.TryGetValue(tableId, out var table)) throw new KeyNotFoundException("Table not found");

        lock (table)
        {
            if (table.IsDeleted) throw new KeyNotFoundException("Table not found");
            if (table.CurrentSession != null)
            {
                throw new InvalidOperationException("Session already active");
            }

            var last = table.Sessions.LastOrDefault();
            if (revoteOf.HasValue && (last == null || last.Id != revoteOf || !last.CanRevote))
                throw new InvalidOperationException("Only the latest split vote can be repeated.");

            // Keep the session sequence monotonic for real-time updates, even on a revote.
            var session = new Session
            {
                Number = table.Sessions.Count + 1,
                RoundNumber = revoteOf.HasValue ? last!.RoundNumber : (last?.RoundNumber ?? 0) + 1,
                AttemptNumber = revoteOf.HasValue ? last!.AttemptNumber + 1 : 1,
                Topic = revoteOf.HasValue ? last!.Topic : topic,
                IsActive = true
            };
            table.Sessions.Add(session);
            return MapSessionToDto(session);
        }
    }

    public void Vote(Guid tableId, Guid participantId, string value)
    {
        if (!_tables.TryGetValue(tableId, out var table)) throw new KeyNotFoundException("Table not found");

        lock (table)
        {
            if (table.IsDeleted) throw new KeyNotFoundException("Table not found");
            var session = table.CurrentSession;
            if (session == null) throw new InvalidOperationException("No active session");

            var participant = table.Participants.Find(p => p.Id == participantId)
                ?? throw new KeyNotFoundException("Participant not found");
            if (participant.IsObserver) throw new InvalidOperationException("Observers cannot vote");
            if (!VoteValues.UpdateAll.Contains(value)) throw new InvalidOperationException("Invalid vote");

            var existingVote = session.Votes.FirstOrDefault(v => v.ParticipantId == participantId);
            if (existingVote != null)
            {
                existingVote.ParticipantName = participant.Name;
                existingVote.Value = value;
                existingVote.Timestamp = DateTime.UtcNow;
            }
            else
            {
                session.Votes.Add(new Vote { ParticipantId = participantId, ParticipantName = participant.Name, Value = value });
            }
        }
    }

    public SessionDto EndSession(Guid tableId)
    {
        if (!_tables.TryGetValue(tableId, out var table)) throw new KeyNotFoundException("Table not found");

        lock (table)
        {
            if (table.IsDeleted) throw new KeyNotFoundException("Table not found");
            var session = table.CurrentSession;
            if (session == null) throw new InvalidOperationException("No active session");

            // Check the current seats under the same lock as joins, votes and departures.
            var voted = session.Votes.Select(v => v.ParticipantId).ToHashSet();
            if (!table.Participants.Exists(p => !p.IsObserver) ||
                table.Participants.Exists(p => !p.IsObserver && !voted.Contains(p.Id)))
                throw new InvalidOperationException("Waiting for all voters to play a card.");

            session.IsActive = false;
            session.EndedAt = DateTime.UtcNow;

            return MapSessionToDto(session);
        }
    }

    public void UpdateParticipant(Guid tableId, Guid participantId, string displayName)
    {
        if (!_tables.TryGetValue(tableId, out var table)) throw new KeyNotFoundException("Table not found");

        lock (table)
        {
            var participant = table.Participants.Find(p => p.Id == participantId)
                ?? throw new KeyNotFoundException("Participant not found");
            participant.Name = displayName;
        }
    }

    public Guid? Connect(Guid tableId, string token, string connectionId)
    {
        if (!_tables.TryGetValue(tableId, out var table)) return null;
        lock (table)
        {
            var p = table.Participants.Find(p => p.Token == token);
            if (table.IsDeleted || p == null) return null;
            p.ConnectionId = connectionId;
            p.DisconnectedAt = null;
            stats.UpdateMaxSimultaneousUsers(table.Participants.Count(x => x.DisconnectedAt == null));
            return p.Id;
        }
    }

    public bool Disconnect(Guid tableId, Guid participantId, string connectionId)
    {
        if (!_tables.TryGetValue(tableId, out var table)) return false;
        lock (table)
        {
            var p = table.Participants.Find(p => p.Id == participantId);
            if (p == null || p.ConnectionId != connectionId || p.DisconnectedAt != null) return false;
            p.DisconnectedAt = clock.GetUtcNow().UtcDateTime;
            return true;
        }
    }

    public bool RemoveDisconnected(Guid tableId, Guid participantId, string connectionId, out ParticipantDto? newModerator)
    {
        newModerator = null;
        if (!_tables.TryGetValue(tableId, out var table)) return false;
        lock (table)
        {
            var p = table.Participants.Find(p => p.Id == participantId);
            if (p == null || p.ConnectionId != connectionId || p.DisconnectedAt == null) return false;
            table.Participants.Remove(p);

            if (table.Participants.Count == 0)
            {
                DeleteTable(table);
            }
            else if (p.IsModerator)
            {
                // Invalidate the original creator's credentials on handover.
                table.ModeratorToken = GenerateToken();
                var candidates = table.Participants.Where(x => x.DisconnectedAt == null).ToList();
                if (candidates.Count == 0) candidates = table.Participants;
                var next = candidates[Random.Shared.Next(candidates.Count)];
                next.IsModerator = true;
                newModerator = MapParticipant(next, table.CurrentSession?.Votes.Any(v => v.ParticipantId == next.Id) == true);
            }

            return true;
        }
    }

    public bool TryThrowEmoji(Guid tableId, Guid senderId, string connectionId, Guid targetId, string emoji)
    {
        if (targetId == senderId || !EmojiThrows.Allowed.Contains(emoji) ||
            !_tables.TryGetValue(tableId, out var table)) return false;

        lock (table)
        {
            var sender = table.Participants.Find(p => p.Id == senderId);
            if (sender == null || sender.ConnectionId != connectionId || sender.DisconnectedAt != null) return false;
            var now = clock.GetTimestamp();
            if (sender.LastThrowTimestamp is long last && clock.GetElapsedTime(last, now) < EmojiThrows.Interval)
                return false;
            if (!table.Participants.Exists(p => p.Id == targetId && !p.IsObserver &&
                p.ConnectionId != null && p.DisconnectedAt == null)) return false;

            sender.LastThrowTimestamp = now;
            return true;
        }
    }

    private static ParticipantDto MapParticipant(Participant participant, bool hasVoted) => new()
    {
        Id = participant.Id,
        DisplayName = participant.Name,
        AvatarId = participant.AvatarId,
        IsModerator = participant.IsModerator,
        IsObserver = participant.IsObserver,
        IsConnected = participant.DisconnectedAt == null,
        HasVoted = hasVoted
    };

    private static SessionDto MapSessionToDto(Session session)
    {
        return new SessionDto
        {
            Id = session.Id,
            SessionNumber = session.Number,
            RoundNumber = session.RoundNumber,
            AttemptNumber = session.AttemptNumber,
            CanRevote = session.CanRevote,
            Topic = session.Topic,
            IsActive = session.IsActive,
            StartedAt = session.StartedAt,
            EndedAt = session.EndedAt,
            Votes = session.Votes.Select(v => new VoteDto
            {
                ParticipantId = v.ParticipantId,
                ParticipantName = v.ParticipantName,
                Value = session.IsActive ? null : v.Value
            }).ToList()
        };
    }

    private static string GenerateToken() =>
        Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public void CleanupEmptyTables()
    {
        foreach (var table in _tables.Values)
        {
            lock (table)
            {
                // Disconnected participants own a grace period managed by PokerHub.
                if (table.Participants.Count == 0) DeleteTable(table);
            }
        }
    }

    private void DeleteTable(Table table)
    {
        table.IsDeleted = true;
        _tables.TryRemove(table.Id, out _);
    }
}
