using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Trackflow.API.Authentication;
using Trackflow.API.Demo;
using Trackflow.API.Hosting;
using Trackflow.Shared.DTOs;

namespace Trackflow.API.Controllers;

[ApiController]
[Route("api/meta")]
public class MetaController : ControllerBase
{
    private readonly IOptions<ApiKeyOptions> _apiKey;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;

    public MetaController(IOptions<ApiKeyOptions> apiKey, IServiceProvider services, TimeProvider time)
    {
        _apiKey = apiKey;
        _services = services;
        _time = time;
    }

    /// <summary>
    /// Describes this deployment: application version, whether it runs in demo mode, when the next scheduled demo reset
    /// happens, whether write requests need an API key and whether visitors can sign in as the demo operator. Open to everyone
    /// (it is a GET); it never returns the API key. The sign-in password is returned only when sign-in is on: it is the published
    /// demo credential that the panel's sign-in page shows to every visitor.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MetaDto> Get()
    {
        // The demo services exist only in demo mode
        var demo = _services.GetService<DemoOptions>();
        var database = _services.GetService<DatabaseOptions>();
        var signIn = _services.GetService<OperatorSignIn>();

        return Ok(new MetaDto
        {
            Version = ApplicationVersion.Current,
            Demo = demo != null,
            NextResetAt = demo != null && database != null && ResetIsEnabled(demo, database)
                ? DemoSchedule.NextResetAfter(_time.GetUtcNow(), demo.ResetHourUtc)
                : null,
            WriteProtected = _apiKey.Value.IsConfigured,
            SignIn = new SignInInfoDto { Available = signIn?.Available ?? false, Email = signIn?.Email, Password = signIn?.Password }
        });
    }

    // The reset refuses to run on SQL Server unless it is explicitly released (see DemoDatabaseReset)
    private static bool ResetIsEnabled(DemoOptions demo, DatabaseOptions database) =>
        database.ResolveProvider() != DatabaseProvider.SqlServer || demo.AllowResetOnSqlServer;
}
