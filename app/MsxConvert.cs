// 画像を MSX2 / MSX2+ の画面 (SCREEN 5 / 7 / 8 / 10・11 / 12) のデータに変換する。
// アプリ (AirFrame.exe) とテストで共用。C# 5 (.NET Framework 4.x 付属の csc) で書くこと。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;

public enum MsxMode { Screen5 = 5, Screen7 = 7, Screen8 = 8, Screen10 = 10, Screen12 = 12 }
public enum DitherMode { None = 0, Ordered = 1, Diffusion = 2 }
public enum ScaleMode { Smooth = 0, Pixel = 1 }

public class ConvertOptions
{
    public MsxMode Mode = MsxMode.Screen8;
    public DitherMode Dither = DitherMode.Diffusion;
    public ScaleMode Scale = ScaleMode.Smooth;
    public int Brightness;      // -100..100
    public int Contrast;        // -100..100
    public int Saturation;      // -100..100
    public bool InfoBand;       // 画面の下に「MSX AirFrame / 画面モード / 解像度」の帯を入れる

    public ConvertOptions Clone() { return (ConvertOptions)MemberwiseClone(); }
}

// MSX の画面 1 枚分。Data は VRAM の先頭 (ページの先頭) から 212 ライン分
public class MsxImage
{
    public const int Lines = 212;
    public const string Magic = "AFI1";
    public const int HeaderSize = 48;

    public MsxMode Mode;
    public byte[] Data;
    public int[] Palette = new int[16];     // r<<8 | g<<4 | b (各 0-7)
    public byte Backdrop;                   // VDP R#7 (周辺色)

    public static int Width(MsxMode m) { return m == MsxMode.Screen7 ? 512 : 256; }
    public static int BytesPerLine(MsxMode m) { return m == MsxMode.Screen5 ? 128 : 256; }
    public static int DataSize(MsxMode m) { return BytesPerLine(m) * Lines; }
    public static bool UsesPalette(MsxMode m) { return m == MsxMode.Screen5 || m == MsxMode.Screen7 || m == MsxMode.Screen10; }
    public static bool NeedsMsx2Plus(MsxMode m) { return m == MsxMode.Screen10 || m == MsxMode.Screen12; }

    public static string ModeName(MsxMode m) { return m == MsxMode.Screen10 ? "SCREEN 10/11" : "SCREEN " + (int)m; }

    // ---- 表示色の計算 (実機の VDP と同じ式) ----

    static readonly int[] Lv7 = { 0, 36, 73, 109, 146, 182, 219, 255 };     // 3bit -> 8bit
    static readonly int[] Blue2 = { 0, 2, 5, 7 };                           // SCREEN 8 の青 2bit -> 3bit
    static int[] yjkTable;                                                  // [y<<12 | (j&63)<<6 | (k&63)] -> RGB

    public static int PaletteRgb(int p) { return Lv7[(p >> 8) & 7] << 16 | Lv7[(p >> 4) & 7] << 8 | Lv7[p & 7]; }
    public static int Screen8Rgb(int c) { return Lv7[(c >> 2) & 7] << 16 | Lv7[(c >> 5) & 7] << 8 | Lv7[Blue2[c & 3]]; }

    public static int[] YjkTable
    {
        get
        {
            if (yjkTable == null)
            {
                var t = new int[32 * 64 * 64];
                for (int y = 0; y < 32; y++)
                    for (int j = -32; j < 32; j++)
                        for (int k = -32; k < 32; k++)
                            t[y << 12 | (j & 63) << 6 | (k & 63)] = YjkRgb(y, j, k);
                yjkTable = t;
            }
            return yjkTable;
        }
    }

    // V9958: R = Y + J, G = Y + K, B = (5Y - 2J - K) / 4 (各 0-31 に収める)
    public static int YjkRgb(int y, int j, int k)
    {
        int r = Clamp31(y + j), g = Clamp31(y + k);
        int b = Clamp31((int)Math.Floor((5 * y - 2 * j - k + 2) / 4.0));
        return (r * 255 / 31) << 16 | (g * 255 / 31) << 8 | (b * 255 / 31);
    }

    static int Clamp31(int v) { return v < 0 ? 0 : v > 31 ? 31 : v; }

    // 表示される色を 0xRRGGBB で返す (Width x 212)
    public int[] DecodeRgb()
    {
        int w = Width(Mode), bpl = BytesPerLine(Mode);
        var o = new int[w * Lines];
        var pal = new int[16];
        for (int i = 0; i < 16; i++) pal[i] = PaletteRgb(Palette[i]);
        int[] yt = (Mode == MsxMode.Screen10 || Mode == MsxMode.Screen12) ? YjkTable : null;
        for (int y = 0; y < Lines; y++)
        {
            int row = y * bpl;
            switch (Mode)
            {
                case MsxMode.Screen5:
                case MsxMode.Screen7:
                    for (int x = 0; x < w; x++)
                    {
                        int b = Data[row + (x >> 1)];
                        o[y * w + x] = pal[(x & 1) == 0 ? b >> 4 : b & 15];
                    }
                    break;
                case MsxMode.Screen8:
                    for (int x = 0; x < w; x++) o[y * w + x] = Screen8Rgb(Data[row + x]);
                    break;
                default:
                    for (int x = 0; x < w; x += 4)
                    {
                        int b0 = Data[row + x], b1 = Data[row + x + 1], b2 = Data[row + x + 2], b3 = Data[row + x + 3];
                        int k = (b0 & 7) | (b1 & 7) << 3, j = (b2 & 7) | (b3 & 7) << 3;
                        int[] bs = { b0, b1, b2, b3 };
                        for (int i = 0; i < 4; i++)
                        {
                            int c;
                            if (Mode == MsxMode.Screen12) c = yt[(bs[i] >> 3) << 12 | j << 6 | k];
                            else if ((bs[i] & 8) != 0) c = pal[bs[i] >> 4];
                            else c = yt[((bs[i] >> 4) << 1) << 12 | j << 6 | k];
                            o[y * w + x + i] = c;
                        }
                    }
                    break;
            }
        }
        return o;
    }

    // 実機の見た目のビットマップ (Width x 212。SCREEN 7 は横 512)
    public Bitmap Render()
    {
        int w = Width(Mode);
        var px = DecodeRgb();
        var bmp = new Bitmap(w, Lines, PixelFormat.Format32bppArgb);
        var d = bmp.LockBits(new Rectangle(0, 0, w, Lines), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        var buf = new int[w * Lines];
        for (int i = 0; i < buf.Length; i++) buf[i] = unchecked((int)0xFF000000) | px[i];
        for (int y = 0; y < Lines; y++) Marshal.Copy(buf, y * w, d.Scan0 + y * d.Stride, w);
        bmp.UnlockBits(d);
        return bmp;
    }

    // ---- ファイル形式 ----

    // VDP のパレット書き込み形式 (16 色 x 2 バイト: 0RRR0BBB, 00000GGG)
    public byte[] PaletteBytes()
    {
        var b = new byte[32];
        for (int i = 0; i < 16; i++)
        {
            int p = Palette[i];
            b[i * 2] = (byte)(((p >> 8) & 7) << 4 | (p & 7));
            b[i * 2 + 1] = (byte)((p >> 4) & 7);
        }
        return b;
    }

    // AirFrame の画像ファイル (.AFI)。MSX 側 AIRFRAME.BIN が読む
    //  +0 "AFI1"  +4 画面モード (5/7/8/10/12)  +5 周辺色 (R#7)  +6 データ長  +8 データの 16bit 和
    //  +10 予備 (0)  +16 パレット 32 バイト  +48 データ (VRAM のページ先頭から)
    public byte[] ToAfi()
    {
        var f = new byte[HeaderSize + Data.Length];
        Encoding.ASCII.GetBytes(Magic, 0, 4, f, 0);
        f[4] = (byte)Mode;
        f[5] = Backdrop;
        f[6] = (byte)Data.Length; f[7] = (byte)(Data.Length >> 8);
        int sum = Checksum(Data);
        f[8] = (byte)sum; f[9] = (byte)(sum >> 8);
        Array.Copy(PaletteBytes(), 0, f, 16, 32);
        Array.Copy(Data, 0, f, HeaderSize, Data.Length);
        return f;
    }

    public static int Checksum(byte[] d)
    {
        int s = 0;
        foreach (byte b in d) s += b;
        return s & 0xFFFF;
    }

    public static MsxImage FromAfi(byte[] f)
    {
        if (f.Length < HeaderSize || Encoding.ASCII.GetString(f, 0, 4) != Magic) throw new Exception("AirFrame の画像ファイルではありません");
        var m = new MsxImage();
        m.Mode = (MsxMode)f[4];
        m.Backdrop = f[5];
        int len = f[6] | f[7] << 8;
        if (len != DataSize(m.Mode) || f.Length < HeaderSize + len) throw new Exception("画像ファイルが壊れています");
        m.Data = new byte[len];
        Array.Copy(f, HeaderSize, m.Data, 0, len);
        for (int i = 0; i < 16; i++) m.Palette[i] = (f[16 + i * 2] >> 4 & 7) << 8 | (f[17 + i * 2] & 7) << 4 | (f[16 + i * 2] & 7);
        return m;
    }

    // MSX-BASIC の BSAVE 形式 (BLOAD"名前",S で読める)。パレットはパレットテーブルの位置に入れる
    public string BsaveExtension
    {
        get
        {
            switch (Mode)
            {
                case MsxMode.Screen5: return ".SC5";
                case MsxMode.Screen7: return ".SC7";
                case MsxMode.Screen8: return ".SC8";
                case MsxMode.Screen10: return ".SCA";
                default: return ".SCC";
            }
        }
    }

    public byte[] ToBsave()
    {
        int end, palAt;
        switch (Mode)
        {
            case MsxMode.Screen5: end = 0x7FFF; palAt = 0x7680; break;
            case MsxMode.Screen7: case MsxMode.Screen10: end = 0xFAFF; palAt = 0xFA80; break;
            default: end = Data.Length - 1; palAt = -1; break;
        }
        var f = new byte[7 + end + 1];
        f[0] = 0xFE;
        f[3] = (byte)end; f[4] = (byte)(end >> 8);
        Array.Copy(Data, 0, f, 7, Data.Length);
        if (palAt >= 0) Array.Copy(PaletteBytes(), 0, f, 7 + palAt, 32);
        return f;
    }
}

public static class MsxConvert
{
    // 画面の縦横比: MSX の 256 ドットの横幅 1 ドットは縦の 8/7 (NTSC の実機)
    public const double PixelAspect = 8.0 / 7.0;

    // 情報帯の高さ (ライン数)。帯を入れると絵の部分は 212 - 14 = 198 ライン
    public const int BandLines = 14;

    public static int PictureLines(bool band) { return band ? MsxImage.Lines - BandLines : MsxImage.Lines; }

    // 切り抜き枠の縦横比 (幅 / 高さ)。realAspect=false なら正方形ドット扱い。band=true なら情報帯の分だけ横長
    public static double CropAspect(bool realAspect, bool band)
    {
        return 256.0 * (realAspect ? PixelAspect : 1.0) / PictureLines(band);
    }

    public static double CropAspect(bool realAspect) { return CropAspect(realAspect, false); }

    // src の crop (元画像の座標。はみ出した所は黒) を MSX の画面に変換する
    public static MsxImage Convert(Bitmap src, RectangleF crop, ConvertOptions opt)
    {
        int w = MsxImage.Width(opt.Mode), h = PictureLines(opt.InfoBand);
        float[] px = Sample(src, crop, w, h, opt.Scale);
        Adjust(px, opt);
        var img = Quantize(px, w, h, opt);
        if (opt.InfoBand) DrawBand(img, opt);
        return img;
    }

    // ---- 情報帯 (写真の撮影データのように、画面の下に名前と画面モードを書く) ----
    // 色は黒・灰・白の 3 つだけ。どのモードでもこの 3 色はそのまま出せるようにしてある

    public const int BandGray = 0x555, BandWhite = 0x777;     // パレット形式 (r<<8|g<<4|b)
    static readonly int[] BandColors = { 0, BandGray, BandWhite };

    // 右側に並べる項目 (横 256 ドットに入るように短く。入りきらなければ後ろから省く)
    public static string[] BandItems(ConvertOptions o)
    {
        string res = o.Mode == MsxMode.Screen7 ? "512x212" : "256x212", col;
        switch (o.Mode)
        {
            case MsxMode.Screen8: col = "256 COLORS"; break;
            case MsxMode.Screen10: col = "YJK+16 COLORS"; break;
            case MsxMode.Screen12: col = "19268 COLORS"; break;
            default: col = "16/512 COLORS"; break;
        }
        return new[] { "SCREEN " + (int)o.Mode, res, col };     // SCREEN 10 と 11 は同じ表示なので "SCREEN 10"
    }

    // 256 x BandLines のドットごとの色 (0 黒 / 1 灰 / 2 白)
    public static byte[] BandPixels(ConvertOptions o)
    {
        const int W = 256, H = BandLines, Y0 = 2;
        var lv = new byte[W * H];
        using (var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font("MS Gothic", 10, GraphicsUnit.Pixel))
            using (var white = new SolidBrush(Color.FromArgb(255, 255, 255)))
            using (var gray = new SolidBrush(Color.FromArgb(150, 150, 150)))
            {
                g.Clear(Color.Black);
                g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;   // 1 ドットでくっきり (にじませない)
                var sf = StringFormat.GenericTypographic;
                const string name = "MSX AirFrame";
                g.DrawString(name, font, white, 4, Y0, sf);
                float left = 4 + g.MeasureString(name, font, 1000, sf).Width + 6;
                var items = new List<string>(BandItems(o));
                string text;
                while (true)
                {
                    text = string.Join(" | ", items.ToArray());
                    if (items.Count <= 1 || W - 4 - g.MeasureString(text, font, 1000, sf).Width >= left) break;
                    items.RemoveAt(items.Count - 1);
                }
                float tw = g.MeasureString(text, font, 1000, sf).Width;
                g.DrawString(text, font, gray, W - 4 - tw, Y0, sf);
            }
            var d = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var buf = new int[W * H];
            for (int y = 0; y < H; y++) Marshal.Copy(d.Scan0 + y * d.Stride, buf, y * W, W);
            bmp.UnlockBits(d);
            for (int i = 0; i < buf.Length; i++)
            {
                int v = (buf[i] >> 8) & 255;
                lv[i] = (byte)(v > 200 ? 2 : v > 75 ? 1 : 0);
            }
        }
        return lv;
    }

    static int PalIndex(int[] pal, int p)
    {
        for (int i = 0; i < 16; i++) if (pal[i] == p) return i;
        var rgbs = new int[16];
        for (int i = 0; i < 16; i++) rgbs[i] = MsxImage.PaletteRgb(pal[i]);
        int c = MsxImage.PaletteRgb(p);
        return Nearest(rgbs, (c >> 16) & 255, (c >> 8) & 255, c & 255);
    }

    // 絵の下 (PictureLines 以降) に情報帯を書き込む
    static void DrawBand(MsxImage img, ConvertOptions o)
    {
        var lv = BandPixels(o);
        int top = PictureLines(true), bpl = MsxImage.BytesPerLine(img.Mode);
        int[] idx = { PalIndex(img.Palette, 0), PalIndex(img.Palette, BandGray), PalIndex(img.Palette, BandWhite) };
        byte[] s8 = { 0, 5 << 5 | 5 << 2 | 2, 0xFF };     // SCREEN 8: 黒 / 灰 (R=G=B=5) / 白
        for (int y = 0; y < BandLines; y++)
        {
            int row = (top + y) * bpl, src = y * 256;
            switch (img.Mode)
            {
                case MsxMode.Screen5:
                    for (int x = 0; x < 256; x += 2) img.Data[row + x / 2] = (byte)(idx[lv[src + x]] << 4 | idx[lv[src + x + 1]]);
                    break;
                case MsxMode.Screen7:
                    // 横 512 ドットなので、256 ドットの帯を横 2 倍にする
                    for (int x = 0; x < 256; x++) img.Data[row + x] = (byte)(idx[lv[src + x]] * 0x11);
                    break;
                case MsxMode.Screen8:
                    for (int x = 0; x < 256; x++) img.Data[row + x] = s8[lv[src + x]];
                    break;
                case MsxMode.Screen10:
                    // パレットのドット (A=1) で書く。J, K は使わないので 0
                    for (int x = 0; x < 256; x++) img.Data[row + x] = (byte)(idx[lv[src + x]] << 4 | 8);
                    break;
                default:
                    // SCREEN 12: 文字のある 4 ドットは J=K=3 にすると Y=21 がちょうど灰、Y=31 が白、Y=0 はほぼ黒。
                    // 文字のない 4 ドットは J=K=0, Y=0 で真っ黒
                    for (int x = 0; x < 256; x += 4)
                    {
                        bool any = lv[src + x] != 0 || lv[src + x + 1] != 0 || lv[src + x + 2] != 0 || lv[src + x + 3] != 0;
                        int jk = any ? 3 : 0;
                        int[] low = { jk & 7, jk >> 3 & 7, jk & 7, jk >> 3 & 7 };
                        for (int i = 0; i < 4; i++)
                        {
                            int l = lv[src + x + i];
                            img.Data[row + x + i] = (byte)((l == 2 ? 31 : l == 1 ? 21 : 0) << 3 | low[i]);
                        }
                    }
                    break;
            }
        }
    }

    // must の色を必ず含む 16 色のパレット (残りは絵から選ぶ)。暗い順に並べる
    static int[] PaletteWith(float[] px, float[] weight, int[] must)
    {
        var list = new List<int>();
        foreach (int m in must) if (!list.Contains(m)) list.Add(m);
        foreach (int p in ChoosePalette(px, weight, 16 - list.Count)) if (!list.Contains(p)) list.Add(p);
        if (list.Count < 16)
            foreach (int p in ChoosePalette(px, weight, 16)) { if (list.Count >= 16) break; if (!list.Contains(p)) list.Add(p); }
        for (int v = 0; v < 512 && list.Count < 16; v++) if (!list.Contains(Pal9(v))) list.Add(Pal9(v));
        list.Sort((p, q) => Luma(p).CompareTo(Luma(q)));
        return list.ToArray();
    }

    // 縮小・切り抜きをして 0-255 の RGB (float) を返す
    public static float[] Sample(Bitmap src, RectangleF crop, int w, int h, ScaleMode scale)
    {
        using (var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Black);
                var bounds = new RectangleF(0, 0, src.Width, src.Height);
                var inter = RectangleF.Intersect(crop, bounds);
                if (inter.Width > 0 && inter.Height > 0)
                {
                    g.InterpolationMode = scale == ScaleMode.Pixel ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.CompositingMode = CompositingMode.SourceCopy;
                    var dr = new RectangleF((inter.X - crop.X) * w / crop.Width, (inter.Y - crop.Y) * h / crop.Height,
                                            inter.Width * w / crop.Width, inter.Height * h / crop.Height);
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);   // 端が薄くならないように
                        g.DrawImage(src, new[] { dr.Location, new PointF(dr.Right, dr.Top), new PointF(dr.Left, dr.Bottom) },
                                    inter, GraphicsUnit.Pixel, ia);
                    }
                }
            }
            var d = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var buf = new int[w * h];
            for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, buf, y * w, w);
            dst.UnlockBits(d);
            var px = new float[w * h * 3];
            for (int i = 0; i < buf.Length; i++)
            {
                int c = buf[i], a = (c >> 24) & 255;
                // 透明部分は黒の上に重ねる
                px[i * 3] = ((c >> 16) & 255) * a / 255f;
                px[i * 3 + 1] = ((c >> 8) & 255) * a / 255f;
                px[i * 3 + 2] = (c & 255) * a / 255f;
            }
            return px;
        }
    }

    // 明るさ・コントラスト・彩度
    public static void Adjust(float[] px, ConvertOptions o)
    {
        if (o.Brightness == 0 && o.Contrast == 0 && o.Saturation == 0) return;
        float br = o.Brightness * 1.28f;
        float ct = o.Contrast >= 0 ? 1 + o.Contrast / 50f : 1 + o.Contrast / 100f;
        float st = 1 + o.Saturation / 100f;
        for (int i = 0; i < px.Length; i += 3)
        {
            float r = px[i], g = px[i + 1], b = px[i + 2];
            float l = 0.299f * r + 0.587f * g + 0.114f * b;
            r = l + (r - l) * st; g = l + (g - l) * st; b = l + (b - l) * st;
            r = (r - 128) * ct + 128 + br; g = (g - 128) * ct + 128 + br; b = (b - 128) * ct + 128 + br;
            px[i] = Clamp255(r); px[i + 1] = Clamp255(g); px[i + 2] = Clamp255(b);
        }
    }

    static float Clamp255(float v) { return v < 0 ? 0 : v > 255 ? 255 : v; }

    // 色の差 (人の目に合わせて緑を重く)
    const float WR = 3, WG = 4, WB = 2;
    static float Dist(float r, float g, float b, int rgb)
    {
        float dr = r - ((rgb >> 16) & 255), dg = g - ((rgb >> 8) & 255), db = b - (rgb & 255);
        return WR * dr * dr + WG * dg * dg + WB * db * db;
    }

    // 4x4 のディザ行列 (-0.5 .. 0.5)
    static readonly float[] Bayer = Make4x4();
    static float[] Make4x4()
    {
        int[] m = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
        var f = new float[16];
        for (int i = 0; i < 16; i++) f[i] = (m[i] + 0.5f) / 16f - 0.5f;
        return f;
    }

    public static MsxImage Quantize(float[] px, int w, int h, ConvertOptions opt)
    {
        var img = new MsxImage();
        img.Mode = opt.Mode;
        img.Data = new byte[MsxImage.DataSize(opt.Mode)];
        for (int i = 0; i < 16; i++) img.Palette[i] = DefaultPalette[i];
        switch (opt.Mode)
        {
            case MsxMode.Screen5:
            case MsxMode.Screen7:
                img.Palette = opt.InfoBand ? PaletteWith(px, null, BandColors) : ChoosePalette(px, null, 16);
                QuantizePalette(px, w, h, img, opt.Dither);
                img.Backdrop = (byte)Darkest(img.Palette);
                break;
            case MsxMode.Screen8:
                QuantizeScreen8(px, w, h, img, opt.Dither);
                break;
            case MsxMode.Screen12:
                EncodeYjk(px, w, h, img, opt.Dither, false);
                break;
            case MsxMode.Screen10:
                EncodeYae(px, w, h, img, opt.Dither, opt.InfoBand);
                break;
        }
        return img;
    }

    public static readonly int[] DefaultPalette =
        { 0x000, 0x000, 0x161, 0x373, 0x117, 0x237, 0x511, 0x267, 0x711, 0x733, 0x661, 0x664, 0x141, 0x625, 0x555, 0x777 };

    // 周辺色にする、黒に一番近い色 (r+g+b が最小)。
    // 明るさ (輝度) で選ぶと純粋な青が「一番暗い」になって、周りが真っ青になる (実機で確認)
    public static int Darkest(int[] pal)
    {
        int best = 0, bl = int.MaxValue;
        for (int i = 0; i < 16; i++)
        {
            int c = MsxImage.PaletteRgb(pal[i]);
            int l = ((c >> 16) & 255) + ((c >> 8) & 255) + (c & 255);
            if (l < bl) { bl = l; best = i; }
        }
        return best;
    }

    // ---- 誤差拡散 (Floyd-Steinberg) の共通部分 ----
    // err は (w+2) x 2 行分。target に誤差を足した値を返し、決めた色との差を配る
    class Diffuser
    {
        readonly int w; readonly float damp; float[] cur, next;
        // damp: 配る誤差の割合 (1 未満にすると細かいノイズが減る)
        public Diffuser(int w, float damp) { this.w = w; this.damp = damp; cur = new float[(w + 2) * 3]; next = new float[(w + 2) * 3]; }
        public void NewLine() { var t = cur; cur = next; next = t; Array.Clear(next, 0, next.Length); }
        // 元の値に誤差を足して 0-255 に収める (色域の外で誤差がたまり続けないように)
        public float Apply(float v, int x, int c) { return Clamp255(v + cur[(x + 1) * 3 + c]); }
        // 誤差を配る。right=false なら右隣の分は下の行へ回す (YJK の 4 ドットのまとまり用)
        public void Spread(int x, float er, float eg, float eb, bool right)
        {
            float[] e = { er, eg, eb };
            for (int c = 0; c < 3; c++)
            {
                float v = e[c] * damp;
                int i = (x + 1) * 3 + c;
                if (right) cur[i + 3] += v * 7 / 16f; else next[i + 3] += v * 7 / 16f;
                next[i - 3] += v * 3 / 16f;
                next[i] += v * 5 / 16f;
                next[i + 3] += v * 1 / 16f;
            }
        }
    }

    // ---- SCREEN 8: GGGRRRBB 固定 256 色 ----
    static void QuantizeScreen8(float[] px, int w, int h, MsxImage img, DitherMode dm)
    {
        var df = new Diffuser(w, 1f);
        var blueLv = new int[4];
        for (int i = 0; i < 4; i++) blueLv[i] = MsxImage.Screen8Rgb(i) & 255;
        for (int y = 0; y < h; y++)
        {
            df.NewLine();
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 3;
                float r = px[p], g = px[p + 1], b = px[p + 2];
                if (dm == DitherMode.Diffusion) { r = df.Apply(r, x, 0); g = df.Apply(g, x, 1); b = df.Apply(b, x, 2); }
                else if (dm == DitherMode.Ordered)
                {
                    float t = Bayer[(y & 3) * 4 + (x & 3)];
                    r += t * 36.4f; g += t * 36.4f; b += t * 85f;
                }
                int ri = Level7(r), gi = Level7(g);
                int bi = 0; float bd = float.MaxValue;
                for (int i = 0; i < 4; i++) { float d = Math.Abs(b - blueLv[i]); if (d < bd) { bd = d; bi = i; } }
                int c = gi << 5 | ri << 2 | bi;
                img.Data[y * 256 + x] = (byte)c;
                if (dm == DitherMode.Diffusion)
                {
                    int rgb = MsxImage.Screen8Rgb(c);
                    df.Spread(x, r - ((rgb >> 16) & 255), g - ((rgb >> 8) & 255), b - (rgb & 255), true);
                }
            }
        }
    }

    static int Level7(float v)
    {
        int i = (int)Math.Round(v * 7 / 255f);
        return i < 0 ? 0 : i > 7 ? 7 : i;
    }

    // ---- SCREEN 5 / 7: 512 色中 16 色 ----
    static void QuantizePalette(float[] px, int w, int h, MsxImage img, DitherMode dm)
    {
        var pal = new int[16];
        for (int i = 0; i < 16; i++) pal[i] = MsxImage.PaletteRgb(img.Palette[i]);
        var df = new Diffuser(w, 0.85f);
        int bpl = MsxImage.BytesPerLine(img.Mode);
        for (int y = 0; y < h; y++)
        {
            df.NewLine();
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 3;
                float r = px[p], g = px[p + 1], b = px[p + 2];
                if (dm == DitherMode.Diffusion) { r = df.Apply(r, x, 0); g = df.Apply(g, x, 1); b = df.Apply(b, x, 2); }
                else if (dm == DitherMode.Ordered)
                {
                    float t = Bayer[(y & 3) * 4 + (x & 3)] * 40f;
                    r += t; g += t; b += t;
                }
                int c = Nearest(pal, r, g, b);
                int at = y * bpl + (x >> 1);
                if ((x & 1) == 0) img.Data[at] = (byte)(c << 4); else img.Data[at] |= (byte)c;
                if (dm == DitherMode.Diffusion)
                {
                    int rgb = pal[c];
                    df.Spread(x, r - ((rgb >> 16) & 255), g - ((rgb >> 8) & 255), b - (rgb & 255), true);
                }
            }
        }
    }

    static int Nearest(int[] pal, float r, float g, float b)
    {
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i < pal.Length; i++)
        {
            float d = Dist(r, g, b, pal[i]);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    // 512 色 (各 3bit) から count 色を選ぶ。weight があればドットごとの重み
    //  1. 各 5bit に丸めたヒストグラム  2. メディアンカットで初期値  3. k-means
    //  4. 3bit に丸めてから、割り当て直し・丸め直しを数回
    public static int[] ChoosePalette(float[] px, float[] weight, int count)
    {
        var hw = new Dictionary<int, double[]>();     // key -> [重み, r和, g和, b和]
        int n = px.Length / 3;
        for (int i = 0; i < n; i++)
        {
            double wt = weight == null ? 1 : weight[i];
            if (wt <= 0) continue;
            float r = px[i * 3], g = px[i * 3 + 1], b = px[i * 3 + 2];
            int key = (int)r >> 3 << 10 | (int)g >> 3 << 5 | (int)b >> 3;
            double[] e;
            if (!hw.TryGetValue(key, out e)) { e = new double[4]; hw[key] = e; }
            e[0] += wt; e[1] += r * wt; e[2] += g * wt; e[3] += b * wt;
        }
        var bins = new List<double[]>();      // [重み, r, g, b] (平均色)
        foreach (var e in hw.Values) bins.Add(new[] { e[0], e[1] / e[0], e[2] / e[0], e[3] / e[0] });
        var result = new int[count];
        if (bins.Count == 0) { Array.Copy(DefaultPalette, result, Math.Min(count, 16)); return result; }

        // メディアンカット
        var boxes = new List<List<double[]>> { bins };
        while (boxes.Count < count)
        {
            int bi = -1; double bestScore = 0; int bestAxis = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                if (boxes[i].Count < 2) continue;
                for (int a = 1; a <= 3; a++)
                {
                    double lo = double.MaxValue, hi = double.MinValue, wsum = 0;
                    foreach (var e in boxes[i]) { lo = Math.Min(lo, e[a]); hi = Math.Max(hi, e[a]); wsum += e[0]; }
                    double aw = a == 1 ? WR : a == 2 ? WG : WB;
                    double score = (hi - lo) * Math.Sqrt(aw) * Math.Sqrt(wsum);
                    if (score > bestScore) { bestScore = score; bi = i; bestAxis = a; }
                }
            }
            if (bi < 0) break;
            var box = boxes[bi];
            int ax = bestAxis;
            box.Sort((p, q) => p[ax].CompareTo(q[ax]));
            double total = 0; foreach (var e in box) total += e[0];
            double acc = 0; int cut = 1;
            for (int i = 0; i < box.Count - 1; i++) { acc += box[i][0]; if (acc >= total / 2) { cut = i + 1; break; } }
            boxes[bi] = box.GetRange(0, cut);
            boxes.Add(box.GetRange(cut, box.Count - cut));
        }
        var cen = new List<double[]>();
        foreach (var box in boxes) cen.Add(Centroid(box));

        // k-means (連続値)
        for (int it = 0; it < 8; it++) cen = KMeansStep(bins, cen, false);
        // 3bit に丸めて、さらに割り当て直す
        for (int it = 0; it < 4; it++) cen = KMeansStep(bins, cen, true);

        // 重複をなくし、足りない分は誤差の大きい色で埋める
        var pal = new List<int>();
        foreach (var c in cen)
        {
            int p = ToPal(c);
            if (!pal.Contains(p)) pal.Add(p);
        }
        while (pal.Count < count)
        {
            double worst = -1; int wp = 0;
            foreach (var e in bins)
            {
                int p = ToPal(e);
                if (pal.Contains(p)) continue;
                double d = double.MaxValue;
                foreach (int q in pal) d = Math.Min(d, Dist((float)e[1], (float)e[2], (float)e[3], MsxImage.PaletteRgb(q)));
                d *= e[0];
                if (d > worst) { worst = d; wp = p; }
            }
            if (worst < 0) { for (int v = 0; v < 512 && pal.Count < count; v++) if (!pal.Contains(Pal9(v))) pal.Add(Pal9(v)); break; }
            pal.Add(wp);
        }
        // 暗い順に並べる (見やすさのため。0 番は一番暗い色)
        pal.Sort((p, q) => Luma(p).CompareTo(Luma(q)));
        for (int i = 0; i < count; i++) result[i] = pal[i];
        return result;
    }

    static int Pal9(int v) { return (v >> 6 & 7) << 8 | (v >> 3 & 7) << 4 | (v & 7); }
    static int Luma(int p) { int c = MsxImage.PaletteRgb(p); return ((c >> 16) & 255) * 3 + ((c >> 8) & 255) * 6 + (c & 255); }
    static int ToPal(double[] c) { return Level7((float)c[1]) << 8 | Level7((float)c[2]) << 4 | Level7((float)c[3]); }

    static double[] Centroid(List<double[]> box)
    {
        double w = 0, r = 0, g = 0, b = 0;
        foreach (var e in box) { w += e[0]; r += e[1] * e[0]; g += e[2] * e[0]; b += e[3] * e[0]; }
        return w > 0 ? new[] { w, r / w, g / w, b / w } : new double[] { 0, 0, 0, 0 };
    }

    static List<double[]> KMeansStep(List<double[]> bins, List<double[]> cen, bool snap)
    {
        int k = cen.Count;
        var rgb = new int[k];
        for (int i = 0; i < k; i++)
        {
            if (snap) rgb[i] = MsxImage.PaletteRgb(ToPal(cen[i]));
            else rgb[i] = (int)Math.Round(cen[i][1]) << 16 | (int)Math.Round(cen[i][2]) << 8 | (int)Math.Round(cen[i][3]);
        }
        var acc = new double[k, 4];
        foreach (var e in bins)
        {
            int best = 0; float bd = float.MaxValue;
            for (int i = 0; i < k; i++)
            {
                float d = Dist((float)e[1], (float)e[2], (float)e[3], rgb[i]);
                if (d < bd) { bd = d; best = i; }
            }
            acc[best, 0] += e[0]; acc[best, 1] += e[1] * e[0]; acc[best, 2] += e[2] * e[0]; acc[best, 3] += e[3] * e[0];
        }
        var o = new List<double[]>();
        for (int i = 0; i < k; i++)
        {
            if (acc[i, 0] > 0) o.Add(new[] { acc[i, 0], acc[i, 1] / acc[i, 0], acc[i, 2] / acc[i, 0], acc[i, 3] / acc[i, 0] });
            else o.Add(cen[i]);
        }
        return o;
    }

    // ---- SCREEN 12 (YJK) / SCREEN 10・11 (YJK + パレット) ----
    // 横 4 ドットで J, K (各 6bit) を共有し、ドットごとに Y (12: 5bit / 10: 4bit) を持つ。
    // SCREEN 10/11 は bit3 (A) が 1 のドットだけ上位 4bit がパレット番号になる。

    // ブロック (4 ドット) の J, K と各ドットの値を決める。t は 4 ドット x RGB。
    // palRgb != null なら YAE (Y は偶数のみ、パレットも候補)。戻り値は誤差の合計
    static float EncodeBlock(float[] t, int[] palRgb, int[] outY, bool[] outPal, out int outJ, out int outK, float[] errOut)
    {
        int[] yt = MsxImage.YjkTable;
        bool yae = palRgb != null;
        float[] R = new float[4], G = new float[4], B = new float[4];
        float sj = 0, sk = 0; int cnt = 0;
        int[] bestPalIdx = new int[4]; float[] bestPalD = new float[4];
        for (int i = 0; i < 4; i++)
        {
            R[i] = t[i * 3] * 31 / 255f; G[i] = t[i * 3 + 1] * 31 / 255f; B[i] = t[i * 3 + 2] * 31 / 255f;
            float y = B[i] / 2 + R[i] / 4 + G[i] / 8;
            if (yae)
            {
                bestPalD[i] = float.MaxValue;
                for (int p = 0; p < 16; p++)
                {
                    float d = Dist(t[i * 3], t[i * 3 + 1], t[i * 3 + 2], palRgb[p]);
                    if (d < bestPalD[i]) { bestPalD[i] = d; bestPalIdx[i] = p; }
                }
            }
            sj += R[i] - y; sk += G[i] - y; cnt++;
        }
        int j0 = (int)Math.Round(sj / cnt), k0 = (int)Math.Round(sk / cnt);
        float bestTotal = float.MaxValue;
        int bj = 0, bk = 0;
        int[] tmpY = new int[4]; bool[] tmpP = new bool[4]; float[] tmpE = new float[4];
        int step = yae ? 2 : 1;
        for (int j = Math.Max(-32, j0 - 3); j <= Math.Min(31, j0 + 3); j++)
            for (int k = Math.Max(-32, k0 - 3); k <= Math.Min(31, k0 + 3); k++)
            {
                float total = 0;
                for (int i = 0; i < 4 && total < bestTotal; i++)
                {
                    // 最小二乗の Y (クリップ前) を中心に近くを試す
                    float ys = (WR * (R[i] - j) + WG * (G[i] - k) + WB * 1.25f * (B[i] + (2 * j + k) / 4f)) / (WR + WG + WB * 25 / 16f);
                    int yc = (int)Math.Round(ys);
                    float bd = float.MaxValue; int by = 0;
                    for (int y = yc - 2; y <= yc + 2; y++)
                    {
                        int yy = y;
                        if (yae) yy &= ~1;
                        if (yy < 0) yy = 0; else if (yy > 31) yy = yae ? 30 : 31;
                        float d = Dist(t[i * 3], t[i * 3 + 1], t[i * 3 + 2], yt[yy << 12 | (j & 63) << 6 | (k & 63)]);
                        if (d < bd) { bd = d; by = yy; }
                    }
                    tmpY[i] = by; tmpP[i] = false; tmpE[i] = bd;
                    if (yae && bestPalD[i] < bd) { tmpP[i] = true; tmpY[i] = bestPalIdx[i]; tmpE[i] = bestPalD[i]; }
                    total += tmpE[i];
                }
                if (total < bestTotal)
                {
                    bestTotal = total; bj = j; bk = k;
                    Array.Copy(tmpY, outY, 4); Array.Copy(tmpP, outPal, 4);
                    if (errOut != null) Array.Copy(tmpE, errOut, 4);
                }
            }
        outJ = bj; outK = bk;
        return bestTotal;
    }

    static void EncodeYjk(float[] px, int w, int h, MsxImage img, DitherMode dm, bool yae)
    {
        int[] palRgb = null;
        if (yae)
        {
            palRgb = new int[16];
            for (int i = 0; i < 16; i++) palRgb[i] = MsxImage.PaletteRgb(img.Palette[i]);
        }
        int[] yt = MsxImage.YjkTable;
        var df = new Diffuser(w, 0.8f);
        var t = new float[12];
        var ys = new int[4]; var usePal = new bool[4];
        float amp = yae ? 16f : 8f;
        for (int y = 0; y < h; y++)
        {
            df.NewLine();
            for (int x = 0; x < w; x += 4)
            {
                for (int i = 0; i < 4; i++)
                {
                    int p = (y * w + x + i) * 3;
                    for (int c = 0; c < 3; c++)
                    {
                        float v = px[p + c];
                        if (dm == DitherMode.Diffusion) v = df.Apply(v, x + i, c);
                        else if (dm == DitherMode.Ordered) v += Bayer[(y & 3) * 4 + ((x + i) & 3)] * amp;
                        t[i * 3 + c] = v;
                    }
                }
                int j, k;
                EncodeBlock(t, palRgb, ys, usePal, out j, out k, null);
                int kb = k & 63, jb = j & 63;
                int[] low = { kb & 7, kb >> 3, jb & 7, jb >> 3 };
                for (int i = 0; i < 4; i++)
                {
                    int b, rgb;
                    if (!yae) { b = ys[i] << 3 | low[i]; rgb = yt[ys[i] << 12 | jb << 6 | kb]; }
                    else if (usePal[i]) { b = ys[i] << 4 | 8 | low[i]; rgb = palRgb[ys[i]]; }
                    else { b = (ys[i] >> 1) << 4 | low[i]; rgb = yt[ys[i] << 12 | jb << 6 | kb]; }
                    img.Data[y * 256 + x + i] = (byte)b;
                    if (dm == DitherMode.Diffusion)
                        df.Spread(x + i, t[i * 3] - ((rgb >> 16) & 255), t[i * 3 + 1] - ((rgb >> 8) & 255), t[i * 3 + 2] - (rgb & 255), i == 3);
                }
            }
        }
    }

    // SCREEN 10/11: まず YJK だけで変換して誤差の大きいドットを調べ、そこを直せる 16 色をパレットにする
    static void EncodeYae(float[] px, int w, int h, MsxImage img, DitherMode dm, bool band)
    {
        int n = w * h;
        var weight = new float[n];
        var t = new float[12];
        var ys = new int[4]; var usePal = new bool[4]; var err = new float[4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x += 4)
            {
                for (int i = 0; i < 12; i++) t[i] = px[(y * w + x) * 3 + i];
                int j, k;
                EncodeBlock(t, null, ys, usePal, out j, out k, err);
                // Y が 4bit なので偶数に丸めた時の誤差で見る
                for (int i = 0; i < 4; i++)
                {
                    int yy = ys[i] & ~1;
                    var yt = MsxImage.YjkTable;
                    float d = Math.Min(Dist(t[i * 3], t[i * 3 + 1], t[i * 3 + 2], yt[yy << 12 | (j & 63) << 6 | (k & 63)]),
                                       Dist(t[i * 3], t[i * 3 + 1], t[i * 3 + 2], yt[Math.Min(30, yy + 2) << 12 | (j & 63) << 6 | (k & 63)]));
                    weight[y * w + x + i] = d;
                }
            }
        // SCREEN 10/11 の周辺色 (R#7) はパレットの番号で出る (実機で確認)。周りを黒にするため、
        // 1 色は必ず黒 (000) にする (黒は YJK でも出せるので、絵への影響は小さい)。情報帯があれば灰と白も
        img.Palette = PaletteWith(px, weight, band ? BandColors : new[] { 0 });
        EncodeYjk(px, w, h, img, dm, true);
        img.Backdrop = (byte)Darkest(img.Palette);
    }
}
