namespace ShipRight.Desktop.Services;

/// <summary>The main window's title: the product name and the version running (build metadata after '+' is left out).</summary>
public static class WindowTitle
{
    public static string For(string? version, bool elevated = false)
    {
        var v = (version ?? "").Split('+')[0].Trim();
        var name = v.Length == 0 ? "ShipRight" : $"ShipRight {v}";
        return elevated ? $"Administrator: {name}" : name;
    }
}
