using System;

namespace Client.Envir
{
    // Verified map tile sets store half coverage as alternating dark and transparent texels.
    internal static class MapTileShadow
    {
        private const uint Checker = 0xdd77dd77, ReverseChecker = 0x77dd77dd;
        private const int TreeTint = 0x0800, LeafEdgeTint = 0x0861;

        // The source checker estimates coverage; soften the rendered projection only.
        // E.g. a complete checker is detected as 128, but drawn with alpha 96/255.
        internal static uint RenderAlpha(byte coverage) => (uint)((coverage * 3 + 2) / 4);

        // Transfers shadow samples into a separate alpha mask. Retained BC1 texels keep
        // their original endpoints and selectors, including foliage in mixed blocks.
        internal static byte[] Extract(byte[] bc1, int width, int height, out uint colour, bool requireStrongEvidence = false)
        {
            int columns = width / 4, rows = height / 4;
            var coverage = new uint[columns * rows];
            int tree = 0, edge = 0, odd = 0, even = 0;
            bool strongEvidence = false;
            for (int block = 0; block < coverage.Length; block++)
            {
                int offset = block * 8;
                uint selectors = BitConverter.ToUInt32(bc1, offset + 4);
                coverage[block] = GetCoverage(bc1, offset);
                int tint = ReadColour(bc1, offset + 2);
                if (coverage[block] == uint.MaxValue) continue;
                if (requireStrongEvidence && !strongEvidence && coverage[block] == 0x80808080u)
                {
                    // Unknown art needs adjacent complete blocks of the same tint and phase.
                    strongEvidence = (block % columns != 0 && IsMatchingFullBlock(bc1, block - 1, tint, selectors))
                        || (block >= columns && IsMatchingFullBlock(bc1, block - columns, tint, selectors));
                }
                if (tint == TreeTint) tree++; else edge++;
                if ((selectors & ReverseChecker) == ReverseChecker) even++; else odd++;
            }

            if (requireStrongEvidence && !strongEvidence) { colour = 0; return null; }
            if (tree == 0 && edge == 0)
            {
                // A thin strip may contain no pure 4x4 block. Require at least two
                // complete 2x2 checks in the same palette before treating it as shadow.
                tree = CountMixedChecks(bc1, TreeTint);
                edge = CountMixedChecks(bc1, LeafEdgeTint);
                if (Math.Max(tree, edge) < 2)
                {
                    // A wood wall strip can split its dark samples between red and
                    // blue BC1 endpoints. Require an exact red check and a second
                    // complete check in the same palette and phase.
                    int woodPhase = FindQuantizedWoodPhase(bc1);
                    if (woodPhase == 0) { colour = 0; return null; }
                    tree = 1;
                    if (woodPhase == 9) even++; else odd++;
                }
            }

            colour = ToRgb(tree >= edge ? TreeTint : LeafEdgeTint);
            int phase = even > odd ? 9 : 6;
            var alpha = new byte[width * height];
            for (int block = 0; block < coverage.Length; block++)
            {
                int offset = block * 8;
                int x = block % columns, y = block / columns;
                int start = (y * width + x) * 4;
                uint value = coverage[block];
                if (value != uint.MaxValue)
                {
                    for (int row = 0; row < 4; row++)
                    for (int col = 0; col < 4; col++)
                        alpha[start + row * width + col] = (byte)(value >> ((row / 2 * 2 + col / 2) * 8));
                    for (int row = 0; row < 4; row++) bc1[offset + 4 + row] = 0xff;
                    continue;
                }

                int first = ReadColour(bc1, offset), second = ReadColour(bc1, offset + 2);
                if (first > second) continue; // Four-colour BC1 cannot contain transparent samples.

                bool nearShadow = false;
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(rows - 1, y + 1); ny++)
                for (int nx = Math.Max(0, x - 1); nx <= Math.Min(columns - 1, x + 1); nx++)
                    nearShadow |= coverage[ny * columns + nx] != uint.MaxValue;
                if (requireStrongEvidence && !nearShadow) continue;

                uint a = ToRgb(first), b = ToRgb(second);
                uint ab = ((a & 0xfefefe) >> 1) + ((b & 0xfefefe) >> 1) + (a & b & 0x010101);
                int dark = (IsShadowColour(a, colour, nearShadow) ? 1 : 0)
                    | (IsShadowColour(b, colour, nearShadow) ? 2 : 0)
                    | (IsShadowColour(ab, colour, nearShadow) ? 4 : 0);

                uint selectors = BitConverter.ToUInt32(bc1, offset + 4);
                uint updated = selectors;
                for (int row = 0; row < 4; row += 2)
                for (int col = 0; col < 4; col += 2)
                {
                    int shift = row * 8 + col * 2;
                    int q = GetQuadrant(selectors, shift);
                    int transparent = 0, darkSamples = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        int selector = q >> (i * 2) & 3;
                        if (selector == 3) transparent |= 1 << i;
                        else if ((dark & (1 << selector)) != 0) darkSamples |= 1 << i;
                    }

                    // A complete checker of the established tint can have either phase.
                    // At a leaf boundary the compressor can use a darker green/black
                    // endpoint instead: require a complete checker in the seeded
                    // phase, plus a matching selector, known sample or nearby seed.
                    int samples = 0;
                    bool full = (darkSamples == 6 && transparent == 9) || (darkSamples == 9 && transparent == 6);
                    if (!full && odd + even > 0 && transparent == (15 ^ phase))
                    {
                        int firstDot = q >> (phase == 6 ? 2 : 0) & 3;
                        int secondDot = q >> (phase == 6 ? 4 : 6) & 3;
                        uint firstRgb = firstDot == 0 ? a : firstDot == 1 ? b : ab;
                        uint secondRgb = secondDot == 0 ? a : secondDot == 1 ? b : ab;
                        if (IsCompressedEdge(firstRgb) && IsCompressedEdge(secondRgb)
                            && (firstDot == secondDot || darkSamples != 0 || nearShadow))
                        {
                            darkSamples = phase;
                            full = true;
                        }
                    }
                    if (full) samples = 2;
                    else
                    {
                        darkSamples &= phase;
                        if ((transparent & (15 ^ phase)) == 0 || darkSamples == 0) continue;
                        samples = darkSamples == phase ? 2 : nearShadow ? 1 : 0;
                    }
                    if (samples == 0) continue;

                    int mask = darkSamples | transparent;
                    int available = CountBits(mask);
                    byte opacity = (byte)((255 * samples + available / 2) / available);
                    int pixel = start + row * width + col;
                    for (int i = 0; i < 4; i++)
                    {
                        if ((mask & (1 << i)) != 0) alpha[pixel + i % 2 + i / 2 * width] = opacity;
                        if ((darkSamples & (1 << i)) != 0) updated |= 3u << (shift + i % 2 * 2 + i / 2 * 8);
                    }
                }
                for (int row = 0; row < 4; row++) bc1[offset + 4 + row] = (byte)(updated >> (row * 8));
            }
            return alpha;
        }

        // Only for verified tiles with shadows baked over opaque art. A transparent mask
        // cannot recover the substrate there; reconstruct it from the two lit samples.
        internal static uint[] SoftenBaked(byte[] bc1, int width, int height, int visibleWidth, int visibleHeight)
        {
            if (visibleWidth < 3 || visibleHeight < 3) return null;
            var source = new uint[width * height];
            var palette = new uint[4];
            for (int blockY = 0; blockY < height / 4; blockY++)
            for (int blockX = 0; blockX < width / 4; blockX++)
            {
                int offset = (blockY * (width / 4) + blockX) * 8;
                int first = ReadColour(bc1, offset), second = ReadColour(bc1, offset + 2);
                uint a = ToRgb(first), b = ToRgb(second);
                palette[0] = 0xff000000 | a;
                palette[1] = 0xff000000 | b;
                palette[2] = 0xff000000 | (first > second ? MixRgb(a, b, 2, 1) : MixRgb(a, b, 1, 1));
                palette[3] = first > second ? 0xff000000 | MixRgb(a, b, 1, 2) : 0;
                uint selectors = BitConverter.ToUInt32(bc1, offset + 4);
                for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    source[(blockY * 4 + y) * width + blockX * 4 + x] = palette[selectors >> (y * 8 + x * 2) & 3];
            }

            var checks = new byte[source.Length];
            for (int y = 0; y < visibleHeight - 1; y++)
            for (int x = 0; x < visibleWidth - 1; x++)
            {
                int i = y * width + x;
                uint a = source[i], b = source[i + 1], c = source[i + width], d = source[i + width + 1];
                int phase = 1 + ((x + y) & 1);
                if (BakedDark(a) && BakedDark(d) && BakedLight(b) && BakedLight(c)) checks[i] = (byte)phase;
                if (BakedDark(b) && BakedDark(c) && BakedLight(a) && BakedLight(d)) checks[i] = (byte)(3 - phase);
            }

            uint[] result = null;
            uint opacity = RenderAlpha(128);
            for (int y = 0; y < visibleHeight - 1; y++)
            for (int x = 0; x < visibleWidth - 1; x++)
            {
                int i = y * width + x;
                int phase = checks[i];
                // Require a same-phase overlapping window. Isolated opaque details,
                // transparency, and padded pixels aren't treated as a baked shadow.
                if (phase == 0 || !(x > 0 && checks[i - 1] == phase || checks[i + 1] == phase
                    || y > 0 && checks[i - width] == phase || checks[i + width] == phase)) continue;

                if (result == null) result = (uint[])source.Clone();
                bool darkOnDiagonal = phase == 1 + ((x + y) & 1);
                int dark0 = darkOnDiagonal ? i : i + 1, dark1 = darkOnDiagonal ? i + width + 1 : i + width;
                int light0 = darkOnDiagonal ? i + 1 : i, light1 = darkOnDiagonal ? i + width : i + width + 1;
                uint tint = MixRgb(source[dark0], source[dark1], 1, 1);
                uint lit = MixRgb(source[light0], source[light1], 1, 1);
                result[dark0] = result[dark1] = 0xff000000 | MixRgb(lit, tint, 255 - opacity, opacity);
                result[light0] = 0xff000000 | MixRgb(source[light0], tint, 255 - opacity, opacity);
                result[light1] = 0xff000000 | MixRgb(source[light1], tint, 255 - opacity, opacity);
            }
            return result;
        }

        private static bool BakedDark(uint pixel) => pixel >> 24 == 255 && IsCompressedEdge(pixel & 0xffffff);

        private static bool BakedLight(uint pixel) => pixel >> 24 == 255
            && (pixel >> 16 & 255) * 3 + (pixel >> 8 & 255) * 6 + (pixel & 255) >= 450;

        private static uint MixRgb(uint a, uint b, uint weightA, uint weightB)
        {
            uint divisor = weightA + weightB;
            uint rgb = 0;
            for (int shift = 0; shift < 24; shift += 8)
                rgb |= (((a >> shift & 255) * weightA + (b >> shift & 255) * weightB) / divisor) << shift;
            return rgb;
        }

        private static bool IsMatchingFullBlock(byte[] bc1, int block, int tint, uint selectors)
        {
            int offset = block * 8;
            return ReadColour(bc1, offset) == 0 && ReadColour(bc1, offset + 2) == tint
                && BitConverter.ToUInt32(bc1, offset + 4) == selectors;
        }

        private static int FindQuantizedWoodPhase(byte[] bc1)
        {
            int forward = 0, reverse = 0;
            bool exactForward = false, exactReverse = false;
            for (int offset = 0; offset < bc1.Length; offset += 8)
            {
                if (ReadColour(bc1, offset) != 0x0001 || ReadColour(bc1, offset + 2) != TreeTint) continue;
                uint selectors = BitConverter.ToUInt32(bc1, offset + 4);
                for (int i = 0; i < 4; i++)
                {
                    int q = GetQuadrant(selectors, i / 2 * 16 + i % 2 * 4);
                    // Match opposite transparent corners and two selectors from the endpoints (0/1).
                    if ((q & 0xeb) == 0xc3) forward++;
                    if ((q & 0xbe) == 0x3c) reverse++;
                    exactForward |= q == 0xd7;
                    exactReverse |= q == 0x7d;
                }
            }
            if (exactForward && forward >= 2) return 6;
            if (exactReverse && reverse >= 2) return 9;
            return 0;
        }

        private static int CountMixedChecks(byte[] bc1, int tint)
        {
            int checks = 0;
            for (int offset = 0; offset < bc1.Length; offset += 8)
            {
                int first = ReadColour(bc1, offset), second = ReadColour(bc1, offset + 2);
                if (first > second || (first != tint && second != tint)) continue;
                int dark = first == tint ? 0 : 1;
                int a = 0xc3 | (dark << 2) | (dark << 4), b = 0x3c | dark | (dark << 6);
                uint selectors = BitConverter.ToUInt32(bc1, offset + 4);
                for (int i = 0; i < 4; i++)
                {
                    int q = GetQuadrant(selectors, i / 2 * 16 + i % 2 * 4);
                    if (q == a || q == b) checks++;
                }
            }
            return checks;
        }

        private static int CountBits(int bits) => (bits & 1) + (bits >> 1 & 1) + (bits >> 2 & 1) + (bits >> 3 & 1);
        private static int GetQuadrant(uint selectors, int shift) => (int)((selectors >> shift & 15) | (selectors >> (shift + 4) & 0xf0));
        private static int ReadColour(byte[] bc1, int offset) => bc1[offset] | bc1[offset + 1] << 8;

        private static bool IsCompressedEdge(uint rgb) => (rgb >> 16) <= 24 && (rgb >> 8 & 255) <= 20 && (rgb & 255) <= 16;

        private static bool IsShadowColour(uint rgb, uint tint, bool nearShadow)
        {
            if (rgb == tint) return true;
            uint r = rgb >> 16, g = rgb >> 8 & 255, b = rgb & 255;
            uint tintG = tint >> 8 & 255, tintB = tint & 255;
            if (r == 8 && g <= tintG + 8 && b == tintB) return true;
            return nearShadow && r <= 16 && g <= tintG + 8 && b <= tintB + 8;
        }

        private static uint ToRgb(int rgb565)
        {
            int r = rgb565 >> 11, g = (rgb565 >> 5) & 63, b = rgb565 & 31;
            return (uint)(((r << 3 | r >> 2) << 16) | ((g << 2 | g >> 4) << 8) | (b << 3 | b >> 2));
        }

        // Four alpha values, one for each 2x2 quadrant of a pure dither block.
        internal static uint GetCoverage(byte[] bc1, int offset)
        {
            int tint = ReadColour(bc1, offset + 2);
            if (ReadColour(bc1, offset) != 0 || (tint != TreeTint && tint != LeafEdgeTint)) return uint.MaxValue;

            uint selectors = BitConverter.ToUInt32(bc1, offset + 4);
            bool reversed = (selectors & ReverseChecker) == ReverseChecker;
            if (selectors == uint.MaxValue || (!reversed && (selectors & Checker) != Checker)) return uint.MaxValue;

            uint coverage = 0;
            for (int i = 0; i < 4; i++)
            {
                int q = GetQuadrant(selectors, i / 2 * 16 + i % 2 * 4);
                int a = reversed ? 0 : 2, b = reversed ? 6 : 4;
                uint alpha = ((q >> a & 3) == 3 ? 0u : 64u) + ((q >> b & 3) == 3 ? 0u : 64u);
                coverage |= alpha << (i * 8);
            }
            return coverage;
        }
    }
}
