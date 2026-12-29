using System.Text.Json;

namespace WinDock.Tray;

internal sealed record DiagnosticsInfo(string Version, Version Windows, string Server, int? Port, int? SecurePort, int? SecureSessions, StartupState Startup);

/// <summary>The text behind "Copy diagnostics". No addresses, PINs or names, because people post it publicly.</summary>
internal static class Diagnostics
{
    internal static string Build(DiagnosticsInfo info, IReadOnlyList<string> log) => string.Join(Environment.NewLine, new[]
    {
        $"WinDock {info.Version}",
        // Windows 11 still calls itself version 10; only the build number tells them apart.
        $"Windows {(info.Windows.Build >= 22000 ? 11 : 10)} ({info.Windows.Major}.{info.Windows.Minor}.{info.Windows.Build})",
        $"Server: {info.Server}",
        $"Ports: {info.Port?.ToString() ?? "unknown"}{(info.SecurePort is { } secure ? $", secure {secure}" : "")}",
        $"Active secure sessions: {info.SecureSessions?.ToString() ?? "unknown"}",
        $"Start with Windows: {info.Startup switch
        {
            StartupState.On => "on",
            StartupState.BlockedByWindows => "switched off in Windows' settings",
            _ => "off",
        }}",
        "",
        "Log:",
    }.Concat(log.Count > 0 ? log : ["(empty)"]));

    internal static (int? SecurePort, int? SecureSessions) ReadServer(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            int? Read(string name) => document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out var number) && number >= 0 ? number : null;
            return (Read("managedPort"), Read("secureSessions"));
        }
        catch (JsonException) { return (null, null); }
    }
}
