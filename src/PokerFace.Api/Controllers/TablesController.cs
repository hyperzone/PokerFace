using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using PokerFace.Api.Hubs;
using PokerFace.Api.Services;
using PokerFace.Shared;
using System;
using System.Threading.Tasks;

namespace PokerFace.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class TablesController : ControllerBase
{
    private readonly ITableService _tableService;
    private readonly IHubContext<PokerHub> _hubContext;

    public TablesController(ITableService tableService, IHubContext<PokerHub> hubContext)
    {
        _tableService = tableService;
        _hubContext = hubContext;
    }

    [HttpPost("cleanup")]
    public IActionResult CleanupTables()
    {
        _tableService.CleanupEmptyTables();
        return Ok();
    }

    [HttpPost]
    public ActionResult<CreateTableResponse> CreateTable([FromBody] CreateTableRequest request)
    {
        var result = _tableService.CreateTable(request);
        return CreatedAtAction(nameof(GetTable), new { tableId = result.TableId }, result);
    }

    [HttpGet("{tableId:guid}")]
    public ActionResult<TableDto> GetTable(Guid tableId, [FromHeader(Name = "X-Participant-Token")] string? token)
    {
        if (token == null || !_tableService.ValidateParticipant(tableId, token, out _)) return Unauthorized();
        var table = _tableService.GetTable(tableId);
        if (table == null) return NotFound();

        return Ok(table);
    }

    [HttpPost("{tableId:guid}/participants")]
    public async Task<ActionResult<JoinTableResponse>> JoinTable(Guid tableId, [FromBody] JoinTableRequest request)
    {
        try
        {
            var result = _tableService.JoinTable(tableId, request);

            // Notify group
            await _hubContext.Clients.Group(tableId.ToString()).SendAsync("UserJoined", result.ParticipantId, request.DisplayName, request.IsObserver, result.AvatarId);

            return CreatedAtAction(nameof(GetTable), new { tableId = tableId }, result);
        }
        catch (System.Collections.Generic.KeyNotFoundException)
        {
            return NotFound("Table not found");
        }
    }

    [HttpPut("{tableId:guid}/participants/me")]
    public async Task<IActionResult> UpdateParticipant(Guid tableId, [FromBody] UpdateParticipantRequest request, [FromHeader(Name = "X-Participant-Token")] string token)
    {
        if (!_tableService.ValidateParticipant(tableId, token, out var participantId)) return Unauthorized();

        try
        {
            _tableService.UpdateParticipant(tableId, participantId, request.DisplayName);

            // Notify group about name change
            await _hubContext.Clients.Group(tableId.ToString()).SendAsync("UserUpdated", participantId, request.DisplayName);

            return Ok();
        }
        catch (System.Collections.Generic.KeyNotFoundException)
        {
            return NotFound("Table not found");
        }
    }

    [HttpPost("{tableId:guid}/sessions")]
    public async Task<ActionResult<SessionDto>> StartSession(Guid tableId, [FromBody] StartSessionRequest request, [FromHeader(Name = "X-Participant-Token")] string token)
    {
        if (!_tableService.ValidateModerator(tableId, token)) return StatusCode(StatusCodes.Status403Forbidden);

        try
        {
            if (request.RevoteOf.HasValue && request.Topic != null)
                return BadRequest("A revote keeps the previous story title.");
            var session = _tableService.StartSession(tableId, request.Topic, request.RevoteOf);

            // Notify group
            await _hubContext.Clients.Group(tableId.ToString()).SendAsync("SessionStarted", session);

            return CreatedAtAction(nameof(GetSession), new { tableId = tableId }, session);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
        catch (System.Collections.Generic.KeyNotFoundException)
        {
            return NotFound("Table not found");
        }
    }

    [HttpGet("{tableId:guid}/sessions/current")]
    public ActionResult<SessionDto> GetSession(Guid tableId, [FromHeader(Name = "X-Participant-Token")] string? token)
    {
        if (token == null || !_tableService.ValidateParticipant(tableId, token, out _)) return Unauthorized();
        var table = _tableService.GetTable(tableId);
        if (table == null) return NotFound();
        if (table.CurrentSession?.IsActive != true) return NotFound("No active session");

        return Ok(table.CurrentSession);
    }

    [HttpPost("{tableId:guid}/sessions/current/votes")]
    public async Task<IActionResult> Vote(Guid tableId, [FromBody] VoteRequest request, [FromHeader(Name = "X-Participant-Token")] string token)
    {
        if (!_tableService.ValidateParticipant(tableId, token, out var participantId)) return Unauthorized();

        try
        {
            _tableService.Vote(tableId, participantId, request.Value);

            await _hubContext.Clients.Group(tableId.ToString()).SendAsync("UserVoted", participantId);

            return Ok();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPut("{tableId:guid}/sessions/current/end")]
    public async Task<ActionResult<SessionDto>> EndSession(Guid tableId, [FromHeader(Name = "X-Participant-Token")] string token)
    {
        if (!_tableService.ValidateModerator(tableId, token)) return StatusCode(StatusCodes.Status403Forbidden);

        try
        {
            var session = _tableService.EndSession(tableId);

            // Notify group with results
            await _hubContext.Clients.Group(tableId.ToString()).SendAsync("SessionEnded", session);

            return Ok(session);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (System.Collections.Generic.KeyNotFoundException)
        {
            return NotFound();
        }
    }
}
