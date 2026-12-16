using System.Threading;
using Microsoft.AspNetCore.Builder;

namespace Bus.Api;

public static class CorrelationContext
{
    private static readonly AsyncLocal<Guid?> CurrentValue = new();
    public static Guid? Current => CurrentValue.Value;

    public static IDisposable Begin(Guid? id)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = id is { } value && value != Guid.Empty ? value : null;
        return new Scope(previous);
    }

    public static void Use(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var id = Guid.TryParse(context.Request.Headers["x-correlation-id"], out var supplied)
                && supplied != Guid.Empty ? supplied : Guid.NewGuid();
            using (Begin(id))
            {
                context.Response.Headers["x-correlation-id"] = id.ToString("D");
                await next(context);
            }
        });
    }

    private sealed class Scope(Guid? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}
