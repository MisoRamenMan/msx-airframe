// 変換エンジン (app\MsxConvert.cs) のテスト
//  usage: ConvTest.exe <出力フォルダ> [画像ファイル...]
//  合成したイラスト風の画像 (と指定した画像) を全モード x 全ディザで変換し、
//  画質 (PSNR)・ファイル形式・処理時間を確かめて、見比べ用の PNG を書き出す。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class ConvTest
{
    static int fail;
    static void Check(bool ok, string msg)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + msg);
        if (!ok) fail++;
    }

    public static int Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : "build";
        Directory.CreateDirectory(outDir);
        var srcs = new List<KeyValuePair<string, Bitmap>>();
        srcs.Add(new KeyValuePair<string, Bitmap>("synthetic", MakeIllustration(1200, 900)));
        for (int i = 1; i < args.Length; i++) srcs.Add(new KeyValuePair<string, Bitmap>(Path.GetFileNameWithoutExtension(args[i]), new Bitmap(args[i])));

        MsxMode[] modes = { MsxMode.Screen5, MsxMode.Screen7, MsxMode.Screen8, MsxMode.Screen10, MsxMode.Screen12 };
        // ディザなしでの PSNR の下限 (合成画像)。YJK > SCREEN 8 > 16 色 の順に良くなるはず
        var minPsnr = new Dictionary<MsxMode, double> {
            { MsxMode.Screen5, 24 }, { MsxMode.Screen7, 24 }, { MsxMode.Screen8, 20 }, { MsxMode.Screen10, 28 }, { MsxMode.Screen12, 29 } };

        Console.WriteLine("--- 表示色の計算");
        Check(MsxImage.YjkRgb(31, 0, 0) == 0xFFFFFF, "YJK 白");
        Check(MsxImage.YjkRgb(0, 0, 0) == 0, "YJK 黒");
        Check(MsxImage.Screen8Rgb(0xFF) == 0xFFFFFF && MsxImage.Screen8Rgb(0x1C) == 0xFF0000 && MsxImage.Screen8Rgb(0xE0) == 0x00FF00 && MsxImage.Screen8Rgb(3) == 0x0000FF, "SCREEN 8 白/赤/緑/青");
        Check(Math.Abs(MsxConvert.CropAspect(true) - 256 * 8.0 / 7 / 212) < 1e-9, "切り抜き枠の比率 " + MsxConvert.CropAspect(true).ToString("0.000"));

        foreach (var s in srcs)
        {
            Console.WriteLine("--- " + s.Key + " (" + s.Value.Width + "x" + s.Value.Height + ")");
            var bmp = s.Value;
            // 画面比率どおりに中央を切り抜く
            double asp = MsxConvert.CropAspect(true);
            float cw = bmp.Width, ch = (float)(bmp.Width / asp);
            if (ch > bmp.Height) { ch = bmp.Height; cw = (float)(ch * asp); }
            var crop = new RectangleF((bmp.Width - cw) / 2, (bmp.Height - ch) / 2, cw, ch);
            var sheet = new List<Bitmap>();
            var labels = new List<string>();
            foreach (var m in modes)
            {
                foreach (DitherMode d in new[] { DitherMode.None, DitherMode.Ordered, DitherMode.Diffusion })
                {
                    var o = new ConvertOptions { Mode = m, Dither = d };
                    var sw = Stopwatch.StartNew();
                    var img = MsxConvert.Convert(bmp, crop, o);
                    sw.Stop();
                    float[] refPx = MsxConvert.Sample(bmp, crop, MsxImage.Width(m), MsxImage.Lines, ScaleMode.Smooth);
                    double psnr = Psnr(refPx, img.DecodeRgb());
                    string tag = MsxImage.ModeName(m) + " " + d;
                    bool okSize = img.Data.Length == MsxImage.DataSize(m);
                    bool okPsnr = d != DitherMode.None || s.Key != "synthetic" || psnr >= minPsnr[m];
                    Check(okSize && okPsnr && sw.ElapsedMilliseconds < 5000,
                        string.Format("{0,-24} PSNR {1,5:0.0} dB  {2,5} ms", tag, psnr, sw.ElapsedMilliseconds));
                    // ファイル形式の往復
                    var afi = img.ToAfi();
                    var back = MsxImage.FromAfi(afi);
                    bool same = back.Mode == img.Mode && back.Backdrop == img.Backdrop;
                    for (int i = 0; i < 16; i++) same &= back.Palette[i] == img.Palette[i];
                    for (int i = 0; i < img.Data.Length && same; i++) same &= back.Data[i] == img.Data[i];
                    if (!same) Check(false, tag + ": AFI の読み書きが一致しない");
                    var bs = img.ToBsave();
                    int end = bs[3] | bs[4] << 8;
                    if (bs[0] != 0xFE || bs.Length != end + 8) Check(false, tag + ": BSAVE 形式の長さ");
                    if (MsxImage.UsesPalette(m) && m != MsxMode.Screen5 && bs.Length < 7 + 0xFA80 + 32) Check(false, tag + ": BSAVE にパレットがない");
                    if (d == DitherMode.Diffusion) { sheet.Add(Scaled(img.Render(), m)); labels.Add(tag); }
                }
            }
            // 元画像 (同じ切り抜き) を先頭に並べた見比べ用の画像
            float[] src = MsxConvert.Sample(bmp, crop, 256, MsxImage.Lines, ScaleMode.Smooth);
            sheet.Insert(0, Scaled(FromFloat(src, 256, MsxImage.Lines), MsxMode.Screen8)); labels.Insert(0, "元画像");
            string file = Path.Combine(outDir, "conv-" + s.Key + ".png");
            SaveSheet(sheet, labels, file);
            Console.WriteLine("  wrote " + file);
            // 調整 (明るさ等) が効くこと
            var adj = MsxConvert.Convert(bmp, crop, new ConvertOptions { Mode = MsxMode.Screen8, Brightness = 50 });
            var nor = MsxConvert.Convert(bmp, crop, new ConvertOptions { Mode = MsxMode.Screen8 });
            Check(MeanLuma(adj.DecodeRgb()) > MeanLuma(nor.DecodeRgb()) + 20, "明るさ +50 で明るくなる");
        }

        Console.WriteLine("--- 端の処理");
        {
            var bmp = MakeIllustration(400, 300);
            // 画像からはみ出した切り抜き -> はみ出し部分は黒
            var img = MsxConvert.Convert(bmp, new RectangleF(-200, 0, 400, 300), new ConvertOptions { Mode = MsxMode.Screen8, Dither = DitherMode.None });
            Check(img.Data[100 * 256 + 10] == 0 && img.Data[100 * 256 + 250] != 0, "はみ出した左半分は黒");
            // 1 色だけの画像でもパレットが 16 色そろう
            var flat = new Bitmap(64, 64);
            using (var g = Graphics.FromImage(flat)) g.Clear(Color.FromArgb(200, 40, 40));
            var p = MsxConvert.Convert(flat, new RectangleF(0, 0, 64, 53), new ConvertOptions { Mode = MsxMode.Screen5 });
            Check(new HashSet<int>(p.Palette).Count == 16, "単色画像でもパレット 16 色");
            var y = MsxConvert.Convert(flat, new RectangleF(0, 0, 64, 53), new ConvertOptions { Mode = MsxMode.Screen10 });
            // 周辺色は黒に近い色 (純粋な青があっても青にしない)
            var bp = new int[16]; for (int i = 0; i < 16; i++) bp[i] = 0x777;
            bp[3] = 0x007; bp[9] = 0x111;
            Check(MsxConvert.Darkest(bp) == 9, "周辺色は黒に近い色 (青 007 より 111)");
            var s5 = MsxConvert.Convert(MakeIllustration(800, 600), new RectangleF(0, 0, 800, 580), new ConvertOptions { Mode = MsxMode.Screen5 });
            int bc = MsxImage.PaletteRgb(s5.Palette[s5.Backdrop]);
            Check(((bc >> 16) & 255) + ((bc >> 8) & 255) + (bc & 255) < 200, "合成画像の SCREEN 5 の周辺色が暗い (" + bc.ToString("X6") + ")");
            var s10 = MsxConvert.Convert(MakeIllustration(800, 600), new RectangleF(0, 0, 800, 580), new ConvertOptions { Mode = MsxMode.Screen10 });
            Check(s10.Palette[s10.Backdrop] == 0 && new HashSet<int>(s10.Palette).Count == 16, "SCREEN 10 の周辺色はパレットの黒 (000)");
            Check(y.Palette[y.Backdrop] == 0, "単色画像の SCREEN 10 でも周辺色は黒");
            Check(Psnr(MsxConvert.Sample(flat, new RectangleF(0, 0, 64, 53), 256, 212, ScaleMode.Smooth), y.DecodeRgb()) > 30, "単色画像 SCREEN 10");
        }

        Console.WriteLine("--- 情報帯 (画面の下 14 ライン)");
        {
            Check(Math.Abs(MsxConvert.CropAspect(true, true) - 256 * 8.0 / 7 / 198) < 1e-9, "情報帯ありの切り抜き枠の比率 " + MsxConvert.CropAspect(true, true).ToString("0.000"));
            var bmp = MakeIllustration(800, 600);
            double asp = MsxConvert.CropAspect(true, true);
            var crop = new RectangleF(0, (float)(600 - 800 / asp) / 2, 800, (float)(800 / asp));
            var sheet = new List<Bitmap>(); var labels = new List<string>();
            foreach (var m in modes)
            {
                var o = new ConvertOptions { Mode = m, InfoBand = true, Dither = DitherMode.None };
                var img = MsxConvert.Convert(bmp, crop, o);
                var lv = MsxConvert.BandPixels(o);
                var rgb = img.DecodeRgb();
                int w = MsxImage.Width(m), top = MsxImage.Lines - MsxConvert.BandLines, bad = 0, nw = 0, ng = 0;
                for (int yy = 0; yy < MsxConvert.BandLines; yy++)
                    for (int x = 0; x < w; x++)
                    {
                        int l = lv[yy * 256 + (m == MsxMode.Screen7 ? x / 2 : x)];
                        int c = rgb[(top + yy) * w + x], r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
                        bool ok = l == 0 ? r < 40 && g < 40 && b < 40
                                : l == 1 ? r > 150 && r < 225 && g > 150 && g < 225 && b > 150 && b < 225 && Math.Abs(r - b) < 30
                                : r > 235 && g > 235 && b > 235;
                        if (!ok) bad++;
                        if (l == 2) nw++; else if (l == 1) ng++;
                    }
                // 絵の部分は 198 ラインに縮めたもの
                float[] refPx = MsxConvert.Sample(bmp, crop, w, top, ScaleMode.Smooth);
                var pic = new int[w * top]; Array.Copy(rgb, pic, pic.Length);
                double psnr = Psnr(refPx, pic);
                Check(bad == 0 && nw > 100 && ng > 100 && psnr >= minPsnr[m] - 2,
                    string.Format("{0,-14} 帯の色 (違う {1}, 白 {2}, 灰 {3})  絵の PSNR {4:0.0} dB  周辺色 {5}", MsxImage.ModeName(m), bad, nw, ng, psnr, img.Backdrop));
                if (MsxImage.UsesPalette(m))
                    Check(new HashSet<int>(img.Palette).Count == 16 && Array.IndexOf(img.Palette, 0) >= 0 && Array.IndexOf(img.Palette, 0x777) >= 0
                          && img.Palette[img.Backdrop] == 0, MsxImage.ModeName(m) + ": パレットに黒・白、周辺色は黒");
                sheet.Add(Scaled(img.Render(), m)); labels.Add(MsxImage.ModeName(m));
            }
            string file = Path.Combine(outDir, "conv-band.png");
            SaveSheet(sheet, labels, file);
            Console.WriteLine("  wrote " + file);
        }

        if (fail > 0) { Console.WriteLine(fail + " 件失敗"); return 1; }
        Console.WriteLine("all passed");
        return 0;
    }

    static double Psnr(float[] refPx, int[] rgb)
    {
        double se = 0;
        for (int i = 0; i < rgb.Length; i++)
        {
            double dr = refPx[i * 3] - ((rgb[i] >> 16) & 255), dg = refPx[i * 3 + 1] - ((rgb[i] >> 8) & 255), db = refPx[i * 3 + 2] - (rgb[i] & 255);
            se += dr * dr + dg * dg + db * db;
        }
        double mse = se / (rgb.Length * 3);
        return mse <= 0 ? 99 : 10 * Math.Log10(255.0 * 255 / mse);
    }

    static double MeanLuma(int[] rgb)
    {
        double s = 0;
        foreach (int c in rgb) s += ((c >> 16) & 255) * 0.3 + ((c >> 8) & 255) * 0.59 + (c & 255) * 0.11;
        return s / rgb.Length;
    }

    // 実機の縦横比で 2 倍に (横 256 -> 585, 縦 212 -> 424)
    static Bitmap Scaled(Bitmap b, MsxMode m)
    {
        var o = new Bitmap(585, 424);
        using (var g = Graphics.FromImage(o))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(b, new Rectangle(0, 0, 585, 424));
        }
        return o;
    }

    static Bitmap FromFloat(float[] px, int w, int h)
    {
        var b = new Bitmap(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                b.SetPixel(x, y, Color.FromArgb((int)px[i], (int)px[i + 1], (int)px[i + 2]));
            }
        return b;
    }

    static void SaveSheet(List<Bitmap> imgs, List<string> labels, string file)
    {
        int cols = 3, cw = 585, chh = 424 + 24;
        int rows = (imgs.Count + cols - 1) / cols;
        using (var sheet = new Bitmap(cols * cw, rows * chh))
        using (var g = Graphics.FromImage(sheet))
        using (var f = new Font("Meiryo", 11))
        {
            g.Clear(Color.FromArgb(40, 40, 40));
            for (int i = 0; i < imgs.Count; i++)
            {
                int x = i % cols * cw, y = i / cols * chh;
                g.DrawString(labels[i], f, Brushes.White, x + 4, y + 2);
                g.DrawImage(imgs[i], x, y + 24);
            }
            sheet.Save(file, ImageFormat.Png);
        }
    }

    // イラスト風の合成画像: 空のグラデーション、夕日、山、線画のキャラクター風の図形、肌色、色見本
    public static Bitmap MakeIllustration(int w, int h)
    {
        var b = new Bitmap(w, h);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var sky = new LinearGradientBrush(new Point(0, 0), new Point(0, h), Color.FromArgb(30, 40, 120), Color.FromArgb(255, 170, 120)))
                g.FillRectangle(sky, 0, 0, w, h);
            using (var sun = new SolidBrush(Color.FromArgb(255, 230, 120))) g.FillEllipse(sun, w * 0.65f, h * 0.35f, w * 0.18f, w * 0.18f);
            var mount = new[] { new PointF(0, h * 0.75f), new PointF(w * 0.25f, h * 0.45f), new PointF(w * 0.45f, h * 0.7f), new PointF(w * 0.7f, h * 0.5f), new PointF(w, h * 0.72f), new PointF(w, h), new PointF(0, h) };
            using (var mb = new LinearGradientBrush(new Point(0, (int)(h * 0.45)), new Point(0, h), Color.FromArgb(60, 90, 70), Color.FromArgb(20, 30, 25)))
                g.FillPolygon(mb, mount);
            // キャラクター風: 顔 (肌色) と髪、目、輪郭線
            float cx = w * 0.3f, cy = h * 0.42f, r = h * 0.18f;
            using (var skin = new SolidBrush(Color.FromArgb(255, 214, 186))) g.FillEllipse(skin, cx - r, cy - r, r * 2, r * 2.2f);
            using (var hair = new LinearGradientBrush(new PointF(cx, cy - r * 1.3f), new PointF(cx, cy), Color.FromArgb(240, 120, 180), Color.FromArgb(150, 40, 110)))
                g.FillPie(hair, cx - r * 1.15f, cy - r * 1.3f, r * 2.3f, r * 2f, 180, 180);
            using (var eye = new SolidBrush(Color.FromArgb(40, 120, 220)))
            {
                g.FillEllipse(eye, cx - r * 0.55f, cy + r * 0.1f, r * 0.3f, r * 0.42f);
                g.FillEllipse(eye, cx + r * 0.25f, cy + r * 0.1f, r * 0.3f, r * 0.42f);
            }
            using (var pen = new Pen(Color.FromArgb(40, 20, 30), Math.Max(2, h / 200f)))
            {
                g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2.2f);
                g.DrawArc(pen, cx - r * 0.3f, cy + r * 0.7f, r * 0.6f, r * 0.4f, 20, 140);
            }
            // 色見本 (彩度の高い色)
            Color[] cs = { Color.Red, Color.Orange, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.White };
            for (int i = 0; i < cs.Length; i++)
                using (var br = new SolidBrush(cs[i])) g.FillRectangle(br, w * 0.08f + i * w * 0.105f, h * 0.84f, w * 0.09f, h * 0.08f);
        }
        return b;
    }
}
