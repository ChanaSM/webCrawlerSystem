using Crawl.Worker;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddHealthChecks();
builder.Services.AddHostedService<CrawlWorker>();

var app = builder.Build();
app.MapHealthChecks("/health");

app.Run();
