// MSX 側 (AIRFRAME.BIN) を Z80 エミュレータで動かして確かめる。
//  usage: Emu.exe <AIRFRAME.BIN> <出力フォルダ>
//  VDP (VRAM 128KB・レジスタ・パレット・S#1 の ID) と BDOS (FCB でのファイル読み書き) をまねて、
//  依頼ファイル -> 画像の読み込み -> ページ切り替え までを実行し、VDP の状態から描いた画面が
//  変換エンジンの結果 (MsxImage.DecodeRgb) と 1 ドットも違わないことを確認する。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

public static class Emu
{
    static Z80 cpu;
    static byte[] vram;
    static byte[] vreg;
    static int vaddr, latch, palIdx, palByte, vdpId;
    static int[] pal;
    static int kbRow;
    static bool escDown;
    static Dictionary<string, byte[]> files;
    static int dta;
    static StringBuilder console;
    static bool unapi;      // ESERAMair の TCP/IP UNAPI (FW v1.4 から) があるか。IP は 192.168.1.9
    static int beeps, initxt, afiOpens;
    static bool exited;
    const ushort Sentinel = 0xFFFE;
    static int fail;

    static void Check(bool ok, string msg)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + msg);
        if (!ok) fail++;
    }

    static byte[] bin;

    static void Boot(int id)
    {
        cpu = new Z80();
        vram = new byte[0x20000];
        vreg = new byte[64];
        pal = new int[16];
        for (int i = 0; i < 16; i++) pal[i] = 0x111 * (i & 7);
        latch = -1; vaddr = 0; vdpId = id; kbRow = 0; escDown = false;
        dta = 0x80; console = new StringBuilder(); beeps = 0; initxt = 0; afiOpens = 0; exited = false;
        int start = bin[1] | bin[2] << 8;
        Array.Copy(bin, 7, cpu.Mem, start, bin.Length - 7);
        cpu.Mem[0x002D] = (byte)(id == 0 ? 1 : 2);   // MSXVER
        cpu.Mem[0xFB20] = (byte)(unapi ? 1 : 0);     // HOKVLD (EXTBIO がある)
        cpu.Mem[0xFAFC] = 0x04;                      // MODE: VRAM 128KB
        cpu.Mem[0xFFE7] = 0x08;                      // RG8SAV
        cpu.Mem[0xFFE8] = 0x00;                      // RG9SAV (NTSC)
        cpu.Mem[0xF323] = 0x00; cpu.Mem[0xF324] = 0xF1;
        vreg[0] = 0x00; vreg[1] = 0x70; vreg[8] = 0x08;   // SCREEN 0 (BASIC)
        cpu.In = InPort;
        cpu.Out = OutPort;
        cpu.Trap = Bios;
        cpu.SP = 0xF000;
        cpu.Push(Sentinel);
        cpu.PC = (ushort)start;
        cpu.IFF = true;
    }

    // frames 回の割り込み (halt) まで動かす
    static void Run(int frames)
    {
        long guard = 0;
        while (frames > 0 && !exited)
        {
            if (cpu.PC == Sentinel) { exited = true; break; }
            cpu.Step();
            if (cpu.Halted)
            {
                cpu.Halted = false;
                int j = cpu.Mem[0xFC9E] | cpu.Mem[0xFC9F] << 8;
                j++;
                cpu.Mem[0xFC9E] = (byte)j; cpu.Mem[0xFC9F] = (byte)(j >> 8);
                frames--;
            }
            if (++guard > 400000000) throw new Exception("止まらない (PC=" + cpu.PC.ToString("X4") + ")");
        }
    }

    static bool Bios(ushort pc)
    {
        if (pc >= 0x0200 && pc != 0xF37D && pc != 0xFFCA) return false;
        switch (pc)
        {
            case 0xF37D: Bdos(); break;
            case 0x00A2: console.Append((char)cpu.A); break;
            case 0x0156: break;                              // KILBUF
            case 0x00C0: beeps++; break;                     // BEEP
            case 0x006C: initxt++; vreg[0] = 0; vreg[1] = 0x70; vreg[2] = 0; break;   // INITXT
            case 0xFFCA:                                     // EXTBIO: UNAPI "TCP/IP" を探す
                if (cpu.DE != 0x2222 || Encoding.ASCII.GetString(cpu.Mem, 0xF847, 7) != "TCP/IP\0") throw new Exception("想定外の EXTBIO");
                if (cpu.A == 0) cpu.B = (byte)(unapi ? 1 : 0);
                else if (cpu.A == 1) { cpu.A = 1; cpu.B = 0xFF; cpu.HL = 0x4100; }
                break;
            case 0x001C:                                     // CALSLT: TCPIP_GET_IPINFO (自分の IP)
                if (cpu.IX != 0x4100 || cpu.IY >> 8 != 1 || cpu.A != 2 || cpu.B != 1) throw new Exception("想定外の CALSLT");
                cpu.A = 0; cpu.HL = 0xA8C0; cpu.DE = 0x0901;     // 192.168.1.9 (L.H.E.D)
                break;
            default: throw new Exception("想定外の BIOS 呼び出し " + pc.ToString("X4"));
        }
        cpu.PC = cpu.Pop();
        return true;
    }

    static byte InPort(byte p)
    {
        switch (p)
        {
            case 0x99:
                latch = -1;
                if (vreg[15] == 1) return (byte)(vdpId << 1);
                return 0x9F;
            case 0xA9:
                if (kbRow == 7 && escDown) return 0xFB;
                return 0xFF;
            case 0xAA: return (byte)kbRow;
        }
        return 0xFF;
    }

    static void OutPort(byte p, byte v)
    {
        switch (p)
        {
            case 0x98:
                {
                    int ph = Inter() ? (vaddr >> 1) | (vaddr & 1) << 16 : vaddr;   // G6/G7 は 2 バンクに割り振られる
                    if (Displayed(ph)) dispWrites++;
                    vram[ph] = v; vaddr = (vaddr + 1) & 0x1FFFF; latch = -1; break;
                }
            case 0x99:
                if (latch < 0) { latch = v; break; }
                if ((v & 0x80) != 0)
                {
                    int r = v & 0x3F; vreg[r] = (byte)latch;
                    if (r == 16) { palIdx = latch & 15; palByte = 0; }
                }
                else vaddr = (vreg[14] & 7) << 14 | (v & 0x3F) << 8 | latch;
                latch = -1;
                break;
            case 0x9A:
                if (palByte == 0) { pal[palIdx] = (pal[palIdx] & 0x070) | ((v >> 4) & 7) << 8 | (v & 7); palByte = 1; }
                else { pal[palIdx] = (pal[palIdx] & 0x707) | (v & 7) << 4; palByte = 0; palIdx = (palIdx + 1) & 15; }
                break;
            case 0xAA: kbRow = v & 15; break;
        }
    }

    // ---- BDOS (FCB) ----
    static string FcbName(int fcb)
    {
        string n = Encoding.ASCII.GetString(cpu.Mem, fcb + 1, 8).Trim();
        string e = Encoding.ASCII.GetString(cpu.Mem, fcb + 9, 3).Trim();
        return e.Length > 0 ? n + "." + e : n;
    }

    static void Bdos()
    {
        int fcb = cpu.DE;
        if ((cpu.C == 0x0F || cpu.C == 0x16) && FcbName(fcb).StartsWith("AIRDESK.") && cpu.Mem[fcb] != 1)
            throw new Exception("AIRDESK.* は A: (ドライブ 1) で開く: " + FcbName(fcb) + " drive=" + cpu.Mem[fcb]);
        switch (cpu.C)
        {
            case 0x0F:
                {
                    byte[] f;
                    if (!files.TryGetValue(FcbName(fcb), out f)) { cpu.A = 0xFF; break; }
                    if (FcbName(fcb).EndsWith(".AFI")) afiOpens++;
                    SetSize(fcb, f.Length);
                    cpu.A = 0;
                    break;
                }
            case 0x10: cpu.A = 0; break;
            case 0x16: files[FcbName(fcb)] = new byte[0]; SetSize(fcb, 0); cpu.A = 0; break;
            case 0x1A: dta = cpu.DE; break;
            case 0x6F: cpu.B = 2; cpu.A = 0; break;             // _DOSVER: DOS2 (Nextor) として、_FLUSH も通る
            case 0x5F: cpu.A = 0; break;                       // _FLUSH
            case 0x27:
                {
                    byte[] f = files[FcbName(fcb)];
                    int rs = cpu.Mem[fcb + 0x0E] | cpu.Mem[fcb + 0x0F] << 8;
                    int rr = cpu.Mem[fcb + 0x21] | cpu.Mem[fcb + 0x22] << 8 | cpu.Mem[fcb + 0x23] << 16;
                    int want = cpu.HL * rs, pos = rr * rs;
                    int n = Math.Max(0, Math.Min(want, f.Length - pos));
                    if (dta + n > 0x10000) throw new Exception("DTA があふれる");
                    Array.Copy(f, pos, cpu.Mem, dta, n);
                    int recs = n / rs;
                    rr += recs;
                    cpu.Mem[fcb + 0x21] = (byte)rr; cpu.Mem[fcb + 0x22] = (byte)(rr >> 8); cpu.Mem[fcb + 0x23] = (byte)(rr >> 16);
                    cpu.HL = (ushort)recs;
                    cpu.A = (byte)(n == want ? 0 : 1);
                    break;
                }
            case 0x26:
                {
                    string name = FcbName(fcb);
                    byte[] f = files[name];
                    int rs = cpu.Mem[fcb + 0x0E] | cpu.Mem[fcb + 0x0F] << 8;
                    int rr = cpu.Mem[fcb + 0x21] | cpu.Mem[fcb + 0x22] << 8 | cpu.Mem[fcb + 0x23] << 16;
                    int n = cpu.HL * rs, pos = rr * rs;
                    if (pos + n > f.Length) Array.Resize(ref f, pos + n);
                    Array.Copy(cpu.Mem, dta, f, pos, n);
                    files[name] = f;
                    rr += cpu.HL;
                    cpu.Mem[fcb + 0x21] = (byte)rr; cpu.Mem[fcb + 0x22] = (byte)(rr >> 8); cpu.Mem[fcb + 0x23] = (byte)(rr >> 16);
                    cpu.A = 0;
                    break;
                }
            default: throw new Exception("想定外の BDOS " + cpu.C.ToString("X2"));
        }
    }

    static void SetSize(int fcb, int len)
    {
        cpu.Mem[fcb + 0x10] = (byte)len; cpu.Mem[fcb + 0x11] = (byte)(len >> 8);
        cpu.Mem[fcb + 0x12] = (byte)(len >> 16); cpu.Mem[fcb + 0x13] = (byte)(len >> 24);
    }

    // ---- VDP の状態から画面を描く (変換エンジンとは別の実装) ----
    static int Lv(int v) { return (int)Math.Round(v * 255 / 7.0); }
    static int PalRgb(int p) { return Lv((p >> 8) & 7) << 16 | Lv((p >> 4) & 7) << 8 | Lv(p & 7); }

    static int dispWrites;      // 表示中の画面への書き込み (あってはいけない)
    static int Mode() { return (vreg[0] >> 1) & 7; }
    static bool Inter() { int m = Mode(); return m == 5 || m == 7; }
    // 物理アドレス ph が、いま表示されている所か
    static bool Displayed(int ph)
    {
        if ((vreg[1] & 0x40) == 0) return false;
        int m = Mode();
        if (m == 3) { int p = ((vreg[2] >> 5) & 3) * 0x8000; return ph >= p && ph < p + 0x6A00; }
        if (m == 5 || m == 7) { int p = ((vreg[2] >> 5) & 1) * 0x8000, o = ph & 0xFFFF; return o >= p && o < p + 0x6A00; }
        return ph < 0x1000;     // テキスト画面
    }

    static int[] Screen(out int width)
    {
        int m = (vreg[0] >> 1) & 7;
        bool g4 = m == 3, g6 = m == 5, g7 = m == 7;
        if (!g4 && !g6 && !g7) throw new Exception("グラフィックモードではない (R#0=" + vreg[0].ToString("X2") + ")");
        int lines = (vreg[9] & 0x80) != 0 ? 212 : 192;
        bool yjk = g7 && (vreg[25] & 0x08) != 0, yae = yjk && (vreg[25] & 0x10) != 0;
        int basePage = g4 ? ((vreg[2] >> 5) & 3) * 0x8000 : ((vreg[2] >> 5) & 1) * 0x10000;
        Func<int, byte> V = a => g4 ? vram[a] : vram[(a >> 1) | (a & 1) << 16];
        width = g6 ? 512 : 256;
        var o = new int[width * lines];
        for (int y = 0; y < lines; y++)
        {
            int row = basePage + y * (g4 ? 128 : 256);
            for (int x = 0; x < width; x++)
            {
                int c;
                if (g4 || g6)
                {
                    int b = V(row + (x >> 1));
                    c = PalRgb(pal[(x & 1) == 0 ? b >> 4 : b & 15]);
                }
                else if (!yjk)
                {
                    int b = V(row + x);
                    int blue = new[] { 0, 2, 5, 7 }[b & 3];
                    c = Lv((b >> 2) & 7) << 16 | Lv(b >> 5) << 8 | Lv(blue);
                }
                else
                {
                    int bx = x & ~3;
                    int k = (V(row + bx) & 7) | (V(row + bx + 1) & 7) << 3;
                    int j = (V(row + bx + 2) & 7) | (V(row + bx + 3) & 7) << 3;
                    if (k >= 32) k -= 64;
                    if (j >= 32) j -= 64;
                    int b = V(row + x);
                    if (yae && (b & 8) != 0) c = PalRgb(pal[b >> 4]);
                    else c = MsxImage.YjkRgb(yae ? (b >> 4) << 1 : b >> 3, j, k);
                }
                o[y * width + x] = c;
            }
        }
        return o;
    }

    static void SavePng(int[] px, int w, string file)
    {
        int h = px.Length / w;
        using (var b = new Bitmap(w, h))
        {
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) b.SetPixel(x, y, Color.FromArgb(unchecked((int)0xFF000000) | px[y * w + x]));
            using (var o = new Bitmap(585, 424))
            using (var g = Graphics.FromImage(o))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(b, new Rectangle(0, 0, 585, 424));
                o.Save(file, ImageFormat.Png);
            }
        }
    }

    static string Req(int seq, string name) { return "AIRFRAME " + seq + " SHOW " + name + "\r\n"; }
    static void Put(string name, byte[] d) { files[name] = d; }
    static void PutText(string name, string s) { files[name] = Encoding.ASCII.GetBytes(s); }

    // 表示中の画面が img と一致するか
    static bool Shows(MsxImage img, string outPng)
    {
        int w;
        var scr = Screen(out w);
        var exp = img.DecodeRgb();
        if (scr.Length != exp.Length) { Console.WriteLine("    大きさが違う " + scr.Length + " / " + exp.Length); return false; }
        int diff = 0;
        for (int i = 0; i < exp.Length; i++) if (scr[i] != exp[i]) diff++;
        if (outPng != null) SavePng(scr, w, outPng);
        if (diff > 0) Console.WriteLine("    違うドット: " + diff);
        return diff == 0;
    }

    public static int Main(string[] args)
    {
        bin = File.ReadAllBytes(args[0]);
        string outDir = args[1];
        var src = ConvTest.MakeIllustration(800, 600);
        var crop = new RectangleF(0, (600 - 800 / 1.38f) / 2, 800, 800 / 1.38f);
        var imgs = new Dictionary<MsxMode, MsxImage>();
        foreach (MsxMode m in new[] { MsxMode.Screen5, MsxMode.Screen7, MsxMode.Screen8, MsxMode.Screen10, MsxMode.Screen12 })
            imgs[m] = MsxConvert.Convert(src, crop, new ConvertOptions { Mode = m, InfoBand = true });     // 情報帯つき

        Console.WriteLine("--- 起動 (MSX2+, 依頼なし)");
        files = new Dictionary<string, byte[]>();
        Boot(2);
        Run(300);
        Check(!exited, "待機している");
        Check(console.ToString().Contains("Waiting") && console.ToString().Contains("V9958"), "待機画面: " + console.ToString().Replace("\r\n", " | ").Replace("\f", ""));
        Check(console.ToString().Contains("\r\nESERAMair: eseram.local\r\n"), "TCP/IP UNAPI がなければ ESERAMair の名前を出す");
        unapi = true;
        Boot(2);
        Run(300);
        Check(console.ToString().Contains("V9958 (MSX2+) SCREEN 5/7/8/10/11/12\r\nESERAMair: 192.168.1.9\r\n\r\nWaiting"),
              "待機画面に ESERAMair の IP (TCP/IP UNAPI): " + console.ToString().Replace("\r\n", " | ").Replace("\f", ""));
        unapi = false;
        files = new Dictionary<string, byte[]>();
        Boot(2);
        Run(300);
        Check(files.ContainsKey("AIRFRAME.STS") && Encoding.ASCII.GetString(files["AIRFRAME.STS"]) == "AIRFRAME 1 V9958 128K\r\n", "AIRFRAME.STS = V9958 128K");
        Check(vreg[0] == 0 && vreg[1] == 0x70, "まだテキスト画面のまま");

        Console.WriteLine("--- 表示 (各モード、ページを交互に)");
        int seq = 0;
        var order = new[] { MsxMode.Screen12, MsxMode.Screen5, MsxMode.Screen7, MsxMode.Screen8, MsxMode.Screen10, MsxMode.Screen5 };
        int expectPage = 1;
        foreach (var m in order)
        {
            seq++;
            string name = string.Format("AF{0:D4}.AFI", seq);
            Put(name, imgs[m].ToAfi());
            PutText("AIRFRAME.REQ", Req(seq, name));
            Run(130);
            var img = imgs[m];
            int r2page = (vreg[2] >> 5) & 3;
            bool regs = vreg[0] == new Dictionary<MsxMode, int> { { MsxMode.Screen5, 6 }, { MsxMode.Screen7, 0x0A }, { MsxMode.Screen8, 0x0E }, { MsxMode.Screen10, 0x0E }, { MsxMode.Screen12, 0x0E } }[m]
                && vreg[25] == (m == MsxMode.Screen10 ? 0x18 : m == MsxMode.Screen12 ? 0x08 : 0)
                && vreg[8] == 0x2A && (vreg[9] & 0x80) != 0 && (vreg[1] & 0x40) != 0 && vreg[23] == 0
                && vreg[7] == img.Backdrop && (vreg[2] & 0x1F) == 0x1F;
            Check(regs, MsxImage.ModeName(m) + ": レジスタ R#0=" + vreg[0].ToString("X2") + " R#2=" + vreg[2].ToString("X2") + " R#25=" + vreg[25].ToString("X2") + " R#7=" + vreg[7]);
            Check(r2page == expectPage, MsxImage.ModeName(m) + ": 表示ページ " + r2page + " (期待 " + expectPage + ")");
            bool palOk = true;
            if (MsxImage.UsesPalette(m)) for (int i = 0; i < 16; i++) palOk &= pal[i] == img.Palette[i];
            Check(palOk, MsxImage.ModeName(m) + ": パレット");
            Check(Shows(img, Path.Combine(outDir, string.Format("emu-{0}-screen{1}.png", seq, (int)m))), MsxImage.ModeName(m) + ": 画面が変換結果と一致");
            expectPage ^= 1;
        }
        Check(beeps == 0, "エラー音なし");
        Check(dispWrites == 0, "表示中の画面には書き込まない (" + dispWrites + ")");

        Console.WriteLine("--- 同じ依頼は読み直さない");
        int opens = afiOpens;
        Run(400);
        Check(afiOpens == opens, "AFI を開いた回数が増えない (" + afiOpens + ")");

        Console.WriteLine("--- 転送途中 (和が合わない) -> 次の確認で読み直す");
        {
            seq++;
            string name = string.Format("AF{0:D4}.AFI", seq);
            var good = imgs[MsxMode.Screen8].ToAfi();
            var bad = (byte[])good.Clone();
            bad[bad.Length - 100] ^= 0x55;
            Put(name, bad);
            PutText("AIRFRAME.REQ", Req(seq, name));
            byte r2 = vreg[2];
            Run(130);
            Check(vreg[2] == r2 && beeps == 0, "壊れたファイルは表示しない (音も鳴らさない)");
            Put(name, good);
            Run(130);
            Check(vreg[2] != r2 && Shows(imgs[MsxMode.Screen8], null), "直ったファイルを表示した");
        }

        Console.WriteLine("--- 壊れたまま -> 5 回で諦めてビープ");
        {
            seq++;
            string name = string.Format("AF{0:D4}.AFI", seq);
            var bad = imgs[MsxMode.Screen5].ToAfi();
            bad[60] ^= 1;
            Put(name, bad);
            PutText("AIRFRAME.REQ", Req(seq, name));
            Run(130 * 6);
            Check(beeps == 1, "ビープ 1 回 (" + beeps + ")");
            int o2 = afiOpens;
            Run(400);
            Check(afiOpens == o2, "諦めた後は読まない");
        }

        Console.WriteLine("--- 形式が違うファイル");
        {
            seq++;
            Put("JUNK.AFI", Encoding.ASCII.GetBytes(new string('x', 200)));
            PutText("AIRFRAME.REQ", Req(seq, "JUNK.AFI"));
            int b0 = beeps, o3 = afiOpens;
            Run(260);
            Check(beeps == b0 + 1 && afiOpens == o3 + 1, "すぐビープ、読み直さない");
            seq++;
            PutText("AIRFRAME.REQ", "HELLO\r\n");
            Run(130);
            Check(beeps == b0 + 2, "書式の違う依頼もビープ");
        }

        Check(dispWrites == 0, "ここまで表示中の画面には書き込まない (" + dispWrites + ")");
        Console.WriteLine("--- ESC で BASIC に戻る");
        escDown = true;
        Run(10);
        Check(exited, "終了した (PC=" + cpu.PC.ToString("X4") + " SP=" + cpu.SP.ToString("X4") + ")");
        Check(initxt == 1 && (vreg[25] & 0x18) == 0 && vreg[8] == 0x08 && vreg[14] == 0, "テキスト画面・YJK 解除・R#8 を戻した");
        bool def = true;
        for (int i = 0; i < 16; i++) def &= pal[i] == MsxConvert.DefaultPalette[i];
        Check(def, "パレットを標準に戻した");
        Check(cpu.SP == 0xF000, "スタックが元どおり");

        Console.WriteLine("--- 起動時に残っている依頼は表示しない (起動後に送られた絵だけ表示)");
        files = new Dictionary<string, byte[]>();
        Put("AF0007.AFI", imgs[MsxMode.Screen12].ToAfi());
        PutText("AIRFRAME.REQ", Req(7, "AF0007.AFI"));
        Boot(2);
        int opensBoot = afiOpens;
        Run(400);
        Check(!exited && vreg[0] == 0 && vreg[1] == 0x70 && afiOpens == opensBoot && beeps == 0, "前回の絵は出さず、テキスト画面で待つ");
        Put("AF0008.AFI", imgs[MsxMode.Screen8].ToAfi());
        PutText("AIRFRAME.REQ", Req(8, "AF0008.AFI"));
        Run(130);
        Check(Shows(imgs[MsxMode.Screen8], null), "起動後に送った絵は表示");

        Console.WriteLine("--- ランチャー (AirDesk) からの依頼 AIRDESK.REQ");
        Func<string> dsts = () => files.ContainsKey("AIRDESK.STS") ? Encoding.ASCII.GetString(files["AIRDESK.STS"]) : null;
        files = new Dictionary<string, byte[]>();
        PutText("AIRDESK.REQ", "AIRDESK 5 QUIT\r\n");
        Boot(2);
        Run(300);
        Check(!exited && dsts() == null, "起動したときに残っていた QUIT では終わらない");
        PutText("AIRDESK.REQ", "AIRDESK 6 RUN AIRDECK\r\n");
        Run(130);
        Check(!exited && dsts() == "AIRDESK 6 BUSY\r\n", "RUN には BUSY: " + dsts());
        PutText("AIRDESK.REQ", "AIRDESK 7 HOLD 4\r\n");
        Run(130);
        Check(!exited && dsts() == "AIRDESK 7 HOLD\r\n", "HOLD: " + dsts());
        PutText("AIRDESK.REQ", "AIRDESK 8 QUIT\r\n");
        Run(130);
        Check(!exited && dsts() == "AIRDESK 7 HOLD\r\n", "HOLD の間は読まない");
        Run(400);
        Check(exited && dsts() == "AIRDESK 8 OK\r\n", "HOLD のあとの QUIT で終わる: " + dsts());
        Check(cpu.SP == 0xF000, "スタックが元どおり");
        files = new Dictionary<string, byte[]>();
        Boot(2);
        Run(10);
        Put("AF0001.AFI", imgs[MsxMode.Screen8].ToAfi());
        PutText("AIRFRAME.REQ", Req(1, "AF0001.AFI"));
        Run(130);
        PutText("AIRDESK.REQ", "AIRDESK 1 QUIT\r\n");
        Run(130);
        Check(exited && dsts() == "AIRDESK 1 OK\r\n" && initxt == 1, "絵を表示中でも、QUIT でテキスト画面に戻って終わる (起動時にファイルがなくても)");

        Console.WriteLine("--- MSX2 (V9938)");
        files = new Dictionary<string, byte[]>();
        Boot(0);
        Run(10);
        Check(Encoding.ASCII.GetString(files["AIRFRAME.STS"]) == "AIRFRAME 1 V9938 128K\r\n", "AIRFRAME.STS = V9938");
        Put("AF0001.AFI", imgs[MsxMode.Screen12].ToAfi());
        PutText("AIRFRAME.REQ", Req(1, "AF0001.AFI"));
        Run(130);
        Check(vreg[0] == 0 && console.ToString().Contains("needs MSX2+") && beeps == 1, "SCREEN 12 は表示せずメッセージ");
        Put("AF0002.AFI", imgs[MsxMode.Screen8].ToAfi());
        PutText("AIRFRAME.REQ", Req(2, "AF0002.AFI"));
        Run(130);
        Check(vreg[25] == 0 && Shows(imgs[MsxMode.Screen8], null), "SCREEN 8 は表示 (R#25 には書かない)");

        Console.WriteLine("--- MSX1 / VRAM 64KB は起動しない");
        files = new Dictionary<string, byte[]>();
        Boot(2); cpu.Mem[0x002D] = 0;
        Run(10);
        Check(exited && console.ToString().Contains("MSX2 or later"), "MSX1");
        Boot(2); cpu.Mem[0xFAFC] = 0x02;
        Run(10);
        Check(exited && console.ToString().Contains("128KB VRAM"), "VRAM 64KB");

        if (fail > 0) { Console.WriteLine(fail + " 件失敗"); return 1; }
        Console.WriteLine("all passed");
        return 0;
    }
}
