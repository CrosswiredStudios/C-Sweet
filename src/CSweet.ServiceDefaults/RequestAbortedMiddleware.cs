using Microsoft.AspNetCore.Http;

namespace CSweet.ServiceDefaults;

public sealed class RequestAbortedMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            if (!context.RequestAborted.IsCancellationRequested)
            {
                await next(context);
                return;
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client disconnected while the endpoint was awaiting cancellable work.
        }

        if (!context.Response.HasStarted)
            context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
    }
}
