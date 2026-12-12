using LifeUp.Application.Capital;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using Microsoft.AspNetCore.Mvc;

namespace LifeUp.Api.Controllers;

[ApiController]
[Route("api/ledger/badges")]
public sealed class BadgesController(BadgeService service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var overview = await service.GetAsync(cancellationToken);
        return overview is null ? NotFound() : Ok(overview);
    }

    [HttpPut("{id:guid}")]
    public Task<IActionResult> Save(Guid id, BadgeWrite input, CancellationToken cancellationToken)
    {
        return Change(id, input.Rule, input.Version, cancellationToken);
    }

    [HttpDelete("{id:guid}")]
    public Task<IActionResult> Delete(Guid id, [FromQuery] int version, CancellationToken cancellationToken)
    {
        return Change(id, null, version, cancellationToken);
    }

    private async Task<IActionResult> Change(Guid id, BadgeRule? rule, int version, CancellationToken cancellationToken)
    {
        try
        {
            var overview = await service.ChangeAsync(id, rule, version, cancellationToken);
            return overview is null ? NotFound() : Ok(overview);
        }
        catch (ArgumentException error)
        {
            return BadRequest(new ProblemDetails { Detail = error.Message });
        }
        catch (ConcurrencyConflictException)
        {
            return Conflict(new ProblemDetails { Detail = "账本有新变化，请核对最新勋章配置后重试。" });
        }
    }
}

public sealed record BadgeWrite(int Version, BadgeRule Rule);
