using MediaTaxi.Configuration;
using MediaTaxi.Management;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Service;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            string Value(string key, string fallback)
            {
                var i = Array.IndexOf(args, key);
                if (i < 0) return fallback;
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) throw new InvalidDataException(key + " requires a value.");
                return args[i + 1];
            }
            if (args.Contains("--version")) { Console.WriteLine("Media Taxi " + AppVersion.Current); return 0; }
            var config = Path.GetFullPath(Value("--config", Path.Combine(AppContext.BaseDirectory, "media-taxi.ini")));
            var name = Value("--service-name", ServiceProtocol.ServiceName);
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9_.-]{1,80}$")) throw new InvalidDataException("Invalid service name.");
            if (args.Contains("--validate-config")) { OptionsLoader.Load(config); Console.WriteLine("Configuration valid: " + config); return 0; }
            if (args.Contains("--status"))
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var snapshot = await ServiceProtocol.QueryAsync(new(), deadline.Token, name);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(snapshot with { Events = [] }, ServiceProtocol.Json)); return 0;
            }
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], ContentRootPath = AppContext.BaseDirectory });
            builder.Services.AddWindowsService(o => o.ServiceName = name);
            builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(40));
            builder.Logging.ClearProviders(); builder.Logging.AddEventLog(o => o.SourceName = name);
            builder.Services.AddSingleton(new ServiceSettings(config, name));
            builder.Services.AddHostedService<ServiceSupervisor>();
            using var host = builder.Build(); await host.RunAsync(); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
