using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Trackflow.Application.Exceptions;

namespace Trackflow.API.Hosting;

/// <summary>
/// The single place that turns the failures the services report on purpose into an HTTP answer:
/// <see cref="InvalidRequestException"/> -> 400, <see cref="NotFoundException"/> -> 404, <see cref="ConflictException"/> -> 409.
/// The body is built by the framework's <see cref="ProblemDetailsFactory"/>, so it has the same members
/// (<c>type</c>, <c>title</c>, <c>status</c>, <c>detail</c>, <c>traceId</c>) as the validation errors of the framework;
/// the exception message is the <c>detail</c>.
/// <para>
/// This is an MVC exception filter and not an <c>IExceptionHandler</c> on purpose: a filter marks the exception as
/// handled inside MVC, so it never reaches the exception handler middleware, which would log every routine
/// 404 / 409 / 400 as an unhandled exception with a stack trace. Every service call that can throw these
/// exceptions is made from a controller action. Any other exception, an <see cref="ArgumentException"/> from a
/// coding error included, is not handled here: it still reaches the middleware, is logged as an error and stays a
/// 500 without its message.
/// </para>
/// </summary>
public sealed class ApplicationExceptionFilter : IExceptionFilter
{
    private readonly ProblemDetailsFactory _problemDetailsFactory;

    public ApplicationExceptionFilter(ProblemDetailsFactory problemDetailsFactory)
    {
        _problemDetailsFactory = problemDetailsFactory;
    }

    public void OnException(ExceptionContext context)
    {
        var status = context.Exception switch
        {
            InvalidRequestException => StatusCodes.Status400BadRequest,
            NotFoundException => StatusCodes.Status404NotFound,
            ConflictException => StatusCodes.Status409Conflict,
            _ => 0
        };

        if (status == 0)
            return;

        var problem = _problemDetailsFactory.CreateProblemDetails(
            context.HttpContext, status, detail: context.Exception.Message);
        context.Result = new ObjectResult(problem) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}
