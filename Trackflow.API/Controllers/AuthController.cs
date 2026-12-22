using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Trackflow.API.Authentication;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Http;

namespace Trackflow.API.Controllers;

/// <summary>
/// Sign-in of the public demo operator account. These endpoints exist only on a deployment that offers sign-in
/// (demo mode with <c>Demo:Operator:Email</c> and <c>Demo:Operator:Password</c> set); everywhere else they answer 404.
/// The session is a cookie; every request that changes something must carry the <c>X-Trackflow-Panel: 1</c> header.
/// </summary>
[ApiController]
[Route("api/auth")]
[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[OperatorEndpoint]
public class AuthController : ControllerBase
{
    private readonly OperatorSignIn _signIn;

    public AuthController(OperatorSignIn signIn) => _signIn = signIn;

    /// <summary>
    /// Signs in as the demo operator. 204 with the session cookie on success; 401 with one generic message when the email or the
    /// password is wrong. Needs the <c>X-Trackflow-Panel: 1</c> header and is limited to a few attempts per minute per client address.
    /// </summary>
    /// <param name="login">Email and password of the demo operator account.</param>
    /// <param name="cancellationToken">Cancelled when the client disconnects</param>
    [HttpPost("login")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProblemResponse(StatusCodes.Status401Unauthorized)]
    [ProblemResponse(StatusCodes.Status403Forbidden)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    [ProblemResponse(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(LoginDto login, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_signIn.Matches(login.Email, login.Password))
            return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: "The email or password is not correct.");

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, _signIn.Email!), new Claim(ClaimTypes.Role, OperatorDefaults.Role)],
            OperatorDefaults.Scheme);
        await HttpContext.SignInAsync(OperatorDefaults.Scheme, new ClaimsPrincipal(identity));
        return NoContent();
    }

    /// <summary>Ends the session: the server forgets it and the cookie is cleared. Always 204, also when nobody was signed in.</summary>
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProblemResponse(StatusCodes.Status403Forbidden)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await HttpContext.SignOutAsync(OperatorDefaults.Scheme);
        return NoContent();
    }

    /// <summary>Who the session cookie of this request belongs to. Open to everyone; answers 200 whether or not anybody is signed in.</summary>
    [HttpGet("session")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SessionDto>> GetSession(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await HttpContext.AuthenticateAsync(OperatorDefaults.Scheme);
        return result.Succeeded
            ? Ok(new SessionDto { SignedIn = true, Email = result.Principal!.Identity!.Name, Role = result.Principal.FindFirstValue(ClaimTypes.Role) })
            : Ok(new SessionDto());
    }
}

/// <summary>
/// For the sign-in endpoints: 404 problem details when the deployment does not offer sign-in, and 403 problem details for a
/// request that changes something (everything but GET, HEAD, OPTIONS) without the <c>X-Trackflow-Panel: 1</c> header.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class OperatorEndpointAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var services = context.HttpContext.RequestServices;
        var factory = services.GetRequiredService<ProblemDetailsFactory>();

        if (!services.GetRequiredService<OperatorSignIn>().Available)
        {
            Reject(context, factory, StatusCodes.Status404NotFound, "Sign-in is not available on this deployment.");
            return;
        }

        var request = context.HttpContext.Request;
        if (!PanelRequestCheck.IsSafeMethod(request) && !PanelRequestCheck.HasHeader(request))
            Reject(context, factory, StatusCodes.Status403Forbidden, OperatorAuthorizationHandler.MissingPanelHeaderMessage);
    }

    private static void Reject(AuthorizationFilterContext context, ProblemDetailsFactory factory, int status, string detail) =>
        context.Result = new ObjectResult(factory.CreateProblemDetails(context.HttpContext, status, detail: detail)) { StatusCode = status };
}
