namespace RevolutionaryWebApp.Server.Controllers;

using Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Shared.Models.Enums;

[APIKeyScope(APIKeyScope.Tools)]
[ApiController]
[Route("api/v1/[controller]")]
public class StackwalkToolController : Controller
{
    private const string DisabledMessage = "The public stackwalk tool is currently disabled.";

    [HttpGet]
    public ActionResult<bool> GetEnabled()
    {
        return false;
    }

    [HttpPost("submit")]
    public IActionResult Submit()
    {
        // TODO: when this is eventually restored we need to store the info in the DB as a different host than current
        // can run it (so the file needs storing). Also we need to use the DB record to rate limit public IPs or single
        // accounts to a max of 10 requests per day, and developer access level users to 100. We also need a timed job
        // to permanently delete older than 24 hours requests even if their results were never read.
        return StatusCode(StatusCodes.Status503ServiceUnavailable, DisabledMessage);
    }

    [HttpGet("check/{id:guid}")]
    public IActionResult CheckStatusAndDeleteIfReady()
    {
        return StatusCode(StatusCodes.Status503ServiceUnavailable, DisabledMessage);
    }
}
