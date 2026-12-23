using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using PokerFace.Client.Services;
using PokerFace.Shared;

namespace PokerFace.Client.Components.Pages;

public partial class Table
{
    [Parameter] public Guid TableId { get; set; }

    [Parameter] public TableDemo? Demo { get; set; }
    private TaskCompletionSource? autoPaused;
    private bool autoplay => autoPaused == null;
    private string StartLabel => (Demo, session) switch
    {
        (null, null) => "Start round",
        (null, _) => "New round",
        (_, null) => "Start demo",
        _ => session.RoundNumber % 2 == 1 ? "Next round" : "Play again"
    };
    private CancellationTokenSource? demoPhase;

    private bool needsToJoin;
    private bool isLoading = true;
    private JoinTableRequest joinModel = new();
    private bool isBusy;
    private string? errorMessage;

    private TableDto? table;
    private SessionDto? session;
    private ParticipantDto? me;
    private bool isModerator => me?.IsModerator == true;
    private bool isObserver => me?.IsObserver != false;
    private string? myVote;
    private bool soundEnabled = true;
    private bool motionEnabled = true;
    private bool isProcessingAction;
    private bool isVoting;
    private bool isCountingDown;
    private int countdownValue;
    private string countdownLabel = "";
    private Guid? emojiMenuTargetId;
    private ElementReference emojiLayer;
    private long? lastThrow;
    private bool sendingThrow;
    private Task currentThrow = Task.CompletedTask;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? soundCts;

    protected override async Task OnInitializedAsync()
    {
        if (PokerService.CurrentTableId != TableId || PokerService.ParticipantToken == null)
        {
            needsToJoin = true;
            isLoading = false;
            return;
        }
        await LoadTable();
    }

    private async Task HandleJoin()
    {
        if (isBusy) return;
        if (string.IsNullOrWhiteSpace(joinModel.DisplayName))
        {
            errorMessage = "Enter your name to join.";
            return;
        }
        isBusy = true;
        errorMessage = null;
        try
        {
            await PokerService.JoinTable(TableId, joinModel);
            if (lifetime.IsCancellationRequested) return;
            needsToJoin = false;
            isLoading = true;
            await LoadTable();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Unable to join table {TableId}", TableId);
            errorMessage = "Unable to join. Check the invitation link and try again.";
        }
        finally
        {
            isBusy = false;
        }
    }

    private async Task LoadTable()
    {
        Unsubscribe();
        RealTime.OnUserJoined += HandleUserJoined;
        RealTime.OnUserUpdated += HandleUserUpdated;
        RealTime.OnUserVoted += HandleUserVoted;
        RealTime.OnSessionStarted += HandleSessionStarted;
        RealTime.OnSessionEnded += HandleSessionEnded;
        RealTime.OnUserConnected += HandleUserConnected;
        RealTime.OnUserDisconnected += HandleUserDisconnected;
        RealTime.OnUserLeft += HandleUserLeft;
        RealTime.OnModeratorChanged += HandleModeratorChanged;
        RealTime.OnEmojiThrown += HandleEmojiThrown;
        RealTime.OnRejoined += RefreshTable;
        RealTime.OnConnectionLost += HandleConnectionLost;

        try
        {
            var api = new Uri(Configuration["ApiBaseUrl"] ?? "https://localhost:5001/");
            await RealTime.Connect(new Uri(api, "pokerhub").ToString(), TableId, PokerService.ParticipantToken!);
            await RefreshTable();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Unable to load table {TableId}", TableId);
            await HandleConnectionLost();
        }
        finally
        {
            isLoading = false;
        }
    }

    private Task RefreshTable() => InvokeAsync(async () =>
    {
        var snapshot = await PokerService.GetTable(TableId);
        if (lifetime.IsCancellationRequested) return;
        var participant = snapshot.Participants.First(p => p.Id == PokerService.CurrentParticipantId);
        if (session?.Id != snapshot.CurrentSession?.Id || !participant.HasVoted) myVote = null;
        table = snapshot;
        me = participant;
        session = table.CurrentSession;
        errorMessage = null;
        CheckAllVoted();
        StateHasChanged();
    });

    private Task HandleConnectionLost() => InvokeAsync(() =>
    {
        if (lifetime.IsCancellationRequested) return;
        StopDemoPhase();
        StopBeepLoop();
        table = null;
        me = null;
        needsToJoin = true;
        showRenameModal = false;
        CloseEmojiMenu();
        errorMessage = "Connection lost. Join again to continue.";
        StateHasChanged();
    });

    private Task UpdateTable(Action<TableDto> update) => InvokeAsync(() =>
    {
        if (lifetime.IsCancellationRequested || table == null) return;
        update(table);
        CheckAllVoted();
        StateHasChanged();
    });

    private Task HandleUserJoined(Guid id, string name, bool observer, int avatarId) => UpdateTable(t =>
    {
        if (!t.Participants.Exists(p => p.Id == id))
            t.Participants.Add(new ParticipantDto { Id = id, DisplayName = name, AvatarId = avatarId, IsConnected = true, IsObserver = observer });
    });

    private Task UpdateParticipant(Guid id, Action<ParticipantDto> update) => UpdateTable(t =>
    {
        if (t.Participants.Find(p => p.Id == id) is { } participant) update(participant);
    });

    private Task HandleUserUpdated(Guid id, string name) => UpdateParticipant(id, p => p.DisplayName = name);
    private Task HandleUserVoted(Guid id) => UpdateParticipant(id, p => p.HasVoted = true);
    private Task HandleUserConnected(Guid id) => UpdateParticipant(id, p => p.IsConnected = true);
    private Task HandleUserDisconnected(Guid id) => UpdateParticipant(id, p => p.IsConnected = false);
    private Task HandleUserLeft(Guid id) => UpdateTable(t => t.Participants.RemoveAll(p => p.Id == id));

    private Task HandleModeratorChanged(Guid id, string name) => UpdateTable(t =>
    {
        foreach (var p in t.Participants) p.IsModerator = p.Id == id;
    });

    private bool AllVoted => session?.IsActive == true && table != null &&
        table.Participants.Exists(p => !p.IsObserver) &&
        !table.Participants.Exists(p => !p.IsObserver && !p.HasVoted);

    private void CheckAllVoted()
    {
        if (!AllVoted)
        {
            StopBeepLoop();
            return;
        }

        if (soundCts != null) return;
        soundCts = new CancellationTokenSource();
        _ = BeepLoop(soundCts.Token);
    }

    private async Task BeepLoop(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            do
            {
                await PlayEffect("playDing");
                if (Demo != null) break;
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void StopBeepLoop()
    {
        soundCts?.Cancel();
        soundCts?.Dispose();
        soundCts = null;
    }

    private Task HandleSessionStarted(SessionDto round) => ChangeRound(round, "Voting starting...");
    private Task HandleSessionEnded(SessionDto round) => ChangeRound(round, "Revealing votes...");

    private Task ChangeRound(SessionDto round, string label) => InvokeAsync(async () =>
    {
        if (lifetime.IsCancellationRequested || table == null ||
            session?.SessionNumber > round.SessionNumber ||
            (session?.Id == round.Id && (!session.IsActive || round.IsActive))) return;

        StopDemoPhase();
        StopBeepLoop();
        CloseEmojiMenu();
        isCountingDown = true;
        countdownLabel = label;
        var token = lifetime.Token;
        var originalTable = table;
        try
        {
            for (countdownValue = 3; countdownValue > 0; countdownValue--)
            {
                StateHasChanged();
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        finally { isCountingDown = false; }

        if (table != originalTable || token.IsCancellationRequested) return;
        session = round;
        table.CurrentSession = round;
        myVote = null;
        foreach (var p in table.Participants) p.HasVoted = false;
        if (!round.IsActive && !table.PreviousSessions.Exists(s => s.Id == round.Id))
        {
            table.PreviousSessions.Insert(0, round);
            if (IsUnanimous(round))
                await PlayEffect("playTrumpet");
        }
        StateHasChanged();
        if (Demo != null && !token.IsCancellationRequested)
        {
            demoPhase = CancellationTokenSource.CreateLinkedTokenSource(token);
            _ = RunDemoPhase(round, demoPhase.Token);
        }
    });

    private void ToggleAutoplay()
    {
        var paused = autoPaused;
        autoPaused = paused == null ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        paused?.TrySetResult();
    }

    private async Task WaitForAutoplay(CancellationToken token)
    {
        while (autoPaused != null) await autoPaused.Task.WaitAsync(token);
        token.ThrowIfCancellationRequested();
    }

    private void StopDemoPhase()
    {
        demoPhase?.Cancel();
        demoPhase?.Dispose();
        demoPhase = null;
    }

    private async Task RunDemoPhase(SessionDto round, CancellationToken token)
    {
        try
        {
            if (round.IsActive)
            {
                await Demo!.Play(round, me!.Id, token);
                await WaitForAutoplay(token);
                if (myVote == null && !isVoting)
                {
                    await CastVote(VoteValues.Five);
                    StateHasChanged();
                }
                await Task.Delay(3500, token);
                await WaitForAutoplay(token);
                if (myVote != null && !isVoting) await EndSession();
            }
            else if (round.RoundNumber % 2 == 1)
            {
                await Task.Delay(7000, token);
                await WaitForAutoplay(token);
                await StartSession();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Logger.LogWarning(ex, "Simulation interrupted");
            errorMessage = "The demo was interrupted. Reload to try again.";
            StateHasChanged();
        }
    }

    private Task HandleEmojiThrown(Guid senderId, Guid targetId, string emoji) => InvokeAsync(() =>
    {
        // A slow browser must not queue cosmetic effects ahead of votes.
        if (currentThrow.IsCompleted && !isCountingDown && !isLoading)
            currentThrow = PlayEffect("throwEmoji", emojiLayer, senderId, targetId, emoji, soundEnabled);
    });

    private async Task PlayEffect(string effect, params object[] args)
    {
        if (lifetime.IsCancellationRequested || table == null || (!soundEnabled && effect != "throwEmoji")) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            await JSRuntime.InvokeVoidAsync($"pokerEffects.{effect}", timeout.Token, args);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Skipped unavailable browser effect {Effect}", effect);
        }
    }

    private void CloseEmojiMenu() => emojiMenuTargetId = null;
    private void HandleGameKey(KeyboardEventArgs e)
    {
        if (e.Key == "Escape") CloseEmojiMenu();
    }

    private void ToggleEmojiMenu(Guid targetId)
    {
        if (targetId != me?.Id) emojiMenuTargetId = emojiMenuTargetId == targetId ? null : targetId;
    }

    private async Task ThrowEmoji(Guid targetId, string emoji)
    {
        emojiMenuTargetId = null;
        var now = TimeProvider.System.GetTimestamp();
        if (sendingThrow || (lastThrow is long last && TimeProvider.System.GetElapsedTime(last, now) < EmojiThrows.Interval))
            return;

        lastThrow = now;
        sendingThrow = true;
        try { await RealTime.ThrowEmoji(targetId, emoji); }
        finally { sendingThrow = false; }
    }

    private async Task RunAction(Func<Task> action, string message)
    {
        errorMessage = null;
        try { await action(); }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Table action failed for {TableId}", TableId);
            errorMessage = message;
        }
    }

    private async Task ChangeSession(Func<Task> action)
    {
        if (isCountingDown || isProcessingAction) return;
        isProcessingAction = true;
        try { await RunAction(action, "Unable to update the round. Please try again."); }
        finally { isProcessingAction = false; }
    }

    private Task StartSession(string topic = "")
    {
        var title = Demo == null ? topic :
            session?.RoundNumber % 2 == 1 ? "Export to CSV" : "Google sign-in";
        return ChangeSession(() => PokerService.StartSession(TableId, title));
    }

    private Task Revote(Guid sessionId) => ChangeSession(() => PokerService.Revote(TableId, sessionId));

    private Task EndSession() => ChangeSession(async () =>
    {
        if (!isModerator || !AllVoted) return;
        try
        {
            await PokerService.EndSession(TableId);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            // A new voter may have joined before their notification reached this client.
            await RefreshTable();
        }
    });

    private async Task CastVote(string value)
    {
        if (isVoting || isCountingDown || session?.IsActive != true) return;
        var round = session;
        isVoting = true;
        try
        {
            await RunAction(async () =>
            {
                await PokerService.Vote(TableId, value);
                if (session == round) myVote = value;
            }, "Your vote was not recorded. Please try again.");
        }
        finally { isVoting = false; }
    }

    private bool linkCopied;
    private Task CopyLink() => RunAction(async () =>
    {
        await JSRuntime.InvokeVoidAsync("navigator.clipboard.writeText", Navigation.Uri);
        linkCopied = true;
        StateHasChanged();
        if (!lifetime.IsCancellationRequested) await Task.Delay(2000, lifetime.Token);
        linkCopied = false;
    }, "Could not copy the link. Copy the address from your browser.");

    private string GetAverageVote() => GetAverageVote(session);
    private static string GetAverageVote(SessionDto? round)
    {
        var average = round?.Votes.Select(v => int.TryParse(v.Value, out var value) ? value : (int?)null).Average();
        return average.HasValue ? Math.Round(average.Value, 1).ToString("0.#") : "-";
    }

    private IEnumerable<KeyValuePair<string, int>> GetVoteDistribution() =>
        session!.Votes.CountBy(v => v.Value ?? "?").OrderBy(x => Array.IndexOf(VoteValues.UpdateAll, x.Key));

    private static bool IsUnanimous(SessionDto round) =>
        round.Votes.Count > 1 && int.TryParse(round.Votes[0].Value, out _) &&
        round.Votes.All(v => v.Value == round.Votes[0].Value);

    private static string VoteRange(SessionDto round)
    {
        var values = round.Votes.Select(v => int.TryParse(v.Value, out var n) ? n : (int?)null).ToList();
        var min = values.Min();
        var max = values.Max();
        return min < max ? $"{min}–{max}" : min?.ToString() ?? "–";
    }

    private static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2)
            .Select(word => System.Globalization.StringInfo.GetNextTextElement(word))).ToUpperInvariant();

    private static string CardValue(string value) => value == VoteValues.Coffee ? "☕" : value;

    private bool showRenameModal;
    private string renameValue = "";
    private void OpenRenameModal() { renameValue = me?.DisplayName ?? ""; showRenameModal = true; }
    private void CloseRenameModal() => showRenameModal = false;

    private async Task SubmitRename()
    {
        if (string.IsNullOrWhiteSpace(renameValue)) return;
        await RunAction(async () =>
        {
            await PokerService.UpdateParticipant(TableId, renameValue);
            showRenameModal = false;
        }, "Unable to change your name. Please try again.");
    }

    private async Task ConfirmInternalNavigation(LocationChangingContext context)
    {
        if (me != null && !await JSRuntime.InvokeAsync<bool>("confirm", "Are you sure you want to leave the table?"))
            context.PreventNavigation();
    }

    private void Unsubscribe()
    {
        RealTime.OnUserJoined -= HandleUserJoined;
        RealTime.OnUserUpdated -= HandleUserUpdated;
        RealTime.OnUserVoted -= HandleUserVoted;
        RealTime.OnSessionStarted -= HandleSessionStarted;
        RealTime.OnSessionEnded -= HandleSessionEnded;
        RealTime.OnUserConnected -= HandleUserConnected;
        RealTime.OnUserDisconnected -= HandleUserDisconnected;
        RealTime.OnUserLeft -= HandleUserLeft;
        RealTime.OnModeratorChanged -= HandleModeratorChanged;
        RealTime.OnEmojiThrown -= HandleEmojiThrown;
        RealTime.OnRejoined -= RefreshTable;
        RealTime.OnConnectionLost -= HandleConnectionLost;
    }

    public async ValueTask DisposeAsync()
    {
        StopDemoPhase();
        lifetime.Cancel();
        Unsubscribe();
        StopBeepLoop();
        await currentThrow;
        await RealTime.DisposeAsync();
        lifetime.Dispose();
    }
}
