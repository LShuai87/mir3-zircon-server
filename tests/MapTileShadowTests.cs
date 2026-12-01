using System;
using Client.Envir;

internal static class MapTileShadowTests
{
    private const uint Dither = 0xdd77dd77;
    private static int _checks;

    private static uint Coverage(uint selectors, ushort first = 0, ushort second = 0x0800)
    {
        var bytes = new byte[16];
        BitConverter.GetBytes(first).CopyTo(bytes, 8);
        BitConverter.GetBytes(second).CopyTo(bytes, 10);
        BitConverter.GetBytes(selectors).CopyTo(bytes, 12);
        return MapTileShadow.GetCoverage(bytes, 8);
    }

    private static void Check(uint expected, uint actual, string message)
    {
        _checks++;
        if (actual != expected)
        {
            Console.Error.WriteLine("{0}: expected {1:X8}, got {2:X8}", message, expected, actual);
            Environment.Exit(1);
        }
    }

    private static void Block(byte[] bytes, int offset, ushort first, ushort second, uint selectors)
    {
        BitConverter.GetBytes(first).CopyTo(bytes, offset);
        BitConverter.GetBytes(second).CopyTo(bytes, offset + 2);
        BitConverter.GetBytes(selectors).CopyTo(bytes, offset + 4);
    }

    private static void MixedBlocks()
    {
        // Pure shadow, adjacent mixed block, unrelated clear block and isolated mixed block.
        var bc1 = new byte[32];
        Block(bc1, 0, 0, 0x0800, Dither);
        Block(bc1, 8, 0x0820, 0x6407, 0xfffffdf3); // top-left 2x2: hole, red, foliage, hole
        Block(bc1, 16, 0, 0, uint.MaxValue);
        Block(bc1, 24, 0x0820, 0x6407, 0xfffffdf3);
        byte[] mask = MapTileShadow.Extract(bc1, 16, 4, out uint tint);
        Check(0x080000, tint, "preserve original red shadow tint");
        Check(128, mask[0], "pure shadow is still half coverage");
        Check(85, mask[4], "nearby mixed hole shares the shadow");
        Check(85, mask[5], "mixed dark texel shares the same alpha");
        Check(0, mask[20], "mixed foliage texel remains opaque in the original layer");
        Check(85, mask[21], "second mixed hole shares the shadow");
        Check(0xfffffdff, BitConverter.ToUInt32(bc1, 12), "mixed foliage selector is retained");
        Check(0x64070820, BitConverter.ToUInt32(bc1, 8), "mixed endpoints are retained");
        Check(0, mask[6], "an adjacent clear quadrant remains clear");
        Check(0, mask[12], "isolated single dark texel is not assumed to be shadow");
        Check(0xfffffdf3, BitConverter.ToUInt32(bc1, 28), "isolated detail stays byte-for-byte");

        var unverified = new byte[8];
        Block(unverified, 0, 0x0820, 0x6407, 0xdd33dd33);
        Check(0, MapTileShadow.Extract(unverified, 4, 4, out _) == null ? 0u : 1u, "unverified asset lacks shadow evidence");
        Check(0xdd33dd33, BitConverter.ToUInt32(unverified, 4), "unverified asset stays byte-for-byte");
    }

    private static void LeafEdges()
    {
        var bc1 = new byte[32];
        Block(bc1, 0, 0, 0x0861, Dither);
        Block(bc1, 8, 0x0861, 0x49e5, 0xfffffcf3); // Hole, edge tint, edge tint, hole.
        Block(bc1, 16, 0x0001, 0x1081, 0xfffffffb); // Isolated dark interpolant without a matched dot.
        Block(bc1, 24, 0x18a2, 0x956f, 0xff3cc33c); // Green endpoint (24,20,16), both phases.
        var mask = MapTileShadow.Extract(bc1, 16, 4, out uint tint);
        Check(0x080c08, tint, "ground leaf strip keeps its own tint");
        Check(128, mask[5], "mixed palette keeps half coverage");
        Check(128, mask[20], "mixed coverage replaces the second opaque dot");
        Check(0xffffffff, BitConverter.ToUInt32(bc1, 12), "all mixed dots replaced while endpoints stay intact");
        Check(0, mask[9], "ambiguous interpolant without nearby pure shadow is retained");
        Check(128, mask[14], "a compressed green edge matching the seeded phase is reconstructed");
        Check(0, mask[12], "a green checker on the opposite phase is not inferred");
        Check(0xff3cf3fc, BitConverter.ToUInt32(bc1, 28), "replacement alters only the evidenced dark selectors");

        var interpolated = new byte[16];
        Block(interpolated, 0, 0, 0x0861, Dither);
        Block(interpolated, 8, 0x0001, 0x1081, 0xfffffefb);
        mask = MapTileShadow.Extract(interpolated, 8, 4, out _);
        Check(128, mask[4], "two interpolated dark texels beside a pure block are recognized");

        var quantized = new byte[24];
        Block(quantized, 0, 0, 0x0800, Dither);
        Block(quantized, 8, 0, 0, uint.MaxValue);
        Block(quantized, 16, 0x0800, 0x2143, 0xfffffef3); // Original dark red and darker-green interpolant.
        mask = MapTileShadow.Extract(quantized, 12, 4, out _);
        Check(128, mask[8], "a matching checker with two palette selectors becomes half coverage");
        Check(uint.MaxValue, BitConverter.ToUInt32(quantized, 20), "both palette selectors are moved to alpha");

        var thin = new byte[8];
        Block(thin, 0, 0x0861, 0x49e5, 0xdd33ff33); // One exact checker, plus two non-patterned dots.
        Check(0, MapTileShadow.Extract(thin, 4, 4, out _) == null ? 0u : 1u, "one isolated quadrant is not evidence");
        Block(thin, 0, 0x0861, 0x49e5, 0xffffcc33); // Two exact 2x2 checks, no pure block.
        mask = MapTileShadow.Extract(thin, 4, 4, out tint);
        Check(128, mask[0], "thin shadow strips can use repeated exact quads");
        Check(128, mask[3], "second thin checker is converted");
        Check(0, mask[8], "clear part of the thin strip stays clear");
    }

    private static void QuantizedBuildingStrip()
    {
        var bc1 = new byte[16];
        // Wood_Housesc[4564]: one exact red-tint check beside red/blue
        // split samples, then another block along the same wall edge.
        Block(bc1, 0, 0x0001, 0x0800, 0xdd73ffff);
        Block(bc1, 8, 0x0862, 0x8ae7, 0xc532cc33);
        var mask = MapTileShadow.Extract(bc1, 8, 4, out uint tint);
        Check(1, mask == null ? 0u : 1u, "same-phase wood shadow samples qualify without a pure block");
        Check(0x080000, tint, "the exact sample establishes the building shadow tint");
        Check(128, mask[16], "the split red/blue samples become half coverage");
        Check(128, mask[4], "compressed shadow beside the building edge is converted");
        Check(0, mask[20], "wall detail on a non-shadow quadrant stays unmodified");

        Block(bc1, 0, 0x0001, 0x0800, 0xffff7dc7); // Exact check and split check of opposite phases.
        Check(0, MapTileShadow.Extract(bc1, 8, 4, out _) == null ? 0u : 1u, "opposite-phase samples cannot confirm the strip");
        Block(bc1, 0, 0x0001, 0x0800, 0xffffcd73); // Two split samples, neither exact.
        Check(0, MapTileShadow.Extract(bc1, 8, 4, out _) == null ? 0u : 1u, "a strip must still contain the exact shadow tint");

        var doorway = new byte[8];
        Block(doorway, 0, 0x1040, 0x9cae, 0x8fb3cc36); // Housesc[7631]: isolated dark wood detail.
        Check(0, MapTileShadow.Extract(doorway, 4, 4, out _) == null ? 0u : 1u, "isolated wood detail has no shadow evidence");
        Check(0x8fb3cc36, BitConverter.ToUInt32(doorway, 4), "isolated wood selectors stay byte-for-byte");
    }

    private static void TrialEvidence()
    {
        var bc1 = new byte[16];
        Block(bc1, 0, 0, 0x0800, Dither);
        Block(bc1, 8, 0, 0x0800, uint.MaxValue);
        Check(0, MapTileShadow.Extract(bc1, 8, 4, out _, requireStrongEvidence: true) == null ? 0u : 1u,
            "a single complete block is not sufficient on unknown assets");
        Check(Dither, BitConverter.ToUInt32(bc1, 4), "rejected sources are unchanged");
        Block(bc1, 8, 0, 0x0800, 0x77dd77dd);
        Check(0, MapTileShadow.Extract(bc1, 8, 4, out _, requireStrongEvidence: true) == null ? 0u : 1u,
            "adjacent blocks of opposite phases are not enough");
        Block(bc1, 8, 0, 0x0861, Dither);
        Check(0, MapTileShadow.Extract(bc1, 8, 4, out _, requireStrongEvidence: true) == null ? 0u : 1u,
            "adjacent blocks of different tints are not enough");
        Block(bc1, 8, 0, 0x0800, Dither);
        var mask = MapTileShadow.Extract(bc1, 8, 4, out uint tint, requireStrongEvidence: true);
        Check(0x080000, tint, "coherent repeated blocks establish the shadow tint");
        Check(128, mask[0], "first full block becomes half coverage");
        Check(128, mask[7], "second full block becomes half coverage");

        var separated = new byte[32];
        Block(separated, 0, 0, 0x0800, uint.MaxValue);
        Block(separated, 8, 0, 0x0800, Dither);
        Block(separated, 16, 0, 0x0800, Dither);
        Block(separated, 24, 0, 0x0800, uint.MaxValue);
        Check(0, MapTileShadow.Extract(separated, 8, 8, out _, requireStrongEvidence: true) == null ? 0u : 1u,
            "a row boundary does not make diagonally separated blocks orthogonally adjacent");
        Block(separated, 24, 0, 0x0800, Dither);
        Check(1, MapTileShadow.Extract(separated, 8, 8, out _, requireStrongEvidence: true) == null ? 0u : 1u,
            "vertically adjacent blocks also qualify");
    }

    private static void BakedProjection()
    {
        var bytes = new byte[16];
        Block(bytes, 0, 0xffff, 0, 0x11441144); // opaque black and white, reversed phase
        Block(bytes, 8, 0, 0xffff, uint.MaxValue); // transparent adjacent sprite contour
        var pixels = MapTileShadow.SoftenBaked(bytes, 8, 4, 8, 4);
        Check(0xff9f9f9f, pixels[0], "baked white base receives the same 38% shadow as the alpha path");
        Check(0xff9f9f9f, pixels[1], "opaque alternating dark sample is reconstructed");
        Check(0xff9f9f9f, pixels[27], "phase across rows is removed");
        Check(0, pixels[4], "transparent neighbor stays transparent");
        Check(0, MapTileShadow.SoftenBaked(bytes, 8, 4, 2, 4) == null ? 0u : 1u, "hidden padding cannot establish evidence");
        Block(bytes, 0, 0xffff, 0, 0x00000104); // single 2x2, no same-phase continuation
        Check(0, MapTileShadow.SoftenBaked(bytes, 8, 4, 8, 4) == null ? 0u : 1u, "isolated dark detail is not converted");
        Block(bytes, 0, 0xffff, 0, 0x44114411);
        Check(0xff9f9f9f, MapTileShadow.SoftenBaked(bytes, 8, 4, 8, 4)[0], "opposite baked phase is converted too");
        Block(bytes, 0, 0, 0x0800, Dither);
        Check(0, MapTileShadow.SoftenBaked(bytes, 8, 4, 8, 4) == null ? 0u : 1u, "transparent checker still belongs to the separate alpha path");
    }

    private static void Main()
    {
        Check(0x80808080, Coverage(Dither), "interior checker becomes uniform 50% alpha");
        for (int q = 0; q < 4; q++)
        {
            int shift = (q / 2) * 16 + (q % 2) * 4;
            Check((0x80808080u & ~(0xffu << (q * 8))) | (0x40u << (q * 8)),
                Coverage(Dither | (0x0008u << shift)), "upper shadow edge sample has 25% coverage");
            Check((0x80808080u & ~(0xffu << (q * 8))) | (0x40u << (q * 8)),
                Coverage(Dither | (0x0200u << shift)), "lower shadow edge sample has 25% coverage");
            Check(0x80808080u & ~(0xffu << (q * 8)), Coverage(Dither | (0x0208u << shift)),
                "an empty quadrant stays transparent");
        }
        Check(uint.MaxValue, Coverage(uint.MaxValue), "a clear block is not transformed");
        Check(uint.MaxValue, Coverage(Dither & ~1u), "a non-checker dark detail is untouched");
        Check(uint.MaxValue, Coverage(Dither, 0, 0x07e0), "a green foliage block is untouched");
        Check(uint.MaxValue, Coverage(Dither, 0xf800, 0x0800), "four-colour BC1 block remains unchanged");
        Check(0x80808080, Coverage(0x77dd77dd), "reverse phase pure checker also becomes half coverage");
        MixedBlocks();
        LeafEdges();
        QuantizedBuildingStrip();
        TrialEvidence();
        BakedProjection();
        Check(0, MapTileShadow.RenderAlpha(0), "clear samples stay clear");
        Check(48, MapTileShadow.RenderAlpha(64), "partial edge opacity is softened proportionally");
        Check(96, MapTileShadow.RenderAlpha(128), "half-coverage interior draws at about 38 percent opacity");
        Check(191, MapTileShadow.RenderAlpha(255), "full coverage is capped by the same opacity scale");
        Console.WriteLine("MapTileShadow: PASS ({0} checks).", _checks);
    }
}
