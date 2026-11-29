using Microsoft.Win32;
using MediaTaxi.Management;
using System.Text.RegularExpressions;

namespace MediaTaxi.Desktop;

internal static class ServiceRegistration
{
    public static string? ConfigurationPath()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceProtocol.ServiceName);
        return ParseConfiguration(key?.GetValue("ImagePath") as string);
    }
    internal static string? ParseConfiguration(string? command)
    {
        if (command is null) return null;
        var executable = Regex.Match(command, "^\\s*\"([^\"]+)\"\\s", RegexOptions.CultureInvariant);
        var config = Regex.Match(command, "(?:^|\\s)--config\\s+\"([^\"]+)\"", RegexOptions.CultureInvariant);
        if (!executable.Success || !string.Equals(Path.GetFileName(executable.Groups[1].Value), "MediaTaxi.Service.exe", StringComparison.OrdinalIgnoreCase) || !config.Success)
            throw new InvalidDataException("MediaTaxi service registration is invalid. Repair it using Install-Service.ps1.");
        return Path.GetFullPath(config.Groups[1].Value);
    }
}
