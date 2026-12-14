using LifeUp.Application.Capital;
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
        if (overview is null)
        {
            return NotFound();
        }

        return Ok(overview);
    }
}
