using System.Text.Json.Serialization;
using Crawl.Api;
using Crawl.Api.Endpoints;
using Crawl.Infrastructure.Db;
using Crawl.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

var connectionString = builder.Configuration.GetConnectionString("Crawl");
builder.Services.AddDbContext<CrawlDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddScoped<IJobStore, PageStore>();
var brokerUrl = builder.Configuration.GetConnectionString("RabbitMq");
builder.Services.AddSingleton(_ => new RabbitConnection(brokerUrl));
builder.Services.AddSingleton<ICrawlPublisher, RabbitPublisher>();

var health = builder.Services.AddHealthChecks();
if (!string.IsNullOrEmpty(connectionString))
{
    health.AddCheck<DatabaseHealthCheck>("database");
}

if (!string.IsNullOrEmpty(brokerUrl))
{
    health.AddCheck<RabbitHealthCheck>("rabbitmq");
}

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
// Bad JSON or query values are answered with 400 in every environment, not thrown.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? ["http://localhost:5173"];
builder.Services.AddCors(options => options.AddDefaultPolicy(
    policy => policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.MapHealthChecks("/health");
app.MapJobEndpoints();

if (string.IsNullOrEmpty(connectionString))
{
    app.Logger.LogWarning("ConnectionStrings:Crawl is not set; job endpoints will fail");
}
else
{
    // The database may still be starting; the API does not listen until its tables exist.
    while (true)
    {
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            await Schema.ApplyAsync(scope.ServiceProvider.GetRequiredService<CrawlDbContext>());
            break;
        }
        catch (Exception exception)
        {
            app.Logger.LogError(exception, "Database not ready; trying again in 5 seconds");
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }
}

app.Run();
