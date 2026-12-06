using System.Net.Sockets;
using System.Text.Json;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Web.Api;

/// <summary>
/// Turns every failure into an RFC 9457 <c>application/problem+json</c> response with a stable status code.
/// Domain messages are written for users and are passed through; anything unexpected is logged and reported generically.
/// </summary>
public sealed class ApiExceptionMiddleware(RequestDelegate next, ILogger<ApiExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away; there is nobody to answer.
        }
        catch (Exception error) when (!context.Response.HasStarted)
        {
            await WriteProblemAsync(context, error);
        }
    }

    private async Task WriteProblemAsync(HttpContext context, Exception error)
    {
        (int status, string title, string detail, Dictionary<string, object?> extensions) = Classify(error);
        if (status >= 500)
            logger.LogError(error, "Unhandled {Method} {Path} failed with {Status}", context.Request.Method, context.Request.Path, status);
        else
            logger.LogDebug(error, "{Method} {Path} rejected with {Status}: {Detail}", context.Request.Method, context.Request.Path, status, detail);

        if (error is TooManyAttemptsException tooMany)
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(tooMany.RetryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        extensions["traceId"] = context.TraceIdentifier;
        await Results.Problem(statusCode: status, title: title, detail: detail, extensions: extensions).ExecuteAsync(context);
    }

    private static (int Status, string Title, string Detail, Dictionary<string, object?> Extensions) Classify(Exception error)
    {
        Dictionary<string, object?> none = [];
        switch (error)
        {
            case DomainValidationException validation:
                return (400, "The request is not valid.", validation.Message, new Dictionary<string, object?>
                {
                    ["errors"] = new Dictionary<string, string[]> { [JsonNamingPolicy.CamelCase.ConvertName(validation.ParameterName)] = [validation.Message] },
                });
            case AuthenticationFailedException auth:
                return (401, "Authentication failed.", auth.Message, none);
            case TooManyAttemptsException tooMany:
                return (429, "Too many attempts.", tooMany.Message, none);
            case ForbiddenException forbidden:
                return (403, "Not allowed.", forbidden.Message, none);
            case NotFoundException notFound:
                return (404, "Not found.", notFound.Message, none);
            case RoomNotAvailableException:
                return (409, "The room is occupied.", "This room is already occupied.", new Dictionary<string, object?> { ["code"] = "ROOM_OCCUPIED" });
            case InvalidStateException state: // includes ConflictException
                return (409, "Conflict.", state.Message, none);
            case BadHttpRequestException badRequest:
                return (badRequest.StatusCode, "The request could not be read.", badRequest.StatusCode == 413 ? "The request body is too large." : "The request body is malformed or incomplete.", none);
            case JsonException:
                return (400, "The request could not be read.", "The request body is malformed or incomplete.", none);
            case DomainException domain:
                return (400, "The request is not valid.", domain.Message, none);
            case PgException or PgProtocolException or SocketException or TimeoutException:
                return (503, "Temporarily unavailable.", "The service cannot reach its database right now. Try again shortly.", none);
            default:
                return (500, "Something went wrong.", "An unexpected error occurred. It has been logged.", none);
        }
    }
}
