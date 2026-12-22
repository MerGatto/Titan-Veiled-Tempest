namespace TitanVT.Tools.TerrainGen.Imaging;

public sealed class Image
{
    public int Width, Height, Channels; // channels after decoding: 1, 3 or 4
    public float[] Data;                // row-major, top row first, 0..1 per channel

    public Image(int w, int h, int c)
    {
        Width = w;
        Height = h;
        Channels = c;
        Data = new float[w * h * c];
    }

    public float this[int x, int y, int c]
    {
        get => Data[(y * Width + x) * Channels + c];
        set => Data[(y * Width + x) * Channels + c] = value;
    }
}
