// AcUiHd: HD interface images for the Unity AC client.
//
// The client keeps loading the original DAT images exactly as it does now and keeps using them for
// everything that depends on their pixel size: layout, tiling, native-size drawing, scrollbars,
// meters and pixel work such as the toolbar orb cut-outs. Only at the moment an image is drawn is
// it swapped for an HD copy of the same picture, drawn into the same rectangle with the same
// (normalised) texture coordinates and smooth filtering. Nothing can change size or position.
//
// Where the HD copy comes from:
//   1. the HD pack: <persistentDataPath>/ui-hd/<id>.png (override with AC_UI_HD_DIR), for images
//      the client loads by id;
//   2. otherwise, smoothing on first draw (AcUiHdScale): any small pixel-art image, including the
//      ones the client composes at run time (item icons with effect patterns, spell icons, spell
//      component icons, toolbar orb cut-outs) and item icons that are not in the pack.
// Fonts are left alone (their atlases are far bigger than the smoothing size limit).
//
// Two hooks (see INTEGRATION.md):
//   AcUiPanel.Tex(id)              ->  AcUiHd.Attach(texture, id) on the texture it returns
//   AcGuiBatch.DrawTexture...      ->  image = AcUiHd.ForDraw(image[, texCoords]) on entry
//
// Settings (environment variables):
//   AC_UI_HD=0             off
//   AC_UI_HD_DIR=<path>    pack folder
//   AC_UI_HD_SMOOTH=0      no smoothing on draw (pack images only)
//   AC_UI_HD_SMOOTH_MAX=n  largest side, in pixels, of an image smoothed on draw (default 128)
//   AC_UI_HD_LOG=1         list ids drawn with no HD copy at all in ui-hd/missing.txt
//
// MIT licence.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

public static class AcUiHd
{
    public static bool On = Environment.GetEnvironmentVariable("AC_UI_HD") != "0";
    public static bool SmoothOn = Environment.GetEnvironmentVariable("AC_UI_HD_SMOOTH") != "0";
    public static int SmoothMax = ReadInt("AC_UI_HD_SMOOTH_MAX", 128);

    // milliseconds of smoothing allowed per frame; images past the budget are drawn as they are
    // for that frame and smoothed on a later one, so opening a full pack never stalls the game
    public static double BudgetMs = 3.0;

    // HD copies are drawn at 1x to 2x of the original size, so mostly a little smaller than they
    // are: a negative mip bias keeps trilinear filtering on the sharper level
    public static float MipBias = -0.5f;

    private const int MaxRebuilds = 3;

    private sealed class Entry
    {
        public Texture Original;
        public Texture2D Clamp;
        public Texture2D Repeat;
        public bool FromPack;
        public bool None;          // no HD copy for this image
        public uint Stamp;         // the original's updateCount when the smoothed copy was made
        public int Rebuilds;
    }

    private static string s_Dir;
    private static readonly bool s_Log = Environment.GetEnvironmentVariable("AC_UI_HD_LOG") == "1";

    // original texture instance id -> image id
    private static readonly Dictionary<int, string> s_Ids = new Dictionary<int, string>();
    // original texture instance id -> its HD copies
    private static readonly Dictionary<int, Entry> s_Entries = new Dictionary<int, Entry>();
    private static readonly HashSet<string> s_Missing = new HashSet<string>();

    private static int s_Loaded;
    private static int s_Smoothed;
    private static long s_Bytes;
    private static int s_Frame = -1;
    private static long s_FrameTicks;
    private static int s_SweepFrame;

    public static string Dir
    {
        get
        {
            if (s_Dir == null)
            {
                string env = Environment.GetEnvironmentVariable("AC_UI_HD_DIR");
                s_Dir = !string.IsNullOrWhiteSpace(env) ? env.Trim() : Path.Combine(Application.persistentDataPath, "ui-hd");
            }
            return s_Dir;
        }
        set { s_Dir = value; Clear(); }
    }

    /// <summary>Remember which image id a loaded original texture is. Returns the texture unchanged.</summary>
    public static Texture2D Attach(Texture2D original, string id)
    {
        if (original != null && !string.IsNullOrEmpty(id))
        {
            s_Ids[original.GetInstanceID()] = id;
        }
        return original;
    }

    /// <summary>The texture to draw in place of <paramref name="image"/> for a full (0..1) draw.</summary>
    public static Texture ForDraw(Texture image)
    {
        return Swap(image, tiled: false);
    }

    /// <summary>The texture to draw for a draw with texture coordinates; coordinates outside 0..1 tile.</summary>
    public static Texture ForDraw(Texture image, Rect texCoords)
    {
        bool tiled = texCoords.xMin < -0.0001f || texCoords.yMin < -0.0001f || texCoords.xMax > 1.0001f || texCoords.yMax > 1.0001f;
        return Swap(image, tiled);
    }

    private static Texture Swap(Texture image, bool tiled)
    {
        if (!On || image == null)
        {
            return image;
        }
        int key = image.GetInstanceID();
        if (!s_Entries.TryGetValue(key, out Entry e))
        {
            Sweep();
            e = new Entry { Original = image };
            s_Ids.TryGetValue(key, out string id);
            if (id != null)
            {
                Texture2D packed = Load(id, TextureWrapMode.Clamp);
                if (packed != null)
                {
                    e.FromPack = true;
                    e.Clamp = packed;
                }
            }
            if (!e.FromPack && !CanSmooth(image as Texture2D))
            {
                e.None = true;
                if (id != null)
                {
                    NoteMissing(id);
                }
            }
            s_Entries[key] = e;
        }
        if (e.None)
        {
            return image;
        }
        if (e.FromPack)
        {
            if (tiled && e.Repeat == null)
            {
                e.Repeat = Load(s_Ids[key], TextureWrapMode.Repeat) ?? e.Clamp;
            }
            return tiled ? e.Repeat : e.Clamp;
        }
        return Smoothed(e, (Texture2D)image, tiled);
    }

    // ------------------------------------------------------------------ smoothing on draw

    private static bool CanSmooth(Texture2D t)
    {
        if (!SmoothOn || t == null || t.filterMode != FilterMode.Point || !t.isReadable)
        {
            return false;
        }
        int w = t.width, h = t.height;
        return w * h >= 4 && w <= SmoothMax && h <= SmoothMax;
    }

    private static Texture Smoothed(Entry e, Texture2D src, bool tiled)
    {
        uint stamp = src.updateCount;
        if ((e.Clamp != null || e.Repeat != null) && stamp != e.Stamp)
        {
            // the original was redrawn since the copy was made
            Drop(e);
            if (++e.Rebuilds > MaxRebuilds)
            {
                e.None = true;          // it changes all the time: leave it as it is
                return src;
            }
        }
        Texture2D have = tiled ? e.Repeat : e.Clamp;
        if (have != null)
        {
            return have;
        }
        if (!InBudget())
        {
            return src;
        }
        long t0 = Stopwatch.GetTimestamp();
        Texture2D made = null;
        try
        {
            made = Smooth(src, tiled ? TextureWrapMode.Repeat : TextureWrapMode.Clamp);
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[AcUiHd] smoothing " + src.name + ": " + ex.Message);
        }
        s_FrameTicks += Stopwatch.GetTimestamp() - t0;
        if (made == null)
        {
            e.None = true;
            return src;
        }
        e.Stamp = stamp;
        if (tiled) e.Repeat = made; else e.Clamp = made;
        return made;
    }

    private static bool InBudget()
    {
        if (Time.frameCount != s_Frame)
        {
            s_Frame = Time.frameCount;
            s_FrameTicks = 0;
        }
        return s_FrameTicks * 1000.0 / Stopwatch.Frequency < BudgetMs;
    }

    private static Texture2D Smooth(Texture2D src, TextureWrapMode wrap)
    {
        int w = src.width, h = src.height;
        Color32[] px = src.GetPixels32();
        byte[] rgba = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i++)
        {
            int o = i * 4;
            rgba[o] = px[i].r;
            rgba[o + 1] = px[i].g;
            rgba[o + 2] = px[i].b;
            rgba[o + 3] = px[i].a;
        }
        byte[] big = AcUiHdScale.Smooth2x(rgba, w, h);
        Texture2D t = new Texture2D(w * 2, h * 2, TextureFormat.RGBA32, mipChain: true)
        {
            name = "hd smooth " + src.name,
            hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Trilinear,
            wrapMode = wrap,
            anisoLevel = 0,
            mipMapBias = MipBias
        };
        t.SetPixelData(big, 0);
        t.Apply(updateMipmaps: true, makeNoLongerReadable: true);
        s_Smoothed++;
        s_Bytes += Size(t);
        return t;
    }

    // ------------------------------------------------------------------ pack images

    private static Texture2D Load(string id, TextureWrapMode wrap)
    {
        string path = Path.Combine(Dir, id + ".png");
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true);
            if (!t.LoadImage(bytes, markNonReadable: false))
            {
                UnityEngine.Object.Destroy(t);
                return null;
            }
            t.name = "hd " + id;
            t.hideFlags = HideFlags.HideAndDontSave;
            t.filterMode = FilterMode.Trilinear;
            t.wrapMode = wrap;
            t.anisoLevel = 0;
            t.mipMapBias = MipBias;
            t.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            s_Loaded++;
            s_Bytes += Size(t);
            return t;
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[AcUiHd] " + id + ": " + ex.Message);
            return null;
        }
    }

    private static void NoteMissing(string id)
    {
        if (!s_Log || !s_Missing.Add(id))
        {
            return;
        }
        try
        {
            File.AppendAllText(Path.Combine(Dir, "missing.txt"), id + "\n");
        }
        catch (Exception)
        {
        }
    }

    // ------------------------------------------------------------------ housekeeping

    // every so often, free the HD copies of originals the client has destroyed
    private static void Sweep()
    {
        if (Time.frameCount - s_SweepFrame < 600)
        {
            return;
        }
        s_SweepFrame = Time.frameCount;
        List<int> gone = null;
        foreach (KeyValuePair<int, Entry> kv in s_Entries)
        {
            if (kv.Value.Original == null)
            {
                (gone ??= new List<int>()).Add(kv.Key);
            }
        }
        if (gone == null)
        {
            return;
        }
        foreach (int k in gone)
        {
            Drop(s_Entries[k]);
            s_Entries.Remove(k);
            s_Ids.Remove(k);
        }
    }

    private static void Drop(Entry e)
    {
        Texture2D a = e.Clamp, b = e.Repeat;
        e.Clamp = null;
        e.Repeat = null;
        Free(a);
        if (b != a)
        {
            Free(b);
        }
    }

    private static void Free(Texture2D t)
    {
        if (t == null)
        {
            return;
        }
        s_Bytes -= Size(t);
        UnityEngine.Object.Destroy(t);
    }

    private static long Size(Texture2D t)
    {
        return (long)t.width * t.height * 4 * 4 / 3;
    }

    /// <summary>Drop every HD copy (for a pack change or a settings toggle); they come back on next draw.</summary>
    public static void Clear()
    {
        foreach (Entry e in s_Entries.Values)
        {
            Drop(e);
        }
        s_Entries.Clear();
        s_Loaded = 0;
        s_Smoothed = 0;
        s_Bytes = 0;
    }

    public static string Stats()
    {
        return string.Format("HD UI {0}: {1} pack images, {2} smoothed on draw, about {3:0} MB, from {4}",
            On ? "on" : "off", s_Loaded, s_Smoothed, s_Bytes / 1048576.0, Dir);
    }

    private static int ReadInt(string name, int fallback)
    {
        return int.TryParse(Environment.GetEnvironmentVariable(name), out int v) && v > 0 ? v : fallback;
    }
}
