using System;
using System.Collections.Generic;

namespace S1CoopTalk
{
    /// <summary>
    /// Paper, printed letters and police photos, worked out pixel by pixel. Nothing here touches the game, so the slow
    /// parts can run beside it. All pictures are RGBA with the lowest line first, the way textures want them.
    /// </summary>
    public static class Paper
    {
        private const float Grid = 10f;

        // One letter is a list of shapes that add ink or take it away, the later ones on top. A letter is 10 units high.
        private sealed class Letter
        {
            public float Width;
            public readonly List<(bool ink, float[] points)> Shapes = new List<(bool, float[])>();

            public Letter Ink(params float[] points)
            {
                Shapes.Add((true, points));
                return this;
            }

            public Letter Cut(params float[] points)
            {
                Shapes.Add((false, points));
                return this;
            }

            public Letter Bar(float left, float top, float right, float bottom) => Ink(left, top, right, top, right, bottom, left, bottom);

            public Letter Gap(float left, float top, float right, float bottom) => Cut(left, top, right, top, right, bottom, left, bottom);

            public bool Has(float x, float y)
            {
                for (int i = Shapes.Count - 1; i >= 0; i--)
                    if (Inside(Shapes[i].points, x, y))
                        return Shapes[i].ink;
                return false;
            }
        }

        private static float[] Octagon(float left, float top, float right, float bottom, float corner) => new[]
        {
            left + corner, top, right - corner, top, right, top + corner, right, bottom - corner,
            right - corner, bottom, left + corner, bottom, left, bottom - corner, left, top + corner,
        };

        private static bool Inside(float[] p, float x, float y)
        {
            bool inside = false;
            for (int i = 0, j = p.Length - 2; i < p.Length; j = i, i += 2)
                if (p[i + 1] > y != p[j + 1] > y && x < (p[j] - p[i]) * (y - p[i + 1]) / (p[j + 1] - p[i + 1]) + p[i])
                    inside = !inside;
            return inside;
        }

        private static Letter Make(char c)
        {
            var l = new Letter { Width = 6.8f };
            switch (c)
            {
                case 'P':
                case 'R':
                    l.Ink(0.7f, 0f, 5.5f, 0f, 6.8f, 1.3f, 6.8f, 4.7f, 5.5f, 6f, 0.7f, 6f).Cut(Octagon(2.6f, 1.2f, 4.6f, 4.8f, 0.45f));
                    l.Bar(0.7f, 0f, 2.9f, 10f).Bar(0f, 0f, 2f, 1.15f).Bar(0f, 8.85f, 3.6f, 10f);
                    if (c == 'P')
                        return l;
                    l.Ink(3.1f, 5.4f, 5.2f, 5.4f, 6.5f, 8.85f, 7.3f, 8.85f, 7.3f, 10f, 4.8f, 10f);
                    l.Width = 7.3f;
                    return l;
                case 'B':
                    l.Ink(0.7f, 0f, 5.2f, 0f, 6.4f, 1.2f, 6.4f, 3.9f, 5.6f, 4.8f, 6.8f, 5.9f, 6.8f, 8.7f, 5.5f, 10f, 0.7f, 10f);
                    l.Cut(Octagon(2.6f, 1.2f, 4.3f, 4.1f, 0.4f)).Cut(Octagon(2.6f, 5.4f, 4.6f, 8.8f, 0.45f));
                    return l.Bar(0.7f, 0f, 2.9f, 10f).Bar(0f, 0f, 2f, 1.15f).Bar(0f, 8.85f, 2f, 10f);
                case 'D':
                    l.Ink(0.7f, 0f, 5.2f, 0f, 6.8f, 1.6f, 6.8f, 8.4f, 5.2f, 10f, 0.7f, 10f).Cut(Octagon(2.6f, 1.2f, 4.6f, 8.8f, 0.5f));
                    return l.Bar(0.7f, 0f, 2.9f, 10f).Bar(0f, 0f, 2f, 1.15f).Bar(0f, 8.85f, 2f, 10f);
                case 'O':
                    return l.Ink(Octagon(0f, 0f, 6.8f, 10f, 1.6f)).Cut(Octagon(2.2f, 1.2f, 4.6f, 8.8f, 0.5f));
                case 'C':
                case 'Ç':
                    l.Ink(Octagon(0f, 0f, 6.8f, 10f, 1.6f)).Cut(Octagon(2.2f, 1.2f, 4.6f, 8.8f, 0.5f)).Gap(4.4f, 3.7f, 7f, 6.3f);
                    return c == 'Ç' ? l.Ink(2.9f, 9.9f, 4.4f, 9.9f, 4.4f, 10.5f, 5.1f, 11f, 5.1f, 12f, 4.4f, 12.6f, 2.4f, 12.6f, 2.4f, 11.8f, 3.7f, 11.8f, 3.7f, 11.2f, 2.9f, 11.2f) : l;
                case 'U':
                    l.Width = 7.4f;
                    l.Ink(0.7f, 0f, 2.9f, 0f, 2.9f, 8.3f, 3.4f, 8.8f, 4.3f, 8.8f, 4.9f, 8.3f, 4.9f, 0f, 6.7f, 0f, 6.7f, 8.5f, 5.3f, 10f, 2.1f, 10f, 0.7f, 8.5f);
                    return l.Bar(0f, 0f, 3.5f, 1.15f).Bar(4.3f, 0f, 7.4f, 1.15f);
                case 'A':
                    l.Width = 8f;
                    l.Ink(2.7f, 0f, 5.2f, 0f, 7.4f, 10f, 5.1f, 10f, 4.7f, 7.9f, 2.6f, 7.9f, 2.2f, 10f, 0.6f, 10f).Cut(3.65f, 2.4f, 4.45f, 6.7f, 2.85f, 6.7f);
                    return l.Bar(0f, 8.85f, 2.9f, 10f).Bar(4.4f, 8.85f, 8f, 10f);
                case 'S':
                    l.Ink(Octagon(0f, 0f, 6.7f, 10f, 1.5f)).Gap(2.2f, 1.2f, 4.5f, 4.2f).Gap(4.4f, 2.9f, 7f, 4.2f);
                    l.Gap(2.2f, 5.8f, 4.5f, 8.8f).Gap(-1f, 5.8f, 2.3f, 7.1f);
                    return l.Cut(6.7f, 4f, 6.7f, 5.6f, 5.2f, 4.1f).Cut(0f, 4.4f, 1.5f, 5.9f, 0f, 5.9f);
                case 'E':
                    l.Bar(0.7f, 0f, 2.9f, 10f).Bar(0f, 0f, 6.4f, 1.2f).Bar(0f, 8.8f, 6.6f, 10f).Bar(2.8f, 4.4f, 4.6f, 5.6f);
                    l.Width = 6.6f;
                    return l.Bar(5f, 0f, 6.4f, 3f).Bar(5.2f, 7f, 6.6f, 10f).Bar(4f, 3.6f, 5f, 6.4f);
                case 'T':
                    l.Width = 7.4f;
                    return l.Bar(2.6f, 0f, 4.8f, 10f).Bar(0f, 0f, 7.4f, 1.2f).Bar(0f, 0f, 1.3f, 3.2f).Bar(6.1f, 0f, 7.4f, 3.2f).Bar(1.7f, 8.85f, 5.7f, 10f);
                case 'N':
                    l.Width = 8f;
                    l.Bar(0.8f, 0f, 2.3f, 10f).Bar(5.8f, 0f, 7.3f, 10f).Ink(0.8f, 0f, 3.3f, 0f, 7.3f, 10f, 4.9f, 10f);
                    return l.Bar(0f, 0f, 2.6f, 1.15f).Bar(4.9f, 0f, 8f, 1.15f).Bar(0f, 8.85f, 3.1f, 10f);
                case 'W':
                    l.Width = 11f;
                    l.Ink(0.7f, 0f, 3f, 0f, 4.1f, 6.6f, 4.9f, 2f, 6.5f, 2f, 7.4f, 6.6f, 8.5f, 0f, 10.2f, 0f, 8.1f, 10f, 6.3f, 10f, 5.4f, 5.4f, 4.5f, 10f, 2.7f, 10f);
                    return l.Bar(0f, 0f, 3.6f, 1.15f).Bar(7.6f, 0f, 11f, 1.15f);
                case '-':
                    l.Width = 3.4f;
                    return l.Bar(0f, 4.3f, 3.4f, 6f);
                default:
                    l.Width = 3f;
                    return l;
            }
        }

        /// <summary>A headline in heavy wood type, slightly worn. The word fills the whole width.</summary>
        /// <param name="wear">0 is freshly printed, 1 has lost much of its ink.</param>
        public static byte[] Lettering(string word, int width, int height, float wear, int seed)
        {
            const float space = 0.75f;
            var letters = new List<Letter>();
            float units = -space;
            bool low = word.IndexOf('Ç') >= 0;
            foreach (char c in word)
            {
                Letter l = Make(c);
                letters.Add(l);
                units += l.Width + space;
            }
            float tall = low ? Grid + 2.6f : Grid;
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int hits = 0;
                    for (int s = 0; s < 16; s++)
                    {
                        float ux = (x + (s % 4 + 0.5f) / 4f) / width * units, uy = (y + (s / 4 + 0.5f) / 4f) / height * tall;
                        foreach (Letter l in letters)
                        {
                            if (ux < l.Width + space)
                            {
                                if (l.Has(ux, uy))
                                    hits++;
                                break;
                            }
                            ux -= l.Width + space;
                        }
                    }
                    if (hits == 0)
                        continue;
                    float grain = Noise(x / 2.3f, y / 2.3f, seed) * 0.6f + Noise(x / 17f, y / 13f, seed + 1) * 0.4f;
                    float ink = Clamp((grain - wear * 0.62f) / 0.12f + 0.4f);
                    int at = ((height - 1 - y) * width + x) * 4;
                    pixels[at] = pixels[at + 1] = pixels[at + 2] = 255;
                    pixels[at + 3] = (byte)(hits / 16f * ink * 255f);
                }
            return pixels;
        }

        /// <summary>Old paper with fold lines, stains and a torn edge, for the wanted poster.</summary>
        public static byte[] Old(int width, int height, int seed)
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    float cloud = Noise(x / 170f, y / 170f, seed) * 0.55f + Noise(x / 61f, y / 61f, seed + 1) * 0.3f + Noise(x / 19f, y / 19f, seed + 2) * 0.15f;
                    float grain = Noise(x / 1.7f, y / 1.7f, seed + 3) - 0.5f;
                    float edge = Math.Min(Math.Min(x, width - 1 - x), Math.Min(y, height - 1 - y));
                    float tear = 5f + Noise(x / 23f, y / 23f, seed + 4) * 11f + Noise(x / 5f, y / 5f, seed + 5) * 4f;
                    float light = 1.02f - (cloud - 0.3f) * 0.32f + grain * 0.05f;
                    light -= 0.34f * (float)Math.Exp(-(edge - tear) / 26f);
                    light += Fold(x - width * 0.5f - (Noise(y / 90f, 3f, seed) - 0.5f) * 5f) + Fold(y - height * 0.335f - (Noise(x / 90f, 5f, seed) - 0.5f) * 5f)
                        + Fold(y - height * 0.668f - (Noise(x / 90f, 9f, seed) - 0.5f) * 5f);
                    float r = 226f * light, g = 201f * light - cloud * 6f, b = 153f * light - cloud * 16f;

                    // A ring left by a mug.
                    float dx = x - width * 0.86f, dy = y - height * 0.93f, ring = Math.Abs((float)Math.Sqrt(dx * dx + dy * dy) - width * 0.115f);
                    float coffee = Clamp(1f - ring / 5f) * Clamp(Noise(x / 27f, y / 27f, seed + 6) * 1.7f - 0.5f) * 0.32f;
                    r -= 95f * coffee;
                    g -= 110f * coffee;
                    b -= 105f * coffee;

                    float paper = Clamp((edge - tear) / 1.6f + 0.5f);
                    Put(pixels, width, height, x, y, 38f + (r - 38f) * paper, 32f + (g - 32f) * paper, 28f + (b - 28f) * paper);
                }
            return pixels;
        }

        // A crease catches light on one side and throws a small shadow on the other.
        private static float Fold(float distance)
        {
            float d = Math.Abs(distance);
            return d > 9f ? 0f : (distance > 0f ? -0.085f : 0.06f) * (1f - d / 9f);
        }

        /// <summary>A page out of a ruled school notebook, with the holes at the left.</summary>
        /// <param name="firstLine">Where the first blue line runs, counted from the top.</param>
        public static byte[] Ruled(int width, int height, int firstLine, int lineHeight, int margin, int seed)
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    float cloud = Noise(x / 140f, y / 140f, seed), grain = Noise(x / 1.6f, y / 1.6f, seed + 1) - 0.5f;
                    float light = 1f - cloud * 0.045f + grain * 0.025f - 0.07f * Clamp(1f - x / (width * 0.09f)) - 0.05f * Clamp((y - height * 0.9f) / (height * 0.1f));
                    float r = 250f * light, g = 247f * light, b = 236f * light;
                    if (y >= firstLine && (y - firstLine) % lineHeight < 2)
                    {
                        r = r * 0.62f + 148f * 0.38f;
                        g = g * 0.62f + 182f * 0.38f;
                        b = b * 0.62f + 224f * 0.38f;
                    }
                    if (x >= margin && x < margin + 2)
                    {
                        r = r * 0.45f + 226f * 0.55f;
                        g = g * 0.45f + 120f * 0.55f;
                        b = b * 0.45f + 124f * 0.55f;
                    }
                    for (int hole = 0; hole < 3; hole++)
                    {
                        float dx = x - margin * 0.45f, dy = y - height * (0.14f + 0.36f * hole), d = (float)Math.Sqrt(dx * dx + dy * dy), size = margin * 0.17f;
                        float shade = Clamp(1f - Math.Abs(d - size) / 4f) * 0.14f, open = Clamp(size - d + 0.5f);
                        r = (r * (1f - shade)) * (1f - open) + 26f * open;
                        g = (g * (1f - shade)) * (1f - open) + 27f * open;
                        b = (b * (1f - shade)) * (1f - open) + 32f * open;
                    }
                    Put(pixels, width, height, x, y, r, g, b);
                }
            return pixels;
        }

        /// <summary>
        /// Turns a portrait in front of one flat color into a police photo: faded brown, with height lines on the wall
        /// behind the person. Returns how much of the picture the person fills.
        /// </summary>
        public static float PolicePhoto(byte[] pixels, int size, byte wallR, byte wallG, byte wallB, int seed)
        {
            int person = 0;
            for (int row = 0; row < size; row++)
                for (int x = 0; x < size; x++)
                {
                    int at = (row * size + x) * 4, y = size - 1 - row;
                    bool wall = Math.Abs(pixels[at] - wallR) + Math.Abs(pixels[at + 1] - wallG) + Math.Abs(pixels[at + 2] - wallB) < 10;
                    float r = pixels[at], g = pixels[at + 1], b = pixels[at + 2];
                    if (wall)
                    {
                        int step = size / 8, line = (y + step / 2) % step;
                        bool major = (y + step / 2) / step % 2 == 0;
                        float ink = line < 2 && (major || x < size / 7 || x > size * 6 / 7) ? major ? 0.5f : 0.38f : 0f;
                        r -= r * ink;
                        g -= g * ink;
                        b -= b * ink;
                    }
                    else
                        person++;
                    float gray = r * 0.32f + g * 0.55f + b * 0.13f;
                    float across = (x - size / 2f) / size, up = (y - size / 2f) / size;
                    float light = 1.06f - (across * across + up * up) * 0.75f + (Noise(x / 1.5f, y / 1.5f, seed) - 0.5f) * 0.1f;
                    gray = 128f + (gray - 128f) * 1.12f;
                    // A little of the real color stays, so the clothes are still theirs.
                    r = (gray * 1.03f * 0.78f + r * 0.22f) * light;
                    g = (gray * 0.93f * 0.78f + g * 0.22f) * light;
                    b = (gray * 0.76f * 0.78f + b * 0.22f) * light;
                    pixels[at] = Byte(r);
                    pixels[at + 1] = Byte(g);
                    pixels[at + 2] = Byte(b);
                    pixels[at + 3] = 255;
                }
            return person / (float)(size * size);
        }

        /// <summary>Stands in when no portrait could be taken.</summary>
        public static byte[] Nobody(int size, byte wallR, byte wallG, byte wallB)
        {
            var pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size - 0.5f, v = (y + 0.5f) / size;
                    float head = u * u / (0.15f * 0.15f) + (v - 0.4f) * (v - 0.4f) / (0.2f * 0.2f);
                    float shoulders = u * u / (0.36f * 0.36f) + (v - 1.02f) * (v - 1.02f) / (0.36f * 0.36f);
                    bool neck = Math.Abs(u) < 0.075f && v > 0.5f && v < 0.75f, body = head < 1f || shoulders < 1f || neck;
                    Put(pixels, size, size, x, y, body ? 62f : wallR, body ? 58f : wallG, body ? 54f : wallB);
                }
            return pixels;
        }

        /// <summary>
        /// Puts a picture on white cardboard for a square texture that is stretched over a frame of another shape later.
        /// </summary>
        /// <param name="rgb">The picture, three bytes for each pixel.</param>
        public static byte[] OnMat(byte[] rgb, int width, int height, int size, float frameWidthToHeight)
        {
            const float border = 0.07f, line = 0.006f;
            float room = 1f - 2f * border, shape = (float)width / height / frameWidthToHeight;
            float w = shape >= 1f ? room : room * shape, h = shape >= 1f ? room / shape : room;
            var pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = ((x + 0.5f) / size - 0.5f) / w + 0.5f, v = ((y + 0.5f) / size - 0.5f) / h + 0.5f;
                    int at = (y * size + x) * 4;
                    pixels[at + 3] = 255;
                    if (u < 0f || u >= 1f || v < 0f || v >= 1f)
                    {
                        bool edge = u > -line / w && u < 1f + line / w && v > -line / h && v < 1f + line / h;
                        float tone = edge ? 150f : 236f + (Noise(x / 2f, y / 2f, 11) - 0.5f) * 5f;
                        pixels[at] = Byte(tone);
                        pixels[at + 1] = Byte(tone * 0.985f);
                        pixels[at + 2] = Byte(tone * 0.95f);
                        continue;
                    }
                    float px = Math.Max(0f, u * width - 0.5f), py = Math.Max(0f, v * height - 0.5f);
                    int x0 = Math.Min((int)px, width - 1), y0 = Math.Min((int)py, height - 1), x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
                    float fx = px - x0, fy = py - y0;
                    for (int c = 0; c < 3; c++)
                    {
                        float low = rgb[(y0 * width + x0) * 3 + c] * (1f - fx) + rgb[(y0 * width + x1) * 3 + c] * fx;
                        float high = rgb[(y1 * width + x0) * 3 + c] * (1f - fx) + rgb[(y1 * width + x1) * 3 + c] * fx;
                        pixels[at + c] = Byte(low * (1f - fy) + high * fy);
                    }
                }
            return pixels;
        }

        /// <summary>Lifts a picture that came out nearly black, for example outside at night.</summary>
        public static void Brighten(byte[] pixels, int channels)
        {
            var counts = new int[256];
            int samples = 0;
            for (int i = 0; i + 2 < pixels.Length; i += channels * 7)
            {
                counts[Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]))]++;
                samples++;
            }
            int seen = 0, bright = 255;
            while (bright > 0 && seen < samples * 0.03f)
                seen += counts[bright--];
            if (bright >= 105 || bright < 3)
                return;
            float power = Math.Max(0.55f, (float)(Math.Log(105f / 255f) / Math.Log(bright / 255f)));
            var table = new byte[256];
            for (int i = 0; i < 256; i++)
                table[i] = Byte((float)Math.Pow(i / 255f, power) * 255f);
            for (int i = 0; i < pixels.Length; i++)
                if (channels == 3 || i % 4 != 3)
                    pixels[i] = table[pixels[i]];
        }

        private static void Put(byte[] pixels, int width, int height, int x, int y, float r, float g, float b)
        {
            int at = ((height - 1 - y) * width + x) * 4;
            pixels[at] = Byte(r);
            pixels[at + 1] = Byte(g);
            pixels[at + 2] = Byte(b);
            pixels[at + 3] = 255;
        }

        private static byte Byte(float v) => (byte)(v < 0f ? 0f : v > 255f ? 255f : v + 0.5f);
        private static float Clamp(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        // Smooth random values between 0 and 1, the same for the same place and seed.
        private static float Noise(float x, float y, int seed)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            float top = Random(ix, iy, seed) * (1f - fx) + Random(ix + 1, iy, seed) * fx;
            float bottom = Random(ix, iy + 1, seed) * (1f - fx) + Random(ix + 1, iy + 1, seed) * fx;
            return top * (1f - fy) + bottom * fy;
        }

        private static float Random(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xffff) / 65535f;
            }
        }
    }
}
