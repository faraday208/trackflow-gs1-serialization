using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/gs1")]
public class GS1Controller : ControllerBase
{
    private readonly GS1Parser _parser;

    public GS1Controller(GS1Parser parser)
    {
        _parser = parser;
    }

    /// <summary>
    /// Parses a GS1 element string into Application Identifiers (supported: 00, 01, 10, 11, 17, 21).
    /// Accepts the bracketed form, e.g. (01)04006381333931(21)0000000001, or raw scanner data with an optional
    /// symbology identifier (]d2, ]C1, ]Q3) and GS (ASCII 29) after variable-length elements.
    /// Element problems (check digit, impossible date) are reported per element with valid=false;
    /// unknown AIs and broken structure return 400.
    /// </summary>
    // Pure computation, nothing is written: stays open although it is a POST
    [AllowAnonymous]
    [HttpPost("parse")]
    [ProducesResponseType(typeof(GS1ParseResult), StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status400BadRequest)]
    public ActionResult<GS1ParseResult> Parse(ParseGS1Dto dto)
    {
        try
        {
            return Ok(_parser.Parse(dto.Data));
        }
        catch (ArgumentException ex)
        {
            // The parser reports malformed input as ArgumentException; this is the only call in the action, so nothing
            // else can be mistaken for a client error. The handler answers 400 problem details.
            throw new InvalidRequestException(ex.Message, ex);
        }
    }
}
