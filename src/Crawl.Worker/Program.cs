using System.Net;
using Crawl.Domain;
using Crawl.Infrastructure.Db;
using Crawl.Infrastructure.Messaging;
using Crawl.Worker;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

var connectionString = builder.Configuration.GetConnectionString("Crawl");
var brokerUrl = builder.Configuration.GetConnectionString("RabbitMq");

builder.Services.AddDbContext<CrawlDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddScoped<IWorkStore, PageStore>();
builder.Services.AddSingleton(_ => new RabbitConnection(brokerUrl));
builder.Services.AddSingleton<RabbitPublisher>();
builder.Services.AddSingleton<ICrawlPublisher>(services => services.GetRequiredService<RabbitPublisher>());
builder.Services.AddSingleton<IFailureQueue>(services => services.GetRequiredService<RabbitPublisher>());
builder.Services.AddHttpClient<IPageFetcher, HttpPageFetcher>(client =>
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CrawlWorker/1.0"))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        MaxAutomaticRedirections = 5,
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
    });
builder.Services.AddScoped<PageProcessor>();
builder.Services.AddScoped<CrawlMessageHandler>();

var configured = !string.IsNullOrEmpty(connectionString) && !string.IsNullOrEmpty(brokerUrl);
if (configured)
{
    builder.Services.AddHostedService<CrawlWorker>();
}

var health = builder.Services.AddHealthChecks();
if (!string.IsNullOrEmpty(connectionString))
{
    health.AddCheck<DatabaseHealthCheck>("database");
}

if (!string.IsNullOrEmpty(brokerUrl))
{
    health.AddCheck<RabbitHealthCheck>("rabbitmq");
}

var app = builder.Build();
app.MapHealthChecks("/health");

if (!configured)
{
    app.Logger.LogWarning("ConnectionStrings:Crawl or ConnectionStrings:RabbitMq is not set; not consuming");
}

app.Run();
