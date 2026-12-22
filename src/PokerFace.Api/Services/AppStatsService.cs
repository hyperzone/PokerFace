using System.Text.Json;
using PokerFace.Api.Models;

namespace PokerFace.Api.Services;

public class AppStatsService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly AppStats _stats = new();
    private readonly Lock _lock = new();
    private readonly ILogger<AppStatsService> _logger;

    public AppStatsService(IWebHostEnvironment env, ILogger<AppStatsService> logger)
    {
        _logger = logger;
        _filePath = Path.Combine(env.ContentRootPath, "App_Data", "stats.json");
        try
        {
            if (File.Exists(_filePath))
                _stats = JsonSerializer.Deserialize<AppStats>(File.ReadAllText(_filePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "Unable to read table statistics");
        }
    }

    private void SaveStats()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_stats, Options));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to persist table statistics");
        }
    }

    public void RecordJoin(int playerCount, bool createdTable = false)
    {
        lock (_lock)
        {
            if (createdTable) _stats.TotalTablesCreated++;
            _stats.TotalPlayersConnected++;
            _stats.MaxSimultaneousUsersAtTable = Math.Max(playerCount, _stats.MaxSimultaneousUsersAtTable);
            SaveStats();
        }
    }

    public void UpdateMaxSimultaneousUsers(int playerCount)
    {
        lock (_lock)
        {
            if (playerCount <= _stats.MaxSimultaneousUsersAtTable) return;
            _stats.MaxSimultaneousUsersAtTable = playerCount;
            SaveStats();
        }
    }

    public AppStats GetStats()
    {
        lock (_lock)
        {
            return new AppStats
            {
                TotalTablesCreated = _stats.TotalTablesCreated,
                TotalPlayersConnected = _stats.TotalPlayersConnected,
                MaxSimultaneousUsersAtTable = _stats.MaxSimultaneousUsersAtTable
            };
        }
    }
}
