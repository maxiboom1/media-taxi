using System.IO.Pipes;
using System.Text.Json;
using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Domain;

namespace MediaTaxi.Management;

public sealed record ManagementRequest(string? Instance = null, long After = 0);
public sealed record ManagementSnapshot(string Instance, string Version, string ConfigPath, string State, string? Error,
    string? ConfigurationHash, TaxiOptions? Options, SystemSnapshot? System, long FirstSequence, long LastSequence,
    IReadOnlyList<ActivityEvent> Events, int ProcessId, double UptimeSeconds);

/// <summary>Local, bounded, read-only management protocol. No runtime commands are accepted.</summary>
public static class ServiceProtocol
{
    public const string ServiceName = "MediaTaxi";
    public const int MaximumMessageBytes = 40 * 1024 * 1024;
    public static string PipeName(string serviceName = ServiceName) => "MediaTaxi.Management." + serviceName;
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken ct)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (data.Length > MaximumMessageBytes) throw new InvalidDataException("Management message exceeded its size limit.");
        await stream.WriteAsync(BitConverter.GetBytes(data.Length), ct);
        await stream.WriteAsync(data, ct); await stream.FlushAsync(ct);
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct)
    {
        var prefix = new byte[4]; await stream.ReadExactlyAsync(prefix, ct);
        var size = BitConverter.ToInt32(prefix);
        if (size is < 1 or > MaximumMessageBytes) throw new InvalidDataException("Invalid management message length.");
        var data = new byte[size]; await stream.ReadExactlyAsync(data, ct);
        return JsonSerializer.Deserialize<T>(data, Json) ?? throw new InvalidDataException("Empty management message.");
    }
    public static async Task<ManagementSnapshot> QueryAsync(ManagementRequest request, CancellationToken ct, string serviceName = ServiceName)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(serviceName), PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(ct); await WriteAsync(pipe, request, ct);
        return await ReadAsync<ManagementSnapshot>(pipe, ct);
    }
}
