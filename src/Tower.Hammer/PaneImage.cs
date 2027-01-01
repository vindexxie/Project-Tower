using System.Runtime.InteropServices;

namespace Tower.Hammer;

internal static class PaneImage
{
    internal static byte[] Encode(int[] pixels, int width, int height)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0x4D42);
        writer.Write(54 + pixels.Length * 4); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(width); writer.Write(height);
        writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(0); writer.Write(pixels.Length * 4);
        writer.Write(new byte[16]);
        writer.Write(MemoryMarshal.AsBytes(pixels.AsSpan()));
        return stream.ToArray();
    }

    internal static bool HasContent(int[] pixels, int width, int height)
    {
        // Hardware viewports can return a black frame with only a small "camera" label.
        // The BMP is bottom-up. The title strip is at the END of the buffer.
        // Reserve 48 physical pixels for a scaled label and ignore the frame edges.
        if (width is < 32 or > 4096 || height is < 64 or > 4096 || pixels.Length != width * height) return false;
        int body = height - 48 - 4;
        int bands = 0;
        for (int band = 0; band < 4; band++)
        {
            int first = 4 + band * body / 4, end = 4 + (band + 1) * body / 4;
            int changed = 0;
            for (int y = first; y < end; y++)
            {
                int start = y * width;
                int sample = pixels[start + width / 2] & 0xffffff;
                for (int x = 4; x < width - 4; x++)
                    if ((pixels[start + x] & 0xffffff) != sample) changed++;
            }
            if (changed >= Math.Max(width / 4, (end - first) * (width - 8) / 100)) bands++;
        }
        return bands >= 2;
    }
}
