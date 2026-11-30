using System.Globalization;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Provident;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace LifeUp.Api.Controllers;

[ApiController]
[Route("api/ledger/provident")]
public sealed class ProvidentFundController : AssetOperationsControllerBase
{
    private readonly ProvidentFundService _providentFundService;

    private readonly BusinessDateProvider _businessDateProvider;

    public ProvidentFundController(ProvidentFundService providentFundService, BusinessDateProvider businessDateProvider)
    {
        _providentFundService = providentFundService;
        _businessDateProvider = businessDateProvider;
    }

    [HttpGet]
    [ProducesResponseType<ProvidentOverviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Get([FromQuery] string? month, CancellationToken cancellationToken)
    {
        DateOnly? monthAnchor = null;

        if (!string.IsNullOrWhiteSpace(month))
        {
            if (!DateOnly.TryParseExact($"{month.Trim()}-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedMonth))
            {
                return ValidationProblemResponse(["月份格式须为 yyyy-MM。"]);
            }

            if (parsedMonth > _businessDateProvider.Today)
            {
                return ValidationProblemResponse(["月份不能晚于当前业务月。"]);
            }

            monthAnchor = parsedMonth;
        }

        var overview = await _providentFundService.GetOverviewAsync(monthAnchor, cancellationToken);

        return overview is null ? LedgerNotFound() : Ok(overview);
    }

    [HttpPost("opening")]
    public async Task<IActionResult> Opening([FromBody] ProvidentOpeningRequest request, CancellationToken cancellationToken)
    {
        return ToActionResult(await _providentFundService.SetOpeningAsync(request, cancellationToken));
    }

    [HttpPost("deposits")]
    [ProducesResponseType<ProvidentMutationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Deposit(
        [FromBody] ProvidentDepositRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _providentFundService.DepositAsync(request, cancellationToken);

        return ToActionResult(result);
    }

    [HttpPost("withdrawals")]
    [ProducesResponseType<ProvidentMutationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Withdraw(
        [FromBody] ProvidentWithdrawalRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _providentFundService.WithdrawAsync(request, cancellationToken);

        return ToActionResult(result);
    }
}
