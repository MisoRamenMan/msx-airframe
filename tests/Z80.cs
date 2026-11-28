// テスト用の小さな Z80 エミュレータ (公式命令 + IX/IY)。
// MSX 側のコードを PC 上で動かして、画面 (VRAM) や変数を確認するためのもの。
using System;

public class Z80
{
    public byte[] Mem = new byte[65536];
    public byte A, F, B, C, D, E, H, L;
    public byte A2, F2, B2, C2, D2, E2, H2, L2;
    public ushort IX, IY, SP, PC;
    public bool IFF;
    public bool Halted;
    public long Cycles;

    public Func<byte, byte> In = p => 0xFF;
    public Action<byte, byte> Out = (p, v) => { };
    public Func<ushort, bool> Trap = pc => false;   // true を返すとその命令は実行しない (BIOS の代わりなど)
    public Func<int, byte> ReadHook;                 // メモリの読み書きを横取りする (カートのバンク切り替えなど)
    public Action<int, byte> WriteHook;

    const byte FC = 1, FN = 2, FP = 4, FH = 16, FZ = 64, FS = 128;

    public ushort HL { get { return (ushort)(H << 8 | L); } set { H = (byte)(value >> 8); L = (byte)value; } }
    public ushort DE { get { return (ushort)(D << 8 | E); } set { D = (byte)(value >> 8); E = (byte)value; } }
    public ushort BC { get { return (ushort)(B << 8 | C); } set { B = (byte)(value >> 8); C = (byte)value; } }
    public ushort AF { get { return (ushort)(A << 8 | F); } set { A = (byte)(value >> 8); F = (byte)value; } }

    byte Rd(int a) { a &= 0xFFFF; return ReadHook != null ? ReadHook(a) : Mem[a]; }
    void Wr(int a, byte v) { a &= 0xFFFF; if (WriteHook != null) WriteHook(a, v); else Mem[a] = v; }
    ushort Rd16(int a) { return (ushort)(Rd(a) | Rd(a + 1) << 8); }
    void Wr16(int a, ushort v) { Wr(a, (byte)v); Wr(a + 1, (byte)(v >> 8)); }
    byte Fetch() { return Rd(PC++); }
    ushort Fetch16() { ushort v = Rd16(PC); PC += 2; return v; }
    public void Push(ushort v) { SP -= 2; Wr16(SP, v); }
    public ushort Pop() { ushort v = Rd16(SP); SP += 2; return v; }

    static bool Parity(int v) { v &= 0xFF; v ^= v >> 4; v ^= v >> 2; v ^= v >> 1; return (v & 1) == 0; }
    byte SZP(int v) { v &= 0xFF; return (byte)((v & 0x80) | (v == 0 ? FZ : 0) | (Parity(v) ? FP : 0)); }

    // ---- 8bit ALU ----
    void Alu(int op, byte v)
    {
        int r;
        switch (op)
        {
            case 0: case 1: // ADD / ADC
                {
                    int c = (op == 1 && (F & FC) != 0) ? 1 : 0;
                    r = A + v + c;
                    F = (byte)((r & 0x80) | ((r & 0xFF) == 0 ? FZ : 0) | (((A & 15) + (v & 15) + c) > 15 ? FH : 0)
                        | (((A ^ ~v) & (A ^ r) & 0x80) != 0 ? FP : 0) | (r > 255 ? FC : 0));
                    A = (byte)r; break;
                }
            case 2: case 3: case 7: // SUB / SBC / CP
                {
                    int c = (op == 3 && (F & FC) != 0) ? 1 : 0;
                    r = A - v - c;
                    byte f = (byte)((r & 0x80) | ((r & 0xFF) == 0 ? FZ : 0) | (((A & 15) - (v & 15) - c) < 0 ? FH : 0)
                        | (((A ^ v) & (A ^ r) & 0x80) != 0 ? FP : 0) | FN | (r < 0 ? FC : 0));
                    F = f;
                    if (op != 7) A = (byte)r;
                    break;
                }
            case 4: A &= v; F = (byte)(SZP(A) | FH); break;
            case 5: A ^= v; F = SZP(A); break;
            case 6: A |= v; F = SZP(A); break;
        }
    }

    byte Inc8(byte v) { byte r = (byte)(v + 1); F = (byte)((F & FC) | (r & 0x80) | (r == 0 ? FZ : 0) | ((v & 15) == 15 ? FH : 0) | (v == 0x7F ? FP : 0)); return r; }
    byte Dec8(byte v) { byte r = (byte)(v - 1); F = (byte)((F & FC) | (r & 0x80) | (r == 0 ? FZ : 0) | ((v & 15) == 0 ? FH : 0) | (v == 0x80 ? FP : 0) | FN); return r; }

    ushort Add16(ushort a, ushort b)
    {
        int r = a + b;
        F = (byte)((F & (FS | FZ | FP)) | (((a & 0xFFF) + (b & 0xFFF)) > 0xFFF ? FH : 0) | (r > 0xFFFF ? FC : 0));
        return (ushort)r;
    }
    ushort Adc16(ushort a, ushort b)
    {
        int c = F & FC; int r = a + b + c;
        F = (byte)(((r >> 8) & 0x80) | ((r & 0xFFFF) == 0 ? FZ : 0) | (((a & 0xFFF) + (b & 0xFFF) + c) > 0xFFF ? FH : 0)
            | (((a ^ ~b) & (a ^ r) & 0x8000) != 0 ? FP : 0) | (r > 0xFFFF ? FC : 0));
        return (ushort)r;
    }
    ushort Sbc16(ushort a, ushort b)
    {
        int c = F & FC; int r = a - b - c;
        F = (byte)(((r >> 8) & 0x80) | ((r & 0xFFFF) == 0 ? FZ : 0) | (((a & 0xFFF) - (b & 0xFFF) - c) < 0 ? FH : 0)
            | (((a ^ b) & (a ^ r) & 0x8000) != 0 ? FP : 0) | FN | (r < 0 ? FC : 0));
        return (ushort)r;
    }

    // ---- レジスタ選択 (idx: 0=HL 1=IX 2=IY) ----
    int idx; sbyte disp;
    byte GetR(int r)
    {
        switch (r)
        {
            case 0: return B; case 1: return C; case 2: return D; case 3: return E;
            case 4: return idx == 0 ? H : (byte)((idx == 1 ? IX : IY) >> 8);
            case 5: return idx == 0 ? L : (byte)(idx == 1 ? IX : IY);
            case 6: return Rd(AddrHL());
            default: return A;
        }
    }
    void SetR(int r, byte v)
    {
        switch (r)
        {
            case 0: B = v; break; case 1: C = v; break; case 2: D = v; break; case 3: E = v; break;
            case 4: if (idx == 0) H = v; else if (idx == 1) IX = (ushort)(IX & 0xFF | v << 8); else IY = (ushort)(IY & 0xFF | v << 8); break;
            case 5: if (idx == 0) L = v; else if (idx == 1) IX = (ushort)(IX & 0xFF00 | v); else IY = (ushort)(IY & 0xFF00 | v); break;
            case 6: Wr(AddrHL(), v); break;
            default: A = v; break;
        }
    }
    // (HL) / (IX+d) / (IY+d)。d は命令ごとに先に読んでおく
    int AddrHL() { return idx == 0 ? HL : ((idx == 1 ? IX : IY) + disp) & 0xFFFF; }
    ushort GetHLX() { return idx == 0 ? HL : (idx == 1 ? IX : IY); }
    void SetHLX(ushort v) { if (idx == 0) HL = v; else if (idx == 1) IX = v; else IY = v; }
    ushort GetRP(int p) { switch (p) { case 0: return BC; case 1: return DE; case 2: return GetHLX(); default: return SP; } }
    void SetRP(int p, ushort v) { switch (p) { case 0: BC = v; break; case 1: DE = v; break; case 2: SetHLX(v); break; default: SP = v; break; } }
    ushort GetRP2(int p) { switch (p) { case 0: return BC; case 1: return DE; case 2: return GetHLX(); default: return AF; } }
    void SetRP2(int p, ushort v) { switch (p) { case 0: BC = v; break; case 1: DE = v; break; case 2: SetHLX(v); break; default: AF = v; break; } }
    bool Cond(int y)
    {
        switch (y)
        {
            case 0: return (F & FZ) == 0; case 1: return (F & FZ) != 0;
            case 2: return (F & FC) == 0; case 3: return (F & FC) != 0;
            case 4: return (F & FP) == 0; case 5: return (F & FP) != 0;
            case 6: return (F & FS) == 0; default: return (F & FS) != 0;
        }
    }

    public void Step()
    {
        if (Trap(PC)) return;
        Cycles += 4;
        idx = 0;
        byte op = Fetch();
        while (op == 0xDD || op == 0xFD) { idx = op == 0xDD ? 1 : 2; op = Fetch(); }
        if (op == 0xCB) { DoCB(); return; }
        if (op == 0xED) { DoED(); return; }

        int x = op >> 6, y = (op >> 3) & 7, z = op & 7, p = y >> 1, q = y & 1;
        // (IX+d) を使う命令では d を先に読む
        bool usesMem = (x == 1 && (y == 6 || z == 6) && op != 0x76) || (x == 2 && z == 6) || (x == 0 && (z == 4 || z == 5 || z == 6) && y == 6);
        if (idx != 0 && usesMem) disp = (sbyte)Fetch();

        switch (x)
        {
            case 0:
                switch (z)
                {
                    case 0:
                        if (y == 0) { }
                        else if (y == 1) { byte t; t = A; A = A2; A2 = t; t = F; F = F2; F2 = t; }
                        else if (y == 2) { sbyte d = (sbyte)Fetch(); B--; if (B != 0) PC = (ushort)(PC + d); }
                        else if (y == 3) { sbyte d = (sbyte)Fetch(); PC = (ushort)(PC + d); }
                        else { sbyte d = (sbyte)Fetch(); if (Cond(y - 4)) PC = (ushort)(PC + d); }
                        break;
                    case 1:
                        if (q == 0) SetRP(p, Fetch16()); else SetHLX(Add16(GetHLX(), GetRP(p)));
                        break;
                    case 2:
                        switch (y)
                        {
                            case 0: Wr(BC, A); break; case 1: A = Rd(BC); break;
                            case 2: Wr(DE, A); break; case 3: A = Rd(DE); break;
                            case 4: Wr16(Fetch16(), GetHLX()); break; case 5: SetHLX(Rd16(Fetch16())); break;
                            case 6: Wr(Fetch16(), A); break; default: A = Rd(Fetch16()); break;
                        }
                        break;
                    case 3: if (q == 0) SetRP(p, (ushort)(GetRP(p) + 1)); else SetRP(p, (ushort)(GetRP(p) - 1)); break;
                    case 4: SetR(y, Inc8(GetR(y))); break;
                    case 5: SetR(y, Dec8(GetR(y))); break;
                    case 6: { byte n = Fetch(); SetR(y, n); break; }
                    case 7:
                        switch (y)
                        {
                            case 0: { int c = A >> 7; A = (byte)(A << 1 | c); F = (byte)((F & (FS | FZ | FP)) | c); break; }
                            case 1: { int c = A & 1; A = (byte)(A >> 1 | c << 7); F = (byte)((F & (FS | FZ | FP)) | c); break; }
                            case 2: { int c = A >> 7; A = (byte)(A << 1 | (F & FC)); F = (byte)((F & (FS | FZ | FP)) | c); break; }
                            case 3: { int c = A & 1; A = (byte)(A >> 1 | (F & FC) << 7); F = (byte)((F & (FS | FZ | FP)) | c); break; }
                            case 4: Daa(); break;
                            case 5: A = (byte)~A; F |= FH | FN; break;
                            case 6: F = (byte)((F & (FS | FZ | FP)) | FC); break;
                            default: F = (byte)((F & (FS | FZ | FP)) | ((F & FC) != 0 ? FH : 0) | ((F & FC) ^ FC)); break;
                        }
                        break;
                }
                break;
            case 1:
                if (op == 0x76) { Halted = true; break; }
                if (y == 6) { int sv = idx; byte v = (z == 4 || z == 5) ? (z == 4 ? H : L) : GetR(z); if (z == 6) v = GetR(6); idx = sv; SetR(6, v); }
                else if (z == 6) { byte v = GetR(6); int sv = idx; idx = 0; SetR(y, v); idx = sv; }
                else SetR(y, GetR(z));
                break;
            case 2: Alu(y, GetR(z)); break;
            case 3:
                switch (z)
                {
                    case 0: if (Cond(y)) PC = Pop(); break;
                    case 1:
                        if (q == 0) SetRP2(p, Pop());
                        else if (p == 0) PC = Pop();
                        else if (p == 1) { Swap(ref B, ref B2); Swap(ref C, ref C2); Swap(ref D, ref D2); Swap(ref E, ref E2); Swap(ref H, ref H2); Swap(ref L, ref L2); }
                        else if (p == 2) PC = GetHLX();
                        else SP = GetHLX();
                        break;
                    case 2: { ushort a = Fetch16(); if (Cond(y)) PC = a; break; }
                    case 3:
                        switch (y)
                        {
                            case 0: PC = Fetch16(); break;
                            case 2: Out(Fetch(), A); break;
                            case 3: A = In(Fetch()); break;
                            case 4: { ushort t = Rd16(SP); Wr16(SP, GetHLX()); SetHLX(t); break; }
                            case 5: { ushort t = DE; DE = HL; HL = t; break; }
                            case 6: IFF = false; break;
                            case 7: IFF = true; break;
                        }
                        break;
                    case 4: { ushort a = Fetch16(); if (Cond(y)) { Push(PC); PC = a; } break; }
                    case 5:
                        if (q == 0) Push(GetRP2(p));
                        else if (p == 0) { ushort a = Fetch16(); Push(PC); PC = a; }
                        break;
                    case 6: Alu(y, Fetch()); break;
                    case 7: Push(PC); PC = (ushort)(y * 8); break;
                }
                break;
        }
    }

    static void Swap(ref byte a, ref byte b) { byte t = a; a = b; b = t; }

    void Daa()
    {
        int a = A, c = 0, diff = 0;
        if ((F & FH) != 0 || (a & 15) > 9) diff = 6;
        if ((F & FC) != 0 || a > 0x99) { diff |= 0x60; c = 1; }
        bool h = (F & FN) != 0 ? ((F & FH) != 0 && (a & 15) < 6) : (a & 15) > 9;
        a = (F & FN) != 0 ? a - diff : a + diff;
        A = (byte)a;
        F = (byte)(SZP(A) | (F & FN) | (c != 0 ? FC : 0) | (h ? FH : 0));
    }

    void DoCB()
    {
        if (idx != 0) disp = (sbyte)Fetch();
        byte op = Fetch();
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        int r = idx != 0 ? 6 : z;
        byte v = GetR(r);
        switch (x)
        {
            case 0:
                {
                    int c;
                    switch (y)
                    {
                        case 0: c = v >> 7; v = (byte)(v << 1 | c); break;
                        case 1: c = v & 1; v = (byte)(v >> 1 | c << 7); break;
                        case 2: c = v >> 7; v = (byte)(v << 1 | (F & FC)); break;
                        case 3: c = v & 1; v = (byte)(v >> 1 | (F & FC) << 7); break;
                        case 4: c = v >> 7; v = (byte)(v << 1); break;
                        case 5: c = v & 1; v = (byte)((v >> 1) | (v & 0x80)); break;
                        case 6: c = v >> 7; v = (byte)(v << 1 | 1); break;
                        default: c = v & 1; v = (byte)(v >> 1); break;
                    }
                    F = (byte)(SZP(v) | c);
                    SetR(r, v);
                    break;
                }
            case 1: F = (byte)((F & FC) | FH | ((v & (1 << y)) == 0 ? FZ | FP : 0) | (y == 7 && (v & 0x80) != 0 ? FS : 0)); break;
            case 2: SetR(r, (byte)(v & ~(1 << y))); break;
            default: SetR(r, (byte)(v | (1 << y))); break;
        }
    }

    void DoED()
    {
        idx = 0;
        byte op = Fetch();
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7, p = y >> 1, q = y & 1;
        if (x == 1)
        {
            switch (z)
            {
                case 0: { byte v = In(C); if (y != 6) SetR(y, v); F = (byte)((F & FC) | SZP(v)); break; }
                case 1: Out(C, y == 6 ? (byte)0 : GetR(y)); break;
                case 2: HL = q == 0 ? Sbc16(HL, GetRP(p)) : Adc16(HL, GetRP(p)); break;
                case 3: { ushort a = Fetch16(); if (q == 0) Wr16(a, GetRP(p)); else SetRP(p, Rd16(a)); break; }
                case 4: { byte v = A; A = 0; Alu(2, v); break; }
                case 5: PC = Pop(); break;
                case 6: break;
                case 7: break;
            }
            return;
        }
        if (x == 2 && y >= 4 && z <= 3)
        {
            bool inc = (y & 1) == 0, rep = y >= 6;
            do
            {
                switch (z)
                {
                    case 0: Wr(DE, Rd(HL)); DE = (ushort)(DE + (inc ? 1 : -1)); HL = (ushort)(HL + (inc ? 1 : -1)); BC--;
                        F = (byte)((F & (FS | FZ | FC)) | (BC != 0 ? FP : 0)); break;
                    case 1: { byte v = Rd(HL); int r = A - v; HL = (ushort)(HL + (inc ? 1 : -1)); BC--;
                        F = (byte)((F & FC) | (r & 0x80) | ((r & 0xFF) == 0 ? FZ : 0) | FN | (BC != 0 ? FP : 0)); if (rep && (r & 0xFF) == 0) rep = false; break; }
                    case 2: Wr(HL, In(C)); HL = (ushort)(HL + (inc ? 1 : -1)); B--; F = (byte)(FN | (B == 0 ? FZ : 0)); break;
                    case 3: { byte v = Rd(HL); B--; Out(C, v); HL = (ushort)(HL + (inc ? 1 : -1)); F = (byte)(FN | (B == 0 ? FZ : 0)); break; }
                }
                Cycles += 21;
            } while (rep && (z == 0 || z == 1 ? BC != 0 : B != 0));
        }
    }
}
