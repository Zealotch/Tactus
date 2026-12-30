using System.Text.Json.Serialization;

namespace Tactus.UI.Services;

public sealed record WindowPlacementState
{
    public double Left { get; init; }
    public double Top { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public bool IsMaximized { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(WindowPlacementState))]
internal sealed partial class UiJsonContext : JsonSerializerContext;
