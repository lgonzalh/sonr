using System.Drawing.Drawing2D;

namespace Sonr.App;

internal static class EmbeddedAssets
{
    public static Image Image(string name)
    {
        using var resource = typeof(EmbeddedAssets).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"No se encontró el recurso {name}.");
        using var source = new Bitmap(resource);
        return new Bitmap(source);
    }

    public static string FaviconDataUri()
    {
        using var resource = typeof(EmbeddedAssets).Assembly.GetManifestResourceStream("favicon.png")!;
        using var memory = new MemoryStream();
        resource.CopyTo(memory);
        return "data:image/png;base64," + Convert.ToBase64String(memory.ToArray());
    }

    public static void MakeCircular(PictureBox picture)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(0, 0, picture.Width, picture.Height);
        picture.Region = new Region(path);
    }
}
