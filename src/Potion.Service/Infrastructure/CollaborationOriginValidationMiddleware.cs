using System;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Potion.Service.Infrastructure;

public sealed class CollaborationOriginValidationMiddleware
{
    private readonly RequestDelegate _next;

    public CollaborationOriginValidationMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsAllowed(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await _next(context);
    }

    internal static bool IsAllowed(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/collaboration", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var origin = context.Request.Headers.Origin;
        if (StringValues.IsNullOrEmpty(origin))
        {
            return true;
        }

        if (origin.Count != 1 || !Uri.TryCreate(origin[0], UriKind.Absolute, out var originUri))
        {
            return false;
        }

        return string.Equals(originUri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}
