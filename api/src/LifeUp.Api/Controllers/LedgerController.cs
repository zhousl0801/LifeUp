using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace LifeUp.Api.Controllers;

[ApiController]
[Route("api/ledger")]
public sealed class LedgerController : ControllerBase
{
    private readonly LedgerService _ledgerService;
    private readonly TrendService _trendService;
    private readonly MonthChangeService _monthChangeService;

    public LedgerController(
        LedgerService ledgerService,
        TrendService trendService,
        MonthChangeService monthChangeService)
    {
        _ledgerService = ledgerService;
        _trendService = trendService;
        _monthChangeService = monthChangeService;
    }

    [HttpGet]
    [ProducesResponseType<LedgerOverviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var overview = await _ledgerService.GetOverviewAsync(cancellationToken);

        if (overview is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "账本尚未初始化",
                Detail = "请先设置账本起始日期和现金余额。",
                Status = StatusCodes.Status404NotFound
            });
        }

        return Ok(overview);
    }

    [HttpGet("monthly-budget")]
    public async Task<IActionResult> GetMonthlyBudget([FromQuery] string month, CancellationToken cancellationToken)
    {
        if (!Ledger.TryParseBudgetMonth(month, out _))
        {
            return BadRequest(new ProblemDetails { Detail = "预算月份应使用 YYYY-MM 格式。" });
        }

        var budget = await _ledgerService.GetMonthlyBudgetAsync(month, cancellationToken);
        return budget is null ? NotFound() : Ok(budget);
    }

    [HttpPut("monthly-budget")]
    public async Task<IActionResult> UpdateMonthlyBudget(
        [FromQuery] string month,
        [FromBody] UpdateMonthlyBudgetRequest request,
        CancellationToken cancellationToken)
    {
        if (!Ledger.TryParseBudgetMonth(month, out _))
        {
            return BadRequest(new ProblemDetails { Detail = "预算月份应使用 YYYY-MM 格式。" });
        }

        if (!Ledger.IsValidBudgetAmount(request.Amount))
        {
            return BadRequest(new ProblemDetails { Detail = "预算必须大于零，最多保留两位小数，且不能超过 10 亿元。" });
        }

        try
        {
            var budget = await _ledgerService.UpdateMonthlyBudgetAsync(month, request.Amount, cancellationToken);
            return budget is null ? NotFound() : Ok(budget);
        }
        catch (ConcurrencyConflictException)
        {
            return Conflict(new ProblemDetails { Detail = "账本有新变化，请刷新预算后重试。" });
        }
    }

    [HttpGet("trend")]
    [ProducesResponseType<AssetTrendDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTrend(
        [FromQuery] TrendRange range,
        CancellationToken cancellationToken)
    {
        var trend = await _trendService.GetAsync(range, cancellationToken);

        if (trend is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "账本尚未初始化",
                Detail = "请先设置账本起始日期和现金余额。",
                Status = StatusCodes.Status404NotFound
            });
        }

        return Ok(trend);
    }

    [HttpGet("monthly-reviews/{month}")]
    public async Task<IActionResult> GetMonthlyReview(string month, CancellationToken cancellationToken)
    {
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var start))
        {
            return BadRequest(new ProblemDetails { Detail = "月份格式应为 yyyy-MM。" });
        }

        try
        {
            return ChangeResult(await _monthChangeService.GetReviewAsync(start, cancellationToken));
        }
        catch (ArgumentOutOfRangeException exception) when (exception.ParamName == "month")
        {
            return BadRequest(new ProblemDetails { Detail = "请选择建账以来已结束的月份。" });
        }
    }

    [HttpGet("month-change")]
    [ProducesResponseType<MonthChangeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMonthChange(CancellationToken cancellationToken)
    {
        return ChangeResult(await _monthChangeService.GetAsync(ChangeScope.Month, cancellationToken));
    }

    [HttpGet("day-change")]
    [ProducesResponseType<MonthChangeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDayChange(CancellationToken cancellationToken)
    {
        return ChangeResult(await _monthChangeService.GetAsync(ChangeScope.Day, cancellationToken));
    }

    [HttpPut("coverage")]
    [ProducesResponseType<LedgerOverviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateCoverage(
        [FromBody] UpdateAssetCoverageRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _ledgerService.UpdateCoverageAsync(request, cancellationToken);

        if (result.Status == AssetCoverageStatus.NotFound)
        {
            return NotFound(new ProblemDetails
            {
                Title = "账本尚未初始化",
                Detail = "请先设置账本起始日期和现金余额。",
                Status = StatusCodes.Status404NotFound
            });
        }

        if (result.Status == AssetCoverageStatus.Conflict)
        {
            return Conflict(new ProblemDetails
            {
                Title = "账本已发生变化",
                Detail = string.Join(" ", result.Errors),
                Status = StatusCodes.Status409Conflict
            });
        }

        if (result.Status == AssetCoverageStatus.Invalid || result.Overview is null)
        {
            var modelState = new ModelStateDictionary();

            foreach (var error in result.Errors)
            {
                modelState.AddModelError(string.Empty, error);
            }

            return ValidationProblem(modelState);
        }

        return Ok(result.Overview);
    }

    [HttpPost("initialize")]
    [ProducesResponseType<LedgerOverviewDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Initialize(
        [FromBody] InitializeLedgerRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _ledgerService.InitializeAsync(request, cancellationToken);

        if (result.Status == InitializeLedgerStatus.AlreadyExists)
        {
            return Conflict(new ProblemDetails
            {
                Title = "账本已存在",
                Detail = "当前版本只支持一个个人账本。",
                Status = StatusCodes.Status409Conflict
            });
        }

        if (result.Status == InitializeLedgerStatus.Invalid)
        {
            var modelState = new ModelStateDictionary();

            foreach (var error in result.Errors)
            {
                modelState.AddModelError(string.Empty, error);
            }

            return ValidationProblem(modelState);
        }

        if (result.Overview is null)
        {
            throw new InvalidOperationException("初始化成功后缺少账本信息。");
        }

        return CreatedAtAction(nameof(Get), result.Overview);
    }

    private IActionResult ChangeResult(MonthChangeDto? change)
    {
        if (change is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "账本尚未初始化",
                Detail = "请先设置账本起始日期和现金余额。",
                Status = StatusCodes.Status404NotFound
            });
        }

        return Ok(change);
    }
}
