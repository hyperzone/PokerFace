using System.Text.Json;
using PokerFace.Api.Models;

namespace PokerFace.Api.Services;

public class AppStatsService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _filePath;
    private readonly AppStats _stats = new();
    private bool _loaded;
    private bool _pendingSave;
    private readonly Lock _lock = new();
    private readonly ILogger<AppStatsService> _logger;

    public AppStatsService(IWebHostEnvironment env, IConfiguration configuration, ILogger<AppStatsService> logger)
    {
        _logger = logger;
        var directory = configuration["StatsDirectory"];
        var root = string.IsNullOrWhiteSpace(directory) ? "App_Data" : directory;
        _filePath = Path.Combine(Path.GetFullPath(root, env.ContentRootPath), "stats.json");
    }

    // Until the first successful read, _stats holds only new joins. Never
    // replace an unreadable history with those partial counters.
    private bool TryLoad()
    {
        if (_loaded) return true;
        try
        {
            var saved = JsonSerializer.Deserialize<AppStats>(File.ReadAllText(_filePath), Options)
                ?? throw new JsonException("Missing statistics.");
            _stats.TotalTablesCreated += saved.TotalTablesCreated;
            _stats.TotalPlayersConnected += saved.TotalPlayersConnected;
            _stats.MaxSimultaneousUsersAtTable = Math.Max(saved.MaxSimultaneousUsersAtTable, _stats.MaxSimultaneousUsersAtTable);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A new installation starts with no history.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Unable to read table statistics from {Path}", _filePath);
            return false;
        }
        _loaded = true;
        return true;
    }

    private void SaveStats()
    {
        _pendingSave = true;
        if (!TryLoad()) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_stats, Options));
            File.Move(temp, _filePath, overwrite: true);
            _pendingSave = false;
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

    public AppStats? GetStats()
    {
        lock (_lock)
        {
            if (!TryLoad()) return null;
            if (_pendingSave) SaveStats();
            return new AppStats
            {
                TotalTablesCreated = _stats.TotalTablesCreated,
                TotalPlayersConnected = _stats.TotalPlayersConnected,
                MaxSimultaneousUsersAtTable = _stats.MaxSimultaneousUsersAtTable
            };
        }
    }
}
