namespace AudioStreamingApp.Models;

public sealed class ProcessItem
{
    public required int ProcessId { get; init; }
    public required string ProcessName { get; init; }
    public required string WindowTitle { get; init; }

    // public string DisplayName => $"{ProcessName} ({ProcessId}) - {WindowTitle}";
    public string DisplayName => $"{WindowTitle}";
}
