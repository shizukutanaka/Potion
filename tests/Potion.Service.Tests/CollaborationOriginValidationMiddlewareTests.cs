using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Potion.Service.Infrastructure;
using Xunit;

namespace Potion.Service.Tests;

public sealed class CollaborationOriginValidationMiddlewareTests
{
    private static DefaultHttpContext NewContext(string path, string host, string? origin)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Host = new HostString(host);
        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }
        return context;
    }

    [Fact]
    public async Task InvokeAsync_NegotiateWithMismatchedOrigin_Returns403AndDoesNotContinue()
    {
        var continued = false;
        var middleware = new CollaborationOriginValidationMiddleware(_ =>
        {
            continued = true;
            return Task.CompletedTask;
        });
        var context = NewContext("/collaboration/negotiate", "localhost:5000", "https://evil.example");

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.False(continued);
    }

    [Fact]
    public async Task InvokeAsync_OriginAuthorityMatchingHost_Continues()
    {
        var continued = false;
        var middleware = new CollaborationOriginValidationMiddleware(_ =>
        {
            continued = true;
            return Task.CompletedTask;
        });
        var context = NewContext("/collaboration/negotiate", "localhost:5000", "http://localhost:5000");

        await middleware.InvokeAsync(context);

        Assert.True(continued);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_NoOrigin_Continues()
    {
        var continued = false;
        var middleware = new CollaborationOriginValidationMiddleware(_ =>
        {
            continued = true;
            return Task.CompletedTask;
        });
        var context = NewContext("/collaboration/negotiate", "localhost:5000", null);

        await middleware.InvokeAsync(context);

        Assert.True(continued);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }
}
