using System;
using System.Collections.Generic;

namespace PokerFace.Api.Models;

public class Table
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string ModeratorToken { get; set; } = string.Empty; // Secret
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    
    public List<Participant> Participants { get; set; } = new();
    public List<Session> Sessions { get; set; } = new();
    
    public Session? CurrentSession => Sessions.LastOrDefault() is { IsActive: true } current ? current : null;
    public bool IsDeleted { get; set; }
}

public class Participant
{
    public int AvatarId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public bool IsModerator { get; set; }
    public bool IsObserver { get; set; }
    public string Token { get; set; } = ""; // Secret (Identity)
    public string? ConnectionId { get; set; }
    public long? LastThrowTimestamp { get; set; }
    public DateTime? DisconnectedAt { get; set; }
}

public class Session
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int Number { get; set; }
    public int RoundNumber { get; set; }
    public int AttemptNumber { get; set; }
    public bool CanRevote => !IsActive && EndedAt.HasValue && Votes.Count > 1 &&
        Votes.Any(v => v.Value != Votes[0].Value);
    public string? Topic { get; set; }
    public bool IsActive { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAt { get; set; }
    
    public List<Vote> Votes { get; set; } = new();
}

public class Vote
{
    public Guid ParticipantId { get; set; }
    public string ParticipantName { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
