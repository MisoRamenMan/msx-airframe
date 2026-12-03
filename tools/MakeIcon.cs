// アプリのアイコンを作る: app\AirFrame.ico (16/32/48/64/128/256) と docs\icon.png (256)
//  デザイン: 紺の角丸の上に、金の額縁に入った MSX 風の風景 (空・太陽・山)。額の上から WiFi の電波。
//  32x32 のドット絵として描き (色は MSX の 512 色の範囲)、大きいサイズは整数倍に拡大する。
//  16x16 は専用に簡略化した図。
// ビルド: csc /r:System.Drawing.dll tools\MakeIcon.cs  実行: MakeIcon.exe <出力フォルダ (リポジトリの直下)>
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

static class MakeIcon
{
    // MSX の 3bit レベル (0-7) から色を作る
    static readonly int[] Lv = { 0, 36, 73, 109, 146, 182, 219, 255 };
    static Color C(int r, int g, int b) { return Color.FromArgb(Lv[r], Lv[g], Lv[b]); }

    static readonly Color Clear = Color.Transparent;
    static readonly Color Bg = C(1, 1, 3);
    static readonly Color FrameHi = C(7, 7, 4), Frame = C(6, 5, 2), FrameLo = C(4, 3, 1), FrameIn = C(2, 1, 0);
    static readonly Color Sky1 = C(1, 1, 4), Sky2 = C(3, 2, 5), Sky3 = C(6, 3, 5), Sun = C(7, 7, 2);
    static readonly Color Mtn = C(1, 4, 2), MtnHi = C(2, 5, 3), Mtn2 = C(1, 3, 2), Ground = C(1, 2, 1);
    static readonly Color Wave = C(3, 6, 7);

    // WiFi の電波 (32x32 では x 8-23, y 1-7 / 16x16 では x 4-11, y 0-2)
    static readonly string[] Wifi32 =
    {
        "....########....",
        "..##........##..",
        ".#....####....#.",
        "....##....##....",
        "................",
        ".......##.......",
        ".......##.......",
    };
    static readonly string[] Wifi16 =
    {
        "..####..",
        ".#....#.",
        "...##...",
    };

    // 32x32 のドット (x, y は 0-31)
    static Color Px32(int x, int y)
    {
        // 角丸の背景 (半径 5)
        if (!InRound(x, y, 32, 5)) return Clear;
        // WiFi (額の上の真ん中から上へ)
        if (y >= 1 && y <= 7 && x >= 8 && x <= 23 && Wifi32[y - 1][x - 8] == '#') return Wave;
        // 額縁 x 3-28, y 9-28 (幅 3: 外側の明るい線 / 金 / 内側の影)
        if (x >= 3 && x <= 28 && y >= 9 && y <= 28)
        {
            bool outer = x == 3 || x == 28 || y == 9 || y == 28;
            bool mid = x == 4 || x == 27 || y == 10 || y == 27;
            bool inner = x == 5 || x == 26 || y == 11 || y == 26;
            if (outer) return (x == 28 || y == 28) ? FrameLo : FrameHi;
            if (mid) return Frame;
            if (inner) return (x == 5 || y == 11) ? FrameIn : FrameLo;
            return Picture(x - 6, y - 12);      // 20 x 14
        }
        return Bg;
    }

    // 額の中の絵 (px 0-19, py 0-13)
    static Color Picture(int px, int py)
    {
        double sx = px - 14.5, sy = py - 4.5;
        // 山: 手前 (頂上 6,4) と奥 (頂上 14,8)。どちらも傾き 1
        if (py >= 12) return Ground;
        if (py >= 4 + Math.Abs(px - 6)) return (px <= 6 && py == 4 + Math.Abs(px - 6)) ? MtnHi : Mtn;
        if (py >= 8 + Math.Abs(px - 14)) return Mtn2;
        if (sx * sx + sy * sy <= 6.5) return Sun;
        if (py <= 2) return Sky1;
        if (py <= 6) return Sky2;
        return Sky3;
    }

    // 16x16 用 (細部を省いた図)
    static Color Px16(int x, int y)
    {
        if (!InRound(x, y, 16, 3)) return Clear;
        if (y <= 2 && x >= 4 && x <= 11 && Wifi16[y][x - 4] == '#') return Wave;
        if (x >= 1 && x <= 14 && y >= 4 && y <= 14)
        {
            if (x == 1 || y == 4) return FrameHi;
            if (x == 14 || y == 14) return FrameLo;
            if (x == 2 || x == 13 || y == 5 || y == 13) return Frame;
            int px = x - 3, py = y - 6;         // 10 x 7
            if (py >= 6) return Ground;
            if (py >= 3 + Math.Abs(px - 3) && px <= 7) return Mtn;
            if (py >= 4 + Math.Abs(px - 7) / 2) return Mtn2;
            double sx = px - 7, sy = py - 2.5;
            if (sx * sx + sy * sy <= 2.3) return Sun;
            return py <= 1 ? Sky1 : py <= 3 ? Sky2 : Sky3;
        }
        return Bg;
    }

    static bool InRound(int x, int y, int n, int rad)
    {
        double cx = Math.Min(Math.Max(x + 0.5, rad), n - rad), cy = Math.Min(Math.Max(y + 0.5, rad), n - rad);
        double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
        return dx * dx + dy * dy <= rad * rad;
    }

    static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        if (size == 16) { for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) bmp.SetPixel(x, y, Px16(x, y)); return bmp; }
        if (size == 48)
        {
            // 48 は 32 の整数倍にならないので、16x16 の図を 3 倍にする (ぼかさずにくっきり)
            for (int y = 0; y < 48; y++) for (int x = 0; x < 48; x++) bmp.SetPixel(x, y, Px16(x / 3, y / 3));
            return bmp;
        }
        int k = size / 32;
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) bmp.SetPixel(x, y, Px32(x / k, y / k));
        return bmp;
    }

    // ICO (16-64 は BMP 形式、128 と 256 は PNG 形式で格納)
    static void WriteIco(string path, int[] sizes)
    {
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
            using (var b = Draw(sizes[i])) images[i] = sizes[i] >= 128 ? Png(b) : Dib(b);
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var im in images) w.Write(im);
        }
    }

    static byte[] Png(Bitmap b) { using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); } }

    static byte[] Dib(Bitmap b)
    {
        int n = b.Width, maskStride = ((n + 31) / 32) * 4;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(n * n * 4 + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = n - 1; y >= 0; y--)
                for (int x = 0; x < n; x++) { var c = b.GetPixel(x, y); w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A); }
            for (int y = n - 1; y >= 0; y--)
            {
                var row = new byte[maskStride];
                for (int x = 0; x < n; x++) if (b.GetPixel(x, y).A == 0) row[x >> 3] |= (byte)(0x80 >> (x & 7));
                w.Write(row);
            }
            return ms.ToArray();
        }
    }

    static int Main(string[] args)
    {
        string root = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        WriteIco(Path.Combine(root, "app", "AirFrame.ico"), new[] { 16, 32, 48, 64, 128, 256 });
        using (var b = Draw(256)) b.Save(Path.Combine(root, "docs", "icon.png"), ImageFormat.Png);
        // 確認用: 各サイズを並べた画像
        using (var sheet = new Bitmap(16 + 32 + 48 + 64 + 128 + 256 + 70, 266))
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(235, 235, 240));
            int x = 5;
            foreach (int s in new[] { 256, 128, 64, 48, 32, 16 })
                using (var b = Draw(s)) { g.DrawImageUnscaled(b, x, 5); x += s + 10; }
            sheet.Save(Path.Combine(root, "build", "icon-sizes.png"), ImageFormat.Png);
        }
        Console.WriteLine("wrote app\\AirFrame.ico, docs\\icon.png");
        return 0;
    }
}
