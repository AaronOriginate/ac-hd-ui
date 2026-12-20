// AcUiHdScale: smooth 2x upscaling of small pixel-art images, for images that have no file in the
// HD pack (icons the client composes at run time, toolbar orb cut-outs, item icons outside the pack).
//
// The steps match the pack builder (tools/make_pack.py) so both kinds of image look the same:
//   1. colour is bled into fully transparent pixels, so smoothing never pulls in dark edges;
//   2. colour and transparency are each scaled up 4x with xBR-style edge rules (two 2x passes);
//   3. the result is reduced to 2x by averaging and sharpened a little (unsharp mask, colour and,
//      more gently, the outline), then colour is bled into transparent pixels again.
//
// The edge rules follow the xBR idea (Hyllian): at each corner of each source pixel, compare how
// strongly the colours change along the two diagonals and, where an edge runs through the corner,
// blend the corner towards the colour across it. Written from the published description.
//
// Plain C#, no Unity types, so it can be tested outside the game. MIT licence.

using System;

public static class AcUiHdScale
{
    /// <summary>Unsharp mask strength for colour after the reduction to 2x (0 = none).</summary>
    public static float Sharpen = 1.0f;

    /// <summary>Unsharp mask strength for transparency, which firms up outlines (0 = none).</summary>
    public static float SharpenEdges = 0.5f;

    /// <summary>
    /// Scale RGBA pixels (4 bytes a pixel, rows in any order) to twice the size.
    /// Returns the new pixels; the result is (2*w) x (2*h).
    /// </summary>
    public static byte[] Smooth2x(byte[] rgba, int w, int h)
    {
        int n = w * h;
        Bleed(rgba, w, h, 16);
        int[] colour = new int[n];
        int[] alpha = new int[n];
        bool opaque = true;
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            colour[i] = (rgba[o] << 16) | (rgba[o + 1] << 8) | rgba[o + 2];
            int a = rgba[o + 3];
            alpha[i] = (a << 16) | (a << 8) | a;
            if (a != 255) opaque = false;
        }
        int[] c4 = Xbr2(Xbr2(colour, w, h), w * 2, h * 2);
        int[] a4 = opaque ? null : Xbr2(Xbr2(alpha, w, h), w * 2, h * 2);

        int W = w * 2, H = h * 2, W4 = w * 4;
        byte[] outp = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int i0 = (y * 2) * W4 + x * 2, i1 = i0 + 1, i2 = i0 + W4, i3 = i2 + 1;
                int r = ((c4[i0] >> 16) & 255) + ((c4[i1] >> 16) & 255) + ((c4[i2] >> 16) & 255) + ((c4[i3] >> 16) & 255);
                int g = ((c4[i0] >> 8) & 255) + ((c4[i1] >> 8) & 255) + ((c4[i2] >> 8) & 255) + ((c4[i3] >> 8) & 255);
                int b = (c4[i0] & 255) + (c4[i1] & 255) + (c4[i2] & 255) + (c4[i3] & 255);
                int a = a4 == null ? 1020 : (a4[i0] & 255) + (a4[i1] & 255) + (a4[i2] & 255) + (a4[i3] & 255);
                int o = (y * W + x) * 4;
                outp[o] = (byte)((r + 2) >> 2);
                outp[o + 1] = (byte)((g + 2) >> 2);
                outp[o + 2] = (byte)((b + 2) >> 2);
                outp[o + 3] = (byte)((a + 2) >> 2);
            }
        }
        Unsharp(outp, W, H, 0, 3, Sharpen);
        if (a4 != null)
        {
            Unsharp(outp, W, H, 3, 1, SharpenEdges);
        }
        Bleed(outp, W, H, 16);
        return outp;
    }

    /// <summary>
    /// Unsharp mask on channels [first, first + count) of RGBA pixels: each value moves away from the
    /// 3x3 blur (weights 1 2 1 / 2 4 2 / 1 2 1) of its neighbourhood by <paramref name="amount"/>.
    /// </summary>
    public static void Unsharp(byte[] rgba, int w, int h, int first, int count, float amount)
    {
        if (amount <= 0f)
        {
            return;
        }
        byte[] src = (byte[])rgba.Clone();
        for (int y = 0; y < h; y++)
        {
            int y0 = y > 0 ? y - 1 : 0, y2 = y < h - 1 ? y + 1 : h - 1;
            for (int x = 0; x < w; x++)
            {
                int x0 = x > 0 ? x - 1 : 0, x2 = x < w - 1 ? x + 1 : w - 1;
                for (int c = first; c < first + count; c++)
                {
                    int blur = src[(y0 * w + x0) * 4 + c] + 2 * src[(y0 * w + x) * 4 + c] + src[(y0 * w + x2) * 4 + c]
                             + 2 * src[(y * w + x0) * 4 + c] + 4 * src[(y * w + x) * 4 + c] + 2 * src[(y * w + x2) * 4 + c]
                             + src[(y2 * w + x0) * 4 + c] + 2 * src[(y2 * w + x) * 4 + c] + src[(y2 * w + x2) * 4 + c];
                    float v = src[(y * w + x) * 4 + c];
                    float o = v + amount * (v - blur / 16f);
                    rgba[(y * w + x) * 4 + c] = (byte)(o <= 0f ? 0 : o >= 255f ? 255 : (int)(o + 0.5f));
                }
            }
        }
    }

    /// <summary>Give fully transparent pixels the average colour of their nearest visible neighbours.</summary>
    public static void Bleed(byte[] rgba, int w, int h, int rounds)
    {
        int n = w * h;
        bool[] known = new bool[n];
        int unknown = 0;
        for (int i = 0; i < n; i++)
        {
            known[i] = rgba[i * 4 + 3] > 0;
            if (!known[i]) unknown++;
        }
        if (unknown == 0 || unknown == n) return;
        bool[] next = new bool[n];
        for (int round = 0; round < rounds && unknown > 0; round++)
        {
            Array.Copy(known, next, n);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (known[i]) continue;
                    int r = 0, g = 0, b = 0, c = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int yy = y + dy;
                        if (yy < 0 || yy >= h) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx;
                            if ((dx == 0 && dy == 0) || xx < 0 || xx >= w) continue;
                            int j = yy * w + xx;
                            if (!known[j]) continue;
                            r += rgba[j * 4]; g += rgba[j * 4 + 1]; b += rgba[j * 4 + 2]; c++;
                        }
                    }
                    if (c == 0) continue;
                    rgba[i * 4] = (byte)((r + c / 2) / c);
                    rgba[i * 4 + 1] = (byte)((g + c / 2) / c);
                    rgba[i * 4 + 2] = (byte)((b + c / 2) / c);
                    next[i] = true;
                    unknown--;
                }
            }
            Array.Copy(next, known, n);
        }
    }

    // ------------------------------------------------------------------ edge rules

    // Neighbours used for the bottom-right corner; the other three corners use them turned 90 degrees.
    //        .  .  .
    //     .  .  B  C  .
    //     .  D  E  F  F4
    //     .  G  H  I  I4
    //        .  H5 I5
    private const int nF = 0, nH = 1, nI = 2, nB = 3, nC = 4, nD = 5, nG = 6, nF4 = 7, nI4 = 8, nH5 = 9, nI5 = 10;
    private static readonly int[,] Canon = { { 1, 0 }, { 0, 1 }, { 1, 1 }, { 0, -1 }, { 1, -1 }, { -1, 0 }, { -1, 1 }, { 2, 0 }, { 2, 1 }, { 0, 2 }, { 1, 2 } };
    private static readonly int[,] Turn = { { 1, 0, 0, 1 }, { 0, -1, 1, 0 }, { -1, 0, 0, -1 }, { 0, 1, -1, 0 } };

    /// <summary>2x scale of packed 0xRRGGBB pixels.</summary>
    public static int[] Xbr2(int[] src, int w, int h)
    {
        // copy into a frame 2 pixels wider on every side (edge pixels repeated), with each pixel's
        // brightness and colour axes worked out once
        int pw = w + 4, ph = h + 4;
        int[] P = new int[pw * ph], Y = new int[pw * ph], U = new int[pw * ph], V = new int[pw * ph];
        for (int y = 0; y < ph; y++)
        {
            int sy = Math.Min(Math.Max(y - 2, 0), h - 1);
            for (int x = 0; x < pw; x++)
            {
                int sx = Math.Min(Math.Max(x - 2, 0), w - 1);
                int c = src[sy * w + sx], i = y * pw + x;
                int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
                P[i] = c;
                Y[i] = 299 * r + 587 * g + 114 * b;
                U[i] = -169 * r - 331 * g + 500 * b;
                V[i] = 500 * r - 419 * g - 81 * b;
            }
        }
        // neighbour offsets and the sub-pixels each corner touches, per turn
        int[,] off = new int[4, 11];
        int[,] subs = new int[4, 3];
        for (int t = 0; t < 4; t++)
        {
            for (int k = 0; k < 11; k++)
            {
                int dx = Canon[k, 0], dy = Canon[k, 1];
                off[t, k] = (Turn[t, 2] * dx + Turn[t, 3] * dy) * pw + (Turn[t, 0] * dx + Turn[t, 1] * dy);
            }
            subs[t, 0] = Sub(t, 1, 1);
            subs[t, 1] = Sub(t, -1, 1);
            subs[t, 2] = Sub(t, 1, -1);
        }

        int W = w * 2;
        int[] dst = new int[W * h * 2];
        int[] sub = new int[4];   // 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right
        int[] nb = new int[11];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int e = (y + 2) * pw + x + 2;
                int E = P[e];
                sub[0] = sub[1] = sub[2] = sub[3] = E;
                for (int t = 0; t < 4; t++)
                {
                    for (int k = 0; k < 11; k++) nb[k] = e + off[t, k];
                    Corner(P, Y, U, V, e, nb, subs[t, 0], subs[t, 1], subs[t, 2], sub);
                }
                int o = (y * 2) * W + x * 2;
                dst[o] = sub[0]; dst[o + 1] = sub[1]; dst[o + W] = sub[2]; dst[o + W + 1] = sub[3];
            }
        }
        return dst;
    }

    // which of the 4 sub-pixels sits at canonical position (sx, sy) once turned
    private static int Sub(int t, int sx, int sy)
    {
        int ax = Turn[t, 0] * sx + Turn[t, 1] * sy;
        int ay = Turn[t, 2] * sx + Turn[t, 3] * sy;
        return (ay > 0 ? 2 : 0) + (ax > 0 ? 1 : 0);
    }

    private static void Corner(int[] P, int[] Y, int[] U, int[] V, int e, int[] nb, int n3, int n2, int n1, int[] sub)
    {
        int f = nb[nF], h = nb[nH];
        int E = P[e], F = P[f], H = P[h];
        if (E == F || E == H) return;
        int i = nb[nI], b = nb[nB], c = nb[nC], d = nb[nD], g = nb[nG];
        int f4 = nb[nF4], i4 = nb[nI4], h5 = nb[nH5], i5 = nb[nI5];

        // colour change measured on each side of the F-H diagonal; an edge runs along F-H when fh <= ei
        int fh = Diff(P, Y, U, V, e, c) + Diff(P, Y, U, V, e, g) + Diff(P, Y, U, V, i, h5) + Diff(P, Y, U, V, i, f4) + 4 * Diff(P, Y, U, V, h, f);
        int ei = Diff(P, Y, U, V, h, d) + Diff(P, Y, U, V, h, i5) + Diff(P, Y, U, V, f, i4) + Diff(P, Y, U, V, f, b) + 4 * Diff(P, Y, U, V, e, i);
        if (fh > ei) return;

        int px = Diff(P, Y, U, V, e, f) <= Diff(P, Y, U, V, e, h) ? F : H;
        bool sharp = fh < ei && ((!Same(P, Y, U, V, f, b) && !Same(P, Y, U, V, h, d))
                                 || (Same(P, Y, U, V, e, i) && !Same(P, Y, U, V, f, i4) && !Same(P, Y, U, V, h, i5))
                                 || Same(P, Y, U, V, e, g) || Same(P, Y, U, V, e, c));
        if (!sharp)
        {
            sub[n3] = Mix(sub[n3], px, 128);
            return;
        }
        int ke = Diff(P, Y, U, V, f, g), ki = Diff(P, Y, U, V, h, c);
        int G = P[g], C = P[c];
        bool shallow = 2 * ke <= ki && E != G && P[d] != G;
        bool steep = ke >= 2 * ki && E != C && P[b] != C;
        if (shallow && steep)
        {
            sub[n3] = Mix(sub[n3], px, 224);
            sub[n2] = Mix(sub[n2], px, 64);
            sub[n1] = sub[n2];
        }
        else if (shallow)
        {
            sub[n3] = Mix(sub[n3], px, 192);
            sub[n2] = Mix(sub[n2], px, 64);
        }
        else if (steep)
        {
            sub[n3] = Mix(sub[n3], px, 192);
            sub[n1] = Mix(sub[n1], px, 64);
        }
        else
        {
            sub[n3] = Mix(sub[n3], px, 128);
        }
    }

    // colour difference in YUV terms: brightness and the two colour axes
    private static int Diff(int[] P, int[] Y, int[] U, int[] V, int a, int b)
    {
        if (P[a] == P[b]) return 0;
        return Math.Abs(Y[a] - Y[b]) / 1000 + Math.Abs(U[a] - U[b]) / 1000 + Math.Abs(V[a] - V[b]) / 1000;
    }

    private static bool Same(int[] P, int[] Y, int[] U, int[] V, int a, int b)
    {
        return Diff(P, Y, U, V, a, b) < 155;
    }

    private static int Mix(int dst, int src, int k)
    {
        int r = (dst >> 16) & 255, g = (dst >> 8) & 255, b = dst & 255;
        r += (((src >> 16) & 255) - r) * k / 256;
        g += (((src >> 8) & 255) - g) * k / 256;
        b += ((src & 255) - b) * k / 256;
        return (r << 16) | (g << 8) | b;
    }
}
