using CloudTask.Application.Common;
using CloudTask.Domain.Common;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace CloudTask.Api.Errors;

/// <summary>
/// Turns expected business errors into Problem Details with the right status code.
/// Their messages are written for clients, so they are returned; anything else falls through
/// to the default handler, which answers a generic 500 without internal details.
/// </summary>
internal sealed class ApplicationExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            DomainException => (StatusCodes.Status400BadRequest, "The request breaks a business rule."),
            UnauthorizedException => (StatusCodes.Status401Unauthorized, "Authentication failed."),
            NotFoundException => (StatusCodes.Status404NotFound, "The resource was not found."),
            ForbiddenException => (StatusCodes.Status403Forbidden, "Your role does not allow this action."),
            ConflictException => (StatusCodes.Status409Conflict, "The request conflicts with the current state."),
            BadRequestException => (StatusCodes.Status400BadRequest, "The request is invalid."),
            PreconditionRequiredException => (StatusCodes.Status428PreconditionRequired, "A precondition header is required."),
            _ => (0, string.Empty),
        };

        if (status == 0)
        {
            return false;
        }

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails { Status = status, Title = title, Detail = exception.Message },
        });
    }
}