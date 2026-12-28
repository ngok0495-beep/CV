using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Bus.Api;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET") ?? throw new InvalidOperationException("JWT_SECRET is required");
if (Encoding.UTF8.GetByteCount(jwtSecret) < 32) throw new InvalidOperationException("JWT_SECRET must contain at least 32 bytes");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.Events = new JwtBearerEvents { OnMessageReceived = context =>
    {
        if (context.Request.Path.StartsWithSegments("/hubs/tracking") && context.Request.Query.TryGetValue("access_token", out var token))
            context.Token = token;
        return Task.CompletedTask;
    }};
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ?? "bus-auth",
        ValidateAudience = true,
        ValidAudience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? "bus-api",
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
        ClockSkew = TimeSpan.Zero
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("public", context => RateLimitPartition.GetFixedWindowLimiter(
        ClientAddress.FromTrustedProxy(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 1800, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
            AutoReplenishment = true
        }));
});
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();
app.Use(async (context, next) =>
{
    var correlation = Guid.TryParse(context.Request.Headers["x-correlation-id"], out var supplied)
        ? supplied : Guid.NewGuid();
    context.Request.Headers["x-correlation-id"] = correlation.ToString("D");
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["x-correlation-id"] = correlation.ToString("D");
        return Task.CompletedTask;
    });
    await next();
});
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapGet("/health", () => Results.Ok(new { service = "gateway" }));
app.MapReverseProxy().RequireRateLimiting("public");
app.Run();
