namespace ZenDroid.Services;

internal static class ScrcpyDisplayArguments
{
    internal static string BuildNewDisplayArgument(int width, int height, int dpi)
    {
        var size = width > 0 && height > 0 ? $"{width}x{height}" : string.Empty;
        var density = dpi > 0 ? $"/{dpi}" : string.Empty;
        var dimensions = size + density;
        return dimensions.Length == 0 ? "--new-display" : $"--new-display={dimensions}";
    }
}