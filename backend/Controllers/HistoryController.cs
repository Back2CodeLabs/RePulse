using Microsoft.AspNetCore.Mvc;
using Repulse.Api.Services;

namespace Repulse.Api.Controllers;

[ApiController]
[Route("api/history")]
public class HistoryController(FullScanService fullScan) : ControllerBase
{
    [HttpGet]
    public IActionResult Get([FromQuery] int days = 30) => Ok(fullScan.GetHistory(Math.Clamp(days, 1, 3650)));
}
