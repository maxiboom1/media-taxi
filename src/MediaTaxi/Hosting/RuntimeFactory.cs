using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Domain;
using MediaTaxi.Engine;
using MediaTaxi.Inventory;
using MediaTaxi.Media;
using MediaTaxi.Storage;
using MediaTaxi.Web;

namespace MediaTaxi.Hosting;

public static class RuntimeFactory
{
    public static WebApplication Create(TaxiOptions options, ActivityFeed feed, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
        builder.WebHost.UseUrls(options.Web.Listen);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(Enum.Parse<LogLevel>(options.LogLevel, true));
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter<ActivityLoggerProvider>(null, LogLevel.Warning);
        builder.Services.Configure<Microsoft.Extensions.Hosting.HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(15));
        builder.Services.AddSingleton(options); builder.Services.AddSingleton(feed);
        builder.Services.AddSingleton<RollingFileLogger>();
        builder.Services.AddSingleton<ILoggerProvider>(p => p.GetRequiredService<RollingFileLogger>());
        builder.Services.AddSingleton<ILoggerProvider>(new ActivityLoggerProvider(feed));
        builder.Services.AddSingleton(options.FileLog);
        builder.Services.AddSingleton(_ => new JobStore(options.Folders.State));
        builder.Services.AddSingleton<IMediaService, MediaService>();
        builder.Services.AddSingleton<InventoryService>();
        builder.Services.AddHostedService(p => p.GetRequiredService<InventoryService>());
        builder.Services.AddSingleton(p => new JobEngine(options, p.GetRequiredService<JobStore>(), p.GetRequiredService<IMediaService>(),
            p.GetRequiredService<InventoryService>(), p.GetRequiredService<ILogger<JobEngine>>(), fileLog: p.GetRequiredService<RollingFileLogger>(), activity: feed));
        builder.Services.AddSingleton<IApplicationView>(p => p.GetRequiredService<JobEngine>());
        builder.Services.AddHostedService(p => p.GetRequiredService<JobEngine>());
        configure?.Invoke(builder.Services);
        var app = builder.Build();
        try { DashboardEndpoints.Map(app, app.Services.GetRequiredService<IApplicationView>(), options.Ui); return app; }
        catch { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); throw; }
    }
}
