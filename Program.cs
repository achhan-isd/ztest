//var builder = WebApplication.CreateBuilder(args);

//// Add services to the container.

//builder.Services.AddControllers();
//// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
//builder.Services.AddOpenApi();

//var app = builder.Build();

//// Configure the HTTP request pipeline.
//if (app.Environment.IsDevelopment())
//{
//    app.MapOpenApi();
//}

//app.UseHttpsRedirection();

//app.UseAuthorization();

//app.MapControllers();

//app.Run();
using System.Data;
//using System.Data.SqlClient;               // ADO.NET
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);


var connStr =
    builder.Configuration["SqlConnectionString"] ??
    builder.Configuration.GetConnectionString("DefaultConnection") ??
    Environment.GetEnvironmentVariable("SqlConnectionString");

// ---------- CONFIGURE HERE ----------
// 1) Managed Identity (recommended)
//    - App Service -> Identity (System assigned) = On
//    - SQL (Azure SQL/MI): create user for MI (script below)
//    - Connection string WITHOUT username/password:
//var connStr = Environment.GetEnvironmentVariable("SqlConnectionString");

// 2) SQL Auth (fallback)
// var connStr = Environment.GetEnvironmentVariable("SqlAuthConnectionString");

// Validate we got something early
if (string.IsNullOrWhiteSpace(connStr))
{
    Console.WriteLine("WARNING: No connection string found in environment variables. " +
                      "Set 'SqlConnectionString' (or 'SqlAuthConnectionString').");
}

// Health check (pings DB with SELECT 1)
builder.Services.AddHealthChecks()
    .AddSqlServer(
        connectionString: connStr ?? "Server=.;Database=master;Trusted_Connection=True;",
        healthQuery: "SELECT 1",
        name: "sql",
        failureStatus: HealthStatus.Unhealthy,
        tags: new[] { "db", "sql" });

// Optional: shorter command timeout for diagnostics
builder.Services.Configure<HealthCheckPublisherOptions>(opts => opts.Delay = TimeSpan.Zero);

//var app = WebApplication.Create(app.Configuration);

// ---------- Test endpoints ----------

var app = builder.Build();

// GET /db-test -> opens a connection, runs SELECT 1
app.MapGet("/db-test", async () =>
{
    var started = DateTimeOffset.UtcNow;
    try
    {
        using var conn = new SqlConnection(connStr);
        await conn.OpenAsync();

        using var cmd = new SqlCommand("SELECT 1", conn)
        { CommandType = CommandType.Text, CommandTimeout = 5 };

        var result = (int)await cmd.ExecuteScalarAsync();

        return Results.Ok(new
        {
            Connected = (result == 1),
            ElapsedMs = (DateTimeOffset.UtcNow - started).TotalMilliseconds,
            ServerVersion = conn.ServerVersion
        });
    }
    catch (Exception ex)
    {
        return Results.Problem(title: "DB connection failed",
                               detail: ex.ToString(),
                               statusCode: 500);
    }
});

// GET /db-time -> returns DB server UTC time to prove query works
app.MapGet("/db-time", async () =>
{
    try
    {
        using var conn = new SqlConnection(connStr);
        await conn.OpenAsync();

        using var cmd = new SqlCommand("SELECT SYSUTCDATETIME()", conn)
        { CommandTimeout = 5 };

        var dbTime = await cmd.ExecuteScalarAsync();
        return Results.Ok(new { DbUtcNow = dbTime });
    }
    catch (Exception ex)
    {
        return Results.Problem("Failed to query DB time", ex.ToString(), 500);
    }
});

// GET /db-ping -> just opens/closes the connection
app.MapGet("/db-ping", async () =>
{
    try
    {
        using var conn = new SqlConnection(connStr);
        await conn.OpenAsync();
        return Results.Ok(new { Connected = true });
    }
    catch (Exception ex)
    {
        return Results.Problem("DB ping failed", ex.ToString(), 500);
    }
});

// GET /health/db -> formal health check (SELECT 1)
app.MapHealthChecks("/health/db", new HealthCheckOptions
{
    Predicate = r => r.Name == "sql",
    ResponseWriter = async (ctx, rpt) =>
    {
        ctx.Response.ContentType = "application/json";
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            Status = rpt.Status.ToString(),
            Results = rpt.Entries.ToDictionary(
                kvp => kvp.Key,
                kvp => new
                {
                    Status = kvp.Value.Status.ToString(),
                    Duration = kvp.Value.Duration.TotalMilliseconds,
                    Error = kvp.Value.Exception?.Message
                })
        });
        await ctx.Response.WriteAsync(payload);
    }
});

app.Run();
