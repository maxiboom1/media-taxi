namespace MediaTaxi.Desktop;

/// <summary>Approved embedded artwork; no dependence on the working directory or local configuration.</summary>
internal static class BrandAssets
{
    private static readonly int[] Sizes = [24, 28, 32, 40, 48, 64, 96, 128];
    public static int Pixels(int logical, int dpi) => Math.Max(1, (int)Math.Round(logical * dpi / 96d));
    public static int MarkResolution(int dpi) => Sizes.FirstOrDefault(size => size >= Pixels(24, dpi), Sizes[^1]);
    private static Stream Resource(string filename) => typeof(BrandAssets).Assembly.GetManifestResourceStream("MediaTaxi.Branding." + filename)
        ?? throw new InvalidDataException("Missing embedded brand artwork: " + filename);
    public static Bitmap LoadMark(int dpi)
    {
        using var stream = Resource($"media-taxi-icon-{MarkResolution(dpi)}.png");
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }
    public static Icon LoadIcon(int size)
    {
        using var stream = Resource("media-taxi.ico");
        using var icon = new Icon(stream, size, size);
        return (Icon)icon.Clone();
    }
}
