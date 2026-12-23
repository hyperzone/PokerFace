using System.Text.Json.Serialization;

namespace PokerFace.Api.Models;

public class AppStats
{
    [JsonRequired] public int TotalTablesCreated { get; set; }
    [JsonRequired] public int TotalPlayersConnected { get; set; }
    [JsonRequired] public int MaxSimultaneousUsersAtTable { get; set; }
}
