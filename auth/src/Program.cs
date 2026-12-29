using System.Text;
using Npgsql;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Bus.Api;
using Auth.Models;
using Auth;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
var connectionString = Environment.GetEnvironmentVariable("DATABASE_URL") ?? throw new InvalidOperationException("DATABASE_URL is required");
var apiKey = Environment.GetEnvironmentVariable("INTERNAL_API_KEY") ?? throw new InvalidOperationException("INTERNAL_API_KEY is required");
var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET") ?? throw new InvalidOperationException("JWT_SECRET is required");
var jwtIssuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ?? "bus-auth";
var jwtAudience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? "bus-api";
var userServiceUrl = Environment.GetEnvironmentVariable("USER_SERVICE_URL") ?? throw new InvalidOperationException("USER_SERVICE_URL is required");
if (string.IsNullOrWhiteSpace(apiKey) || Encoding.UTF8.GetByteCount(jwtSecret) < 32)
    throw new InvalidOperationException("INTERNAL_API_KEY must be set and JWT_SECRET must be at least 32 bytes");

builder.WebHost.UseUrls($"http://0.0.0.0:{Environment.GetEnvironmentVariable("PORT") ?? "3000"}");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(connectionString));
OutboxInfrastructure.AddServices(builder.Services, "auth", connectionString);
builder.Services.AddScoped<AuthSessions>();
builder.Services.AddScoped<AuthEmailTokens>();
builder.Services.AddHttpClient("user", client => { client.BaseAddress = new Uri(userServiceUrl); client.Timeout = TimeSpan.FromSeconds(5); });
foreach (var service in new[] { "catalog", "trip" })
{
    var url = Environment.GetEnvironmentVariable($"{service.ToUpperInvariant()}_SERVICE_URL") ?? throw new InvalidOperationException($"{service.ToUpperInvariant()}_SERVICE_URL is required");
    builder.Services.AddHttpClient(service, client =>
    {
        client.BaseAddress = new Uri(url);
        client.Timeout = TimeSpan.FromSeconds(10);
        client.DefaultRequestHeaders.Add("x-api-key", apiKey);
    });
}
builder.Services.AddIdentityCore<ApplicationUser>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 12;
    options.Password.RequireDigit = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.MaxFailedAccessAttempts = 5;
}).AddRoles<IdentityRole<long>>().AddEntityFrameworkStores<ApplicationDbContext>().AddSignInManager().AddDefaultTokenProviders();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = jwtIssuer,
        ValidateAudience = true,
        ValidAudience = jwtAudience,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
        NameClaimType = JwtRegisteredClaimNames.Sub,
        RoleClaimType = "role",
        ClockSkew = TimeSpan.Zero
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        $"{ClientAddress.FromTrustedProxy(context)}:{context.Request.Path}",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
            AutoReplenishment = true
        }));
});
builder.Services.AddControllers();

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.EnsureCreatedAsync();
    await Phase1Schema.ApplyAsync(db, scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<long>>>());
    try { await db.Users.AnyAsync(); }
    catch (Exception error) { throw new InvalidOperationException("Identity tables are missing. Migrate the existing user database before starting this service.", error); }
    if (args.Contains("--seed-admin", StringComparer.Ordinal))
    {
        await Phase1Schema.SeedAdminAsync(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), db);
        return;
    }
}
await OutboxInfrastructure.InitializeAsync(app);
await using (var backfill = app.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand("""
    INSERT INTO outbox_events(id,source,event_type,aggregate_id,payload)
    SELECT gen_random_uuid(),'auth','account.provisioned',u."Id",
        jsonb_build_object('email',u."Email",'role',u."Role",'is_active',u."IsActive")
    FROM "AspNetUsers" u WHERE u."Role" IN ('DRIVER','EMPLOYEE')
      AND NOT EXISTS (SELECT 1 FROM outbox_events o WHERE o.source='auth'
          AND o.event_type='account.provisioned' AND o.aggregate_id=u."Id")
    """)) await backfill.ExecuteNonQueryAsync();
CorrelationContext.Use(app);
app.Use(async (context, next) =>
{
    // Nginx overwrites this header at the loopback-only ingress after reading Cloudflare's visitor scheme.
    if (context.Request.Headers["X-Demo-External-Proto"] == "https") context.Request.Scheme = "https";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
AuditCapture.Use(app, "auth");
app.UseAuthorization();
app.MapControllers();
app.MapGet("/health", async (ApplicationDbContext db) =>
{
    await db.Database.ExecuteSqlRawAsync("SELECT 1");
    return Results.Ok(new { service = "auth", database = "ok" });
});
app.MapGet("/internal/auth/accounts/{id:long}/driver-eligibility", async Task<IResult> (long id, HttpRequest request, ApplicationDbContext db) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    var account = await db.Users.Where(user => user.Id == id)
        .Select(user => new { user.Role, user.IsActive, user.MustChangePassword }).FirstOrDefaultAsync();
    return account is null ? Results.NotFound() : Results.Ok(new
    {
        eligible = account.Role == "DRIVER" && account.IsActive && !account.MustChangePassword
    });
});
app.MapGet("/internal/auth/accounts/{id:long}/booking-eligibility", async Task<IResult> (long id, HttpRequest request, ApplicationDbContext db) =>
{
    if (!ApiHost.Authorized(request)) return Results.Unauthorized();
    var account = await db.Users.Where(user => user.Id == id)
        .Select(user => new { user.Role, user.IsActive, user.EmailConfirmed }).FirstOrDefaultAsync();
    return account is null ? Results.NotFound() : Results.Ok(new
    {
        eligible = account.Role == "USER" && account.IsActive && account.EmailConfirmed
    });
});
app.Run();
