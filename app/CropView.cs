// 元画像の上に切り抜き枠を出して、MSX の画面比率のまま位置・大きさを決める部品
//  - 枠の中をドラッグ: 移動        - 四隅をドラッグ: 大きさ (反対の角を固定)
//  - ホイール: 拡大・縮小 (マウスの位置を中心に)   - ダブルクリック: 画像いっぱい
//  - 矢印キー: 1 ドット移動 (Shift で 10 ドット)
// 枠は画像からはみ出してもよい (はみ出した所は黒になる)。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

public class CropView : Control
{
    Image image;
    RectangleF crop;                // 元画像の座標
    double aspect = 1.38;           // 幅 / 高さ
    // 表示の変換 (元画像の座標 -> 画面): screen = origin + p * scale
    float scale = 1; PointF origin;
    bool viewLocked;                // ドラッグ中は表示の倍率を変えない

    enum Drag { None, Move, TL, TR, BL, BR }
    Drag drag = Drag.None;
    PointF dragStart; RectangleF cropStart;
    const int HandleSize = 9;

    public event EventHandler CropChanged;

    public CropView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
               | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.FromArgb(32, 32, 36);
        TabStop = true;
    }

    public Image Image
    {
        get { return image; }
        set { image = value; UpdateView(); Invalidate(); }
    }

    public RectangleF Crop
    {
        get { return crop; }
        set { crop = value; UpdateView(); Invalidate(); }
    }

    public double Aspect
    {
        get { return aspect; }
        set
        {
            if (Math.Abs(aspect - value) < 1e-9) return;
            aspect = value;
            if (image != null && crop.Width > 0)
            {
                // 中心と面積をおおよそ保って比率だけ変える
                var c = Center(crop);
                double area = crop.Width * crop.Height;
                float h = (float)Math.Sqrt(area / aspect), w = (float)(h * aspect);
                crop = new RectangleF(c.X - w / 2, c.Y - h / 2, w, h);
                UpdateView();
                Changed();
            }
            Invalidate();
        }
    }

    // 比率を変える。幅と中心はそのままで高さだけ合わせる (情報帯の切り替え用。横にはみ出さない)
    public void SetAspectKeepWidth(double value)
    {
        if (Math.Abs(aspect - value) < 1e-9) return;
        aspect = value;
        if (image != null && crop.Width > 0)
        {
            var c = Center(crop);
            float w = crop.Width, h = (float)(w / aspect);
            crop = new RectangleF(c.X - w / 2, c.Y - h / 2, w, h);
            UpdateView();
            Changed();
        }
        Invalidate();
    }

    // 画像からはみ出さない一番大きい枠 (中央)
    public static RectangleF FillRect(Size img, double aspect)
    {
        float w = img.Width, h = (float)(img.Width / aspect);
        if (h > img.Height) { h = img.Height; w = (float)(h * aspect); }
        return new RectangleF((img.Width - w) / 2, (img.Height - h) / 2, w, h);
    }

    // 画像全体が入る一番小さい枠 (余白は黒)
    public static RectangleF FitRect(Size img, double aspect)
    {
        float w = img.Width, h = (float)(img.Width / aspect);
        if (h < img.Height) { h = img.Height; w = (float)(h * aspect); }
        return new RectangleF((img.Width - w) / 2, (img.Height - h) / 2, w, h);
    }

    public void ResetFill() { if (image == null) return; crop = FillRect(image.Size, aspect); UpdateView(); Changed(); Invalidate(); }
    public void ResetFit() { if (image == null) return; crop = FitRect(image.Size, aspect); UpdateView(); Changed(); Invalidate(); }
    public void CenterCrop()
    {
        if (image == null) return;
        crop.X = (image.Width - crop.Width) / 2; crop.Y = (image.Height - crop.Height) / 2;
        UpdateView(); Changed(); Invalidate();
    }

    void Changed() { if (CropChanged != null) CropChanged(this, EventArgs.Empty); }
    static PointF Center(RectangleF r) { return new PointF(r.X + r.Width / 2, r.Y + r.Height / 2); }

    // 画像と枠の両方が収まるように表示の倍率を決める
    void UpdateView()
    {
        if (viewLocked || image == null) return;
        var all = RectangleF.Union(new RectangleF(0, 0, image.Width, image.Height), crop);
        float m = 16;
        float sw = (ClientSize.Width - m * 2) / all.Width, sh = (ClientSize.Height - m * 2) / all.Height;
        scale = Math.Max(0.0001f, Math.Min(sw, sh));
        origin = new PointF(ClientSize.Width / 2f - (all.X + all.Width / 2) * scale,
                            ClientSize.Height / 2f - (all.Y + all.Height / 2) * scale);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateView(); }

    RectangleF ToScreen(RectangleF r) { return new RectangleF(origin.X + r.X * scale, origin.Y + r.Y * scale, r.Width * scale, r.Height * scale); }
    PointF ToImage(Point p) { return new PointF((p.X - origin.X) / scale, (p.Y - origin.Y) / scale); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (image == null)
        {
            using (var f = new Font("Yu Gothic UI", 12f))
            using (var b = new SolidBrush(Color.FromArgb(160, 160, 170)))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("ここにイラストをドラッグ＆ドロップ\n(または「開く…」/ Ctrl+V で貼り付け)", f, b, ClientRectangle, sf);
            }
            return;
        }
        var ir = ToScreen(new RectangleF(0, 0, image.Width, image.Height));
        var cr = ToScreen(crop);
        // 枠の中のはみ出し部分は黒 (MSX に送られる色)
        g.FillRectangle(Brushes.Black, cr);
        g.InterpolationMode = scale < 1 ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(image, ir);
        // 枠の外を暗く
        using (var dim = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
        using (var rgn = new Region(ClientRectangle))
        {
            rgn.Exclude(cr);
            g.FillRegion(dim, rgn);
        }
        // 3 分割の線と枠
        using (var thin = new Pen(Color.FromArgb(90, 255, 255, 255)))
        {
            for (int i = 1; i < 3; i++)
            {
                g.DrawLine(thin, cr.X + cr.Width * i / 3, cr.Y, cr.X + cr.Width * i / 3, cr.Bottom);
                g.DrawLine(thin, cr.X, cr.Y + cr.Height * i / 3, cr.Right, cr.Y + cr.Height * i / 3);
            }
        }
        using (var pen = new Pen(Color.FromArgb(255, 80, 200, 255), 2))
            g.DrawRectangle(pen, cr.X, cr.Y, cr.Width, cr.Height);
        foreach (var p in Corners(cr))
        {
            g.FillRectangle(Brushes.White, p.X - HandleSize / 2f, p.Y - HandleSize / 2f, HandleSize, HandleSize);
            g.DrawRectangle(Pens.Black, p.X - HandleSize / 2f, p.Y - HandleSize / 2f, HandleSize, HandleSize);
        }
        // 大きさの表示
        string info = string.Format("{0:0} x {1:0} → MSX", crop.Width, crop.Height);
        using (var f = new Font("Yu Gothic UI", 9f))
        {
            var sz = g.MeasureString(info, f);
            float x = cr.X + 4, y = cr.Y + 4;
            using (var bg = new SolidBrush(Color.FromArgb(160, 0, 0, 0))) g.FillRectangle(bg, x - 2, y - 1, sz.Width + 4, sz.Height + 2);
            g.DrawString(info, f, Brushes.White, x, y);
        }
    }

    static PointF[] Corners(RectangleF r)
    {
        return new[] { new PointF(r.Left, r.Top), new PointF(r.Right, r.Top), new PointF(r.Left, r.Bottom), new PointF(r.Right, r.Bottom) };
    }

    Drag HitTest(Point p)
    {
        if (image == null) return Drag.None;
        var cr = ToScreen(crop);
        var cs = Corners(cr);
        Drag[] kinds = { Drag.TL, Drag.TR, Drag.BL, Drag.BR };
        for (int i = 0; i < 4; i++)
            if (Math.Abs(p.X - cs[i].X) <= HandleSize && Math.Abs(p.Y - cs[i].Y) <= HandleSize) return kinds[i];
        if (cr.Contains(p)) return Drag.Move;
        return Drag.None;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        drag = HitTest(e.Location);
        if (drag == Drag.None && image != null)
        {
            // 枠の外をクリック: そこへ枠を移す
            var p = ToImage(e.Location);
            crop.X = p.X - crop.Width / 2; crop.Y = p.Y - crop.Height / 2;
            drag = Drag.Move;
            Changed(); Invalidate();
        }
        dragStart = ToImage(e.Location);
        cropStart = crop;
        viewLocked = true;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag == Drag.None)
        {
            var h = HitTest(e.Location);
            Cursor = h == Drag.Move ? Cursors.SizeAll : (h == Drag.TL || h == Drag.BR) ? Cursors.SizeNWSE
                   : (h == Drag.TR || h == Drag.BL) ? Cursors.SizeNESW : Cursors.Default;
            return;
        }
        var p = ToImage(e.Location);
        float dx = p.X - dragStart.X, dy = p.Y - dragStart.Y;
        if (drag == Drag.Move)
        {
            crop = new RectangleF(cropStart.X + dx, cropStart.Y + dy, cropStart.Width, cropStart.Height);
        }
        else
        {
            // 反対の角を固定して、マウスに近い方の辺に合わせる (比率は固定)
            PointF anchor = new PointF(drag == Drag.TL || drag == Drag.BL ? cropStart.Right : cropStart.Left,
                                       drag == Drag.TL || drag == Drag.TR ? cropStart.Bottom : cropStart.Top);
            float w = Math.Abs(p.X - anchor.X), hh = Math.Abs(p.Y - anchor.Y);
            w = (float)Math.Max(w, hh * aspect);
            float minW = 16;
            if (w < minW) w = minW;
            float h2 = (float)(w / aspect);
            float x = (drag == Drag.TL || drag == Drag.BL) ? anchor.X - w : anchor.X;
            float y = (drag == Drag.TL || drag == Drag.TR) ? anchor.Y - h2 : anchor.Y;
            crop = new RectangleF(x, y, w, h2);
        }
        Changed();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (drag != Drag.None)
        {
            drag = Drag.None;
            Capture = false;
            viewLocked = false;
            UpdateView();
            Invalidate();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (image == null || drag != Drag.None) return;
        float f = e.Delta > 0 ? 1 / 1.1f : 1.1f;
        var p = ToImage(e.Location);
        if (!crop.Contains(p)) p = Center(crop);
        float w = Math.Max(16, crop.Width * f), h = (float)(w / aspect);
        // マウスの位置が枠の中で同じ場所に来るように
        float rx = (p.X - crop.X) / crop.Width, ry = (p.Y - crop.Y) / crop.Height;
        crop = new RectangleF(p.X - rx * w, p.Y - ry * h, w, h);
        UpdateView();
        Changed();
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        ResetFill();
    }

    protected override bool IsInputKey(Keys keyData)
    {
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: return true;
        }
        return base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (image == null) return;
        float step = e.Shift ? 10 : 1;
        switch (e.KeyCode)
        {
            case Keys.Left: crop.X -= step; break;
            case Keys.Right: crop.X += step; break;
            case Keys.Up: crop.Y -= step; break;
            case Keys.Down: crop.Y += step; break;
            default: return;
        }
        e.Handled = true;
        UpdateView();
        Changed();
        Invalidate();
    }
}
