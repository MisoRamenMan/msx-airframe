// MSX AirFrame - Windows アプリ (イラストを MSX2/2+ の画面に変換して ESERAMair 経由で表示する)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

public class ImageItem
{
    public string Path;
    public string Name;
    public Bitmap View;     // 画面表示用
    public Bitmap Work;     // 変換用 (変換スレッドだけが触る)
    public RectangleF Crop;
}

// MSX での見え方 (実機の縦横比、走査線は任意)
public class PreviewView : Control
{
    Bitmap bmp;
    public bool RealAspect = true;
    public bool Scanlines;
    public string Message = "";

    public PreviewView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(18, 18, 20);
    }

    public Bitmap Bitmap
    {
        get { return bmp; }
        set { var old = bmp; bmp = value; if (old != null && old != value) old.Dispose(); Invalidate(); }
    }

    public Rectangle ScreenRect()
    {
        double asp = 256.0 * (RealAspect ? MsxConvert.PixelAspect : 1) / 212;
        int w = ClientSize.Width - 16, h = (int)(w / asp);
        if (h > ClientSize.Height - 16) { h = ClientSize.Height - 16; w = (int)(h * asp); }
        return new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, Math.Max(1, w), Math.Max(1, h));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = ScreenRect();
        if (bmp == null)
        {
            using (var f = new Font("Yu Gothic UI", 10f))
            using (var b = new SolidBrush(Color.FromArgb(140, 140, 150)))
                g.DrawString(Message, f, b, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            return;
        }
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(bmp, r);
        if (Scanlines)
        {
            float lh = r.Height / 212f;
            if (lh >= 2)
                using (var p = new Pen(Color.FromArgb(70, 0, 0, 0), lh / 2.5f))
                    for (int y = 0; y < 212; y++)
                    {
                        float yy = r.Y + (y + 1) * lh - lh / 5;
                        g.DrawLine(p, r.X, yy, r.Right, yy);
                    }
        }
    }
}

public class MainForm : Form
{
    public const string AppName = "MSX AirFrame";
    public const string AppVersion = "1.3.1";

    // 画面モードの選択肢 (表示名, モード)
    static readonly KeyValuePair<string, MsxMode>[] ModeItems = {
        new KeyValuePair<string, MsxMode>("SCREEN 5 — 256×212・512色中16色", MsxMode.Screen5),
        new KeyValuePair<string, MsxMode>("SCREEN 7 — 512×212・512色中16色 (横に細かい)", MsxMode.Screen7),
        new KeyValuePair<string, MsxMode>("SCREEN 8 — 256×212・256色", MsxMode.Screen8),
        new KeyValuePair<string, MsxMode>("SCREEN 10/11 — YJK 12499色＋パレット16色 (MSX2+)", MsxMode.Screen10),
        new KeyValuePair<string, MsxMode>("SCREEN 12 — YJK 19268色 (MSX2+)", MsxMode.Screen12),
    };

    readonly string dataDir;
    readonly Dictionary<string, string> settings = new Dictionary<string, string>();

    ListView list;
    ImageList thumbs;
    CropView cropView;
    PreviewView preview;
    Label previewLabel, colorsLabel, msxLabel;
    ComboBox modeBox, ditherBox, scaleBox;
    TrackBar brightBar, contrastBar, satBar;
    Label brightVal, contrastVal, satVal;
    CheckBox aspectCheck, scanCheck, bandCheck;

    double CropAspectNow() { return MsxConvert.CropAspect(aspectCheck.Checked, bandCheck.Checked); }
    TextBox hostBox;
    ToolStripButton sendButton;
    ToolStripStatusLabel status;
    System.Windows.Forms.Timer convTimer;

    ImageItem current;
    int version;                    // 設定・切り抜きが変わるたびに増える
    MsxImage lastImage; int lastImageVersion = -1;
    readonly object convLock = new object();
    EseramClient.MsxInfo msxInfo;

    // 続けて送るときの間隔 (MSX が前の画像を読んでいる最中に書き込まないため)
    DateTime nextSendAllowed = DateTime.MinValue;
    const double SendGapSeconds = 6;
    bool sending;
    bool sendQueued;

    public MainForm(string dataDir)
    {
        this.dataDir = dataDir;
        LoadSettings();
        Text = AppName + " " + AppVersion;
        Font = new Font("Yu Gothic UI", 9f);
        ClientSize = new Size(1320, 780);
        MinimumSize = new Size(1000, 620);
        KeyPreview = true;
        AllowDrop = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BuildUi();
        ApplySettings();
        DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap)) e.Effect = DragDropEffects.Copy; };
        DragDrop += (s, e) => OnDropData(e.Data);
        convTimer = new System.Windows.Forms.Timer { Interval = 120 };
        convTimer.Tick += (s, e) => { convTimer.Stop(); StartConvert(); };
        FormClosing += (s, e) => SaveSettings();
        UpdatePreviewLabel();
    }

    // ---------------------------------------------------------------- 画面
    void BuildUi()
    {
        var tool = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2), ImageScalingSize = new Size(16, 16) };
        var openBtn = new ToolStripButton("開く…") { ToolTipText = "イラストを開く (Ctrl+O)" };
        openBtn.Click += (s, e) => OpenFiles();
        var pasteBtn = new ToolStripButton("貼り付け") { ToolTipText = "クリップボードの画像を追加 (Ctrl+V)" };
        pasteBtn.Click += (s, e) => PasteImage();
        sendButton = new ToolStripButton("▶ MSX に送る") { ToolTipText = "変換した絵を ESERAMair 経由で MSX に表示 (F5)", Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold), ForeColor = Color.FromArgb(0, 90, 170) };
        sendButton.Click += (s, e) => Send();
        var saveDrop = new ToolStripDropDownButton("保存");
        saveDrop.DropDownItems.Add("MSX の BSAVE 形式で保存… (BLOAD\"…\",S で読める) (Ctrl+S)", null, (s, e) => SaveBsave());
        saveDrop.DropDownItems.Add("見え方を PNG で保存…", null, (s, e) => SavePng());
        var setupBtn = new ToolStripButton("MSX 側を準備…") { ToolTipText = "ESERAMair に AIRFRAME.BIN と AUTOEXEC.BAS を書き込む" };
        setupBtn.Click += (s, e) => SetupMsx();
        hostBox = new TextBox { Width = 150 };
        // AutoSize のままだと文字が空のとき幅がほぼ 0 になり、入力できなくなる
        var hostHost = new ToolStripControlHost(hostBox) { AutoSize = false, Width = 150 };
        var checkBtn = new ToolStripButton("接続確認");
        checkBtn.Click += (s, e) => CheckConnection();
        msxLabel = new Label { AutoSize = true, ForeColor = Color.DimGray, BackColor = Color.Transparent, Padding = new Padding(4, 4, 0, 0) };
        var aboutBtn = new ToolStripButton("？") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "使い方" };
        aboutBtn.Click += (s, e) => ShowHelp();
        tool.Items.AddRange(new ToolStripItem[] {
            openBtn, pasteBtn, new ToolStripSeparator(), sendButton, new ToolStripSeparator(), saveDrop, setupBtn, new ToolStripSeparator(),
            new ToolStripLabel("ESERAMair:"), hostHost, checkBtn, new ToolStripControlHost(msxLabel), aboutBtn });

        var statusStrip = new StatusStrip();
        status = new ToolStripStatusLabel("イラストをドラッグ＆ドロップしてください") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        statusStrip.Items.Add(status);

        // 左: 読み込んだ画像の一覧
        thumbs = new ImageList { ImageSize = new Size(96, 72), ColorDepth = ColorDepth.Depth32Bit };
        list = new ListView { Dock = DockStyle.Fill, View = View.LargeIcon, LargeImageList = thumbs, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(245, 245, 247) };
        list.SelectedIndexChanged += (s, e) => { if (list.SelectedItems.Count > 0) SelectItem((ImageItem)list.SelectedItems[0].Tag); };
        list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
        var listMenu = new ContextMenuStrip();
        listMenu.Items.Add("一覧から外す", null, (s, e) => RemoveSelected());
        list.ContextMenuStrip = listMenu;

        // 中央: 切り抜き
        cropView = new CropView { Dock = DockStyle.Fill };
        cropView.CropChanged += (s, e) => { if (current != null) current.Crop = cropView.Crop; Changed(); };
        var cropButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(4), BackColor = Color.FromArgb(32, 32, 36) };
        cropButtons.Controls.Add(MakeDarkButton("画面いっぱい", (s, e) => cropView.ResetFill()));
        cropButtons.Controls.Add(MakeDarkButton("全体を入れる", (s, e) => cropView.ResetFit()));
        cropButtons.Controls.Add(MakeDarkButton("中央へ", (s, e) => cropView.CenterCrop()));
        cropButtons.Controls.Add(new Label { Text = "ドラッグで移動 / 四隅で大きさ / ホイールで拡大縮小", AutoSize = true, ForeColor = Color.FromArgb(170, 170, 180), Padding = new Padding(8, 7, 0, 0) });
        var cropPanel = new Panel { Dock = DockStyle.Fill };
        cropPanel.Controls.Add(cropView);
        cropPanel.Controls.Add(cropButtons);
        var cropTitle = MakeTitle("切り抜き (MSX の画面比率)");
        cropPanel.Controls.Add(cropTitle);

        // 右: プレビューと設定
        previewLabel = MakeTitle("MSX での見え方");
        preview = new PreviewView { Dock = DockStyle.Fill, Message = "" };
        colorsLabel = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Color.FromArgb(170, 170, 180), BackColor = Color.FromArgb(18, 18, 20), TextAlign = ContentAlignment.MiddleCenter };
        var previewPanel = new Panel { Dock = DockStyle.Fill };
        previewPanel.Controls.Add(preview);
        previewPanel.Controls.Add(colorsLabel);
        previewPanel.Controls.Add(previewLabel);

        var opt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(10, 8, 10, 8), AutoScroll = true };
        opt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        opt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        opt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
        modeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        foreach (var m in ModeItems) modeBox.Items.Add(m.Key);
        modeBox.SelectedIndexChanged += (s, e) => { UpdatePreviewLabel(); Changed(); };
        ditherBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        ditherBox.Items.AddRange(new object[] { "なし (ベタ塗り向き)", "パターン (網点・昔のゲーム風)", "誤差拡散 (グラデーション・写真向き)" });
        ditherBox.SelectedIndexChanged += (s, e) => Changed();
        scaleBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        scaleBox.Items.AddRange(new object[] { "なめらか (イラスト・写真)", "ドット絵 (ニアレスト)" });
        scaleBox.SelectedIndexChanged += (s, e) => Changed();
        AddRow(opt, "画面モード", modeBox, null);
        AddRow(opt, "ディザ", ditherBox, null);
        AddRow(opt, "縮小のしかた", scaleBox, null);
        brightBar = MakeBar(out brightVal); contrastBar = MakeBar(out contrastVal); satBar = MakeBar(out satVal);
        AddRow(opt, "明るさ", brightBar, brightVal);
        AddRow(opt, "コントラスト", contrastBar, contrastVal);
        AddRow(opt, "彩度", satBar, satVal);
        aspectCheck = new CheckBox { Text = "実機の縦横比 (横長ドット 8:7)", AutoSize = true, Checked = true };
        aspectCheck.CheckedChanged += (s, e) => { if (bandCheck == null) return; cropView.Aspect = CropAspectNow(); preview.RealAspect = aspectCheck.Checked; preview.Invalidate(); };
        bandCheck = new CheckBox { Text = "下に情報帯 (名前・画面モード・解像度)", AutoSize = true, Checked = true };
        bandCheck.CheckedChanged += (s, e) => { cropView.SetAspectKeepWidth(CropAspectNow()); Changed(); };
        scanCheck = new CheckBox { Text = "走査線を重ねる (見え方のみ)", AutoSize = true };
        scanCheck.CheckedChanged += (s, e) => { preview.Scanlines = scanCheck.Checked; preview.Invalidate(); };
        var resetBtn = new Button { Text = "調整を戻す", AutoSize = true };
        resetBtn.Click += (s, e) => { brightBar.Value = 0; contrastBar.Value = 0; satBar.Value = 0; };
        var checks = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        checks.Controls.Add(bandCheck); checks.Controls.Add(aspectCheck); checks.Controls.Add(scanCheck); checks.Controls.Add(resetBtn);
        opt.Controls.Add(checks, 0, opt.RowCount);
        opt.SetColumnSpan(checks, 3);
        opt.RowCount++;

        var rightSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        rightSplit.Panel1.Controls.Add(previewPanel);
        rightSplit.Panel2.Controls.Add(opt);

        var mainSplit = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 5 };
        mainSplit.Panel1.Controls.Add(cropPanel);
        mainSplit.Panel2.Controls.Add(rightSplit);

        var listPanel = new Panel { Dock = DockStyle.Left, Width = 150 };
        listPanel.Controls.Add(list);
        listPanel.Controls.Add(MakeTitle("画像"));

        Controls.Add(mainSplit);
        Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 4 });
        Controls.Add(listPanel);
        Controls.Add(statusStrip);
        Controls.Add(tool);

        Load += (s, e) =>
        {
            mainSplit.SplitterDistance = (int)(mainSplit.Width * 0.47);
            rightSplit.SplitterDistance = Math.Max(200, rightSplit.Height - 270);
        };
    }

    static Label MakeTitle(string text)
    {
        return new Label { Text = text, Dock = DockStyle.Top, Height = 26, Padding = new Padding(8, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft,
                           BackColor = Color.FromArgb(52, 52, 60), ForeColor = Color.White, Font = new Font("Yu Gothic UI", 9.5f, FontStyle.Bold) };
    }

    static Button MakeDarkButton(string text, EventHandler click)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(60, 60, 68) };
        b.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 100);
        b.Click += click;
        return b;
    }

    TrackBar MakeBar(out Label val)
    {
        var l = new Label { Text = "0", AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var t = new TrackBar { Minimum = -100, Maximum = 100, TickFrequency = 25, SmallChange = 5, LargeChange = 20, Dock = DockStyle.Fill, AutoSize = false, Height = 30 };
        t.ValueChanged += (s, e) => { l.Text = t.Value.ToString(); Changed(); };
        val = l;
        return t;
    }

    static void AddRow(TableLayoutPanel t, string label, Control c, Control extra)
    {
        int r = t.RowCount;
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, c is TrackBar ? 34 : 30));
        t.Controls.Add(new Label { Text = label, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, r);
        t.Controls.Add(c, 1, r);
        if (extra != null) t.Controls.Add(extra, 2, r); else t.SetColumnSpan(c, 2);
        t.RowCount = r + 1;
    }

    MsxMode SelectedMode { get { return ModeItems[Math.Max(0, modeBox.SelectedIndex)].Value; } }

    ConvertOptions CurrentOptions()
    {
        return new ConvertOptions
        {
            Mode = SelectedMode,
            Dither = (DitherMode)Math.Max(0, ditherBox.SelectedIndex),
            Scale = (ScaleMode)Math.Max(0, scaleBox.SelectedIndex),
            Brightness = brightBar.Value, Contrast = contrastBar.Value, Saturation = satBar.Value,
            InfoBand = bandCheck.Checked,
        };
    }

    void UpdatePreviewLabel()
    {
        var m = SelectedMode;
        string s = "MSX での見え方 — " + MsxImage.ModeName(m);
        if (MsxImage.NeedsMsx2Plus(m)) s += " (MSX2+ 専用)";
        previewLabel.Text = s;
        if (msxInfo != null && msxInfo.Known && !msxInfo.Msx2Plus && MsxImage.NeedsMsx2Plus(m))
            SetStatus("つながっている MSX は MSX2 なので、" + MsxImage.ModeName(m) + " は表示できません");
    }

    void SetStatus(string s) { status.Text = s; }

    // ---------------------------------------------------------------- 画像の読み込み
    static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico" };

    void OpenFiles()
    {
        using (var d = new OpenFileDialog { Multiselect = true, Title = "イラストを開く",
            Filter = "画像 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|すべてのファイル|*.*" })
        {
            string dir; if (settings.TryGetValue("lastDir", out dir) && Directory.Exists(dir)) d.InitialDirectory = dir;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            settings["lastDir"] = Path.GetDirectoryName(d.FileNames[0]);
            AddFiles(d.FileNames);
        }
    }

    void OnDropData(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop))
        {
            var paths = new List<string>();
            foreach (string p in (string[])data.GetData(DataFormats.FileDrop))
            {
                if (Directory.Exists(p)) paths.AddRange(Directory.GetFiles(p).Where(f => ImageExts.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f));
                else paths.Add(p);
            }
            AddFiles(paths.ToArray());
        }
        else if (data.GetDataPresent(DataFormats.Bitmap))
        {
            var img = data.GetData(DataFormats.Bitmap) as Image;
            if (img != null) AddBitmap(new Bitmap(img), null, "ドロップした画像");
        }
    }

    void PasteImage()
    {
        if (Clipboard.ContainsImage())
        {
            using (var img = Clipboard.GetImage()) AddBitmap(new Bitmap(img), null, "貼り付け " + DateTime.Now.ToString("HH:mm:ss"));
        }
        else if (Clipboard.ContainsFileDropList())
        {
            var l = Clipboard.GetFileDropList();
            var a = new string[l.Count]; l.CopyTo(a, 0);
            AddFiles(a);
        }
        else SetStatus("クリップボードに画像がありません");
    }

    void AddFiles(string[] paths)
    {
        ImageItem first = null;
        var errors = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                var bmp = LoadBitmap(p);
                var it = AddBitmap(bmp, p, Path.GetFileName(p), false);
                if (first == null) first = it;
            }
            catch (Exception ex) { errors.Add(Path.GetFileName(p) + ": " + ex.Message); }
        }
        if (first != null) SelectInList(first);
        if (errors.Count > 0) MessageBox.Show(this, "読み込めなかったファイルがあります:\n\n" + string.Join("\n", errors.Take(10)), AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    // ファイルをロックしないように読み込む。JPEG の向き (EXIF) にも合わせる
    public static Bitmap LoadBitmap(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using (var ms = new MemoryStream(bytes))
        using (var img = Image.FromStream(ms))
        {
            var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
            bmp.SetResolution(96, 96);
            using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);
            try
            {
                if (img.PropertyIdList.Contains(0x0112))
                {
                    int o = img.GetPropertyItem(0x0112).Value[0];
                    RotateFlipType rf = o == 3 ? RotateFlipType.Rotate180FlipNone : o == 6 ? RotateFlipType.Rotate90FlipNone : o == 8 ? RotateFlipType.Rotate270FlipNone
                                      : o == 2 ? RotateFlipType.RotateNoneFlipX : o == 4 ? RotateFlipType.Rotate180FlipX : o == 5 ? RotateFlipType.Rotate90FlipX
                                      : o == 7 ? RotateFlipType.Rotate270FlipX : RotateFlipType.RotateNoneFlipNone;
                    if (rf != RotateFlipType.RotateNoneFlipNone) bmp.RotateFlip(rf);
                }
            }
            catch { }
            return bmp;
        }
    }

    ImageItem AddBitmap(Bitmap bmp, string path, string name) { var it = AddBitmap(bmp, path, name, true); return it; }

    ImageItem AddBitmap(Bitmap bmp, string path, string name, bool select)
    {
        var it = new ImageItem { Path = path, Name = name, Work = bmp };
        it.View = bmp.Clone(new Rectangle(0, 0, bmp.Width, bmp.Height), PixelFormat.Format32bppPArgb);
        it.Crop = CropView.FillRect(bmp.Size, CropAspectNow());
        thumbs.Images.Add(MakeThumb(bmp));
        var lvi = new ListViewItem(name, thumbs.Images.Count - 1) { Tag = it, ToolTipText = path ?? name };
        list.Items.Add(lvi);
        if (select) SelectInList(it);
        return it;
    }

    static Bitmap MakeThumb(Bitmap src)
    {
        var t = new Bitmap(96, 72);
        using (var g = Graphics.FromImage(t))
        {
            g.Clear(Color.FromArgb(230, 230, 234));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            float s = Math.Min(96f / src.Width, 72f / src.Height);
            float w = src.Width * s, h = src.Height * s;
            g.DrawImage(src, (96 - w) / 2, (72 - h) / 2, w, h);
        }
        return t;
    }

    void SelectInList(ImageItem it)
    {
        foreach (ListViewItem l in list.Items)
            if (l.Tag == it) { l.Selected = true; l.Focused = true; l.EnsureVisible(); }
        SelectItem(it);
    }

    void SelectItem(ImageItem it)
    {
        if (current == it) return;
        current = it;
        cropView.Image = it == null ? null : it.View;
        if (it != null)
        {
            // 縦横比の設定が変わっていたら枠を合わせ直す
            double asp = CropAspectNow();
            if (Math.Abs(it.Crop.Width / it.Crop.Height - asp) > 0.01) it.Crop = CropView.FillRect(it.Work.Size, asp);
            cropView.Crop = it.Crop;
            SetStatus(it.Name + " (" + it.Work.Width + "×" + it.Work.Height + ")");
        }
        else preview.Bitmap = null;
        Changed();
    }

    void RemoveSelected()
    {
        if (list.SelectedItems.Count == 0) return;
        var lvi = list.SelectedItems[0];
        int idx = lvi.Index;
        list.Items.Remove(lvi);
        if (list.Items.Count > 0) { var next = list.Items[Math.Min(idx, list.Items.Count - 1)]; next.Selected = true; SelectItem((ImageItem)next.Tag); }
        else { SelectItem(null); colorsLabel.Text = ""; }
    }

    // ---------------------------------------------------------------- 変換
    void Changed()
    {
        version++;
        if (current == null) return;
        convTimer.Stop();
        convTimer.Start();
    }

    void StartConvert()
    {
        var it = current;
        if (it == null) return;
        int ver = version;
        var opt = CurrentOptions();
        var crop = it.Crop;
        SetStatus("変換中…");
        Task.Run(() =>
        {
            MsxImage img = null; string err = null;
            try { lock (convLock) { if (ver == version) img = MsxConvert.Convert(it.Work, crop, opt); } }
            catch (Exception ex) { err = ex.Message; }
            if (IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (err != null) { SetStatus("変換できませんでした: " + err); return; }
                    if (img == null || ver != version) return;    // 古い設定の結果
                    lastImage = img; lastImageVersion = ver;
                    preview.Bitmap = img.Render();
                    colorsLabel.Text = string.Format("{0}  /  使っている色 {1} 色  /  データ {2:0.0}KB",
                        MsxImage.ModeName(img.Mode), img.DecodeRgb().Distinct().Count(), img.ToAfi().Length / 1024.0);
                    SetStatus(it.Name + " — 変換しました。F5 で MSX に送ります");
                }));
            }
            catch (InvalidOperationException) { }
        });
    }

    // いまの設定での変換結果 (まだなら変換する)
    MsxImage CurrentImage()
    {
        if (current == null) return null;
        if (lastImage != null && lastImageVersion == version) return lastImage;
        lock (convLock) { lastImage = MsxConvert.Convert(current.Work, current.Crop, CurrentOptions()); }
        lastImageVersion = version;
        preview.Bitmap = lastImage.Render();
        return lastImage;
    }

    // ---------------------------------------------------------------- 送信
    async void Send()
    {
        if (current == null) { SetStatus("先にイラストを読み込んでください"); return; }
        var img = CurrentImage();
        if (msxInfo != null && msxInfo.Known && !msxInfo.Msx2Plus && MsxImage.NeedsMsx2Plus(img.Mode))
        {
            if (MessageBox.Show(this, "つながっている MSX は MSX2 (V9938) なので、" + MsxImage.ModeName(img.Mode) + " は表示できません。\nそれでも送りますか？",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        }
        if (sending) { sendQueued = true; SetStatus("送信中です。終わったら最新の絵を送ります"); return; }
        sending = true;
        sendButton.Enabled = false;
        try
        {
            do
            {
                sendQueued = false;
                img = CurrentImage();
                double wait = (nextSendAllowed - DateTime.Now).TotalSeconds;
                while (wait > 0)
                {
                    SetStatus(string.Format("MSX が前の絵を読み込み中かもしれないので、{0:0} 秒待ってから送ります…", Math.Ceiling(wait)));
                    await Task.Delay(Math.Min(500, (int)(wait * 1000) + 1));
                    wait = (nextSendAllowed - DateTime.Now).TotalSeconds;
                }
                img = CurrentImage();
                byte[] afi = img.ToAfi();
                string host = await HostToUse();
                SetStatus("送信中… (" + afi.Length / 1024 + "KB)");
                string name = await Task.Run(() => new EseramClient(host).Show(afi));
                nextSendAllowed = DateTime.Now.AddSeconds(SendGapSeconds);
                SetStatus(name + " を送りました。2 秒ほどで MSX に表示されます (" + MsxImage.ModeName(img.Mode) + ")");
                settings["host"] = host;
            } while (sendQueued);
        }
        catch (Exception ex)
        {
            okHost = null;     // 次は確かめ直す (IP が変わったかもしれない)
            SetStatus("送れませんでした");
            MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            sending = false;
            sendButton.Enabled = true;
        }
    }

    // 使うアドレス。IP アドレスでつながらなければ eseram.local に切り替えて、欄も直す (IP は DHCP で変わるため)
    //  一度つながったアドレスは確かめ直さない (送るたびに問い合わせを増やさないため)
    string okHost;
    async Task<string> HostToUse()
    {
        string h = hostBox.Text;
        if (h == okHost) return h;
        string p = await Task.Run(() => { try { return EseramClient.PickHost(h); } catch (Exception) { return null; } });
        if (p == null) return h;    // どちらも答えない: そのまま進めて、いつものエラーを出す
        okHost = p;
        if (p != h)
        {
            hostBox.Text = p;
            settings["host"] = p;
            SetStatus(h + " につながらないので、" + p + " にしました (ESERAMair の IP は変わることがあります)");
        }
        return p;
    }

    async void CheckConnection()
    {
        string host = await HostToUse();
        SetStatus("確認中…");
        msxLabel.Text = "";
        try
        {
            string state = null; long free = 0; EseramClient.MsxInfo info = null;
            await Task.Run(() =>
            {
                var c = new EseramClient(host);
                free = c.FreeSpace();
                info = c.GetMsxInfo();
                state = c.AutoexecState();
            });
            msxInfo = info;
            settings["host"] = host;
            msxLabel.Text = info.Describe() + string.Format("  空き {0}KB", free / 1024);
            string s = "ESERAMair につながりました。" + info.Describe();
            if (state != "ours" && state != "shelf") s +="。MSX 側がまだ準備されていません (「MSX 側を準備…」)";
            SetStatus(s);
            UpdatePreviewLabel();
        }
        catch (Exception ex)
        {
            okHost = null;
            SetStatus("つながりません");
            MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    async void SetupMsx()
    {
        string host = await HostToUse();
        var r = MessageBox.Show(this,
            "ESERAMair に次のファイルを書き込みます。\n\n" +
            "  AIRFRAME.BIN … MSX 側の表示プログラム\n" +
            "  AUTOEXEC.BAS … MSX の起動時に AIRFRAME.BIN を動かす\n\n" +
            "すでにほかの AUTOEXEC.BAS がある場合は、AUTOEXEC.BAK という名前で残します。\n" +
            "AirDesk のランチャーがあるときは AUTOEXEC.BAS には触らず、ランチャーに AirFrame を登録します。\n" +
            "MSX がディスクを読んでいる最中に書き込むと ESERAMair が止まることがあるので、MSX は BASIC の画面 (Ok) か電源オフにしておいてください。\n\n書き込みますか？",
            AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (r != DialogResult.OK) return;
        try
        {
            byte[] bin;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AIRFRAME.BIN"))
            using (var ms = new MemoryStream()) { s.CopyTo(ms); bin = ms.ToArray(); }
            SetStatus("書き込み中…");
            string backup = await Task.Run(() => new EseramClient(host).Setup(bin));
            settings["host"] = host;
            SetStatus("MSX 側の準備ができました");
            if (backup == "SHELF")
                MessageBox.Show(this, "AIRFRAME.BIN を書き込み、AirDesk のランチャーに AirFrame を登録しました。" +
                    "\n\nMSX のランチャーから AirFrame を起動すると「Waiting for a picture from PC...」と表示されます。" +
                    "\nそのあと、このアプリで「▶ MSX に送る」を押してください。" +
                    "",
                    AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                MessageBox.Show(this, "書き込みました。" + (backup != null ? "\n(元の AUTOEXEC.BAS は AUTOEXEC.BAK として残しました)" : "") +
                    "\n\nMSX を再起動すると「Waiting for a picture from PC...」と表示されます。\nそのあと、このアプリで「▶ MSX に送る」を押してください。",
                    AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            SetStatus("書き込めませんでした");
            MessageBox.Show(this, ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------------------------------------------------------- 保存
    string BaseName()
    {
        string n = current != null && current.Path != null ? Path.GetFileNameWithoutExtension(current.Path) : "PICTURE";
        var sb = new StringBuilder();
        foreach (char c in n.ToUpperInvariant()) if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-') sb.Append(c);
        string s = sb.Length > 0 ? sb.ToString() : "PICTURE";
        return s.Length > 8 ? s.Substring(0, 8) : s;   // MSX-DOS のファイル名は 8 文字まで
    }

    void SaveBsave()
    {
        var img = CurrentImage();
        if (img == null) { SetStatus("先にイラストを読み込んでください"); return; }
        string ext = img.BsaveExtension;
        using (var d = new SaveFileDialog { Title = "MSX の BSAVE 形式で保存", FileName = BaseName() + ext, Filter = MsxImage.ModeName(img.Mode) + " (*" + ext + ")|*" + ext + "|すべてのファイル|*.*" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllBytes(d.FileName, img.ToBsave());
            string fn = Path.GetFileName(d.FileName).ToUpperInvariant();
            int scr = img.Mode == MsxMode.Screen10 ? 10 : (int)img.Mode;
            string how = "SCREEN " + scr + ":BLOAD\"" + fn + "\",S" + (MsxImage.UsesPalette(img.Mode) ? ":COLOR=RESTORE" : "");
            SetStatus("保存しました。MSX-BASIC では  " + how + "  で表示できます");
        }
    }

    void SavePng()
    {
        var img = CurrentImage();
        if (img == null) { SetStatus("先にイラストを読み込んでください"); return; }
        using (var d = new SaveFileDialog { Title = "見え方を PNG で保存", FileName = BaseName().ToLowerInvariant() + "-msx.png", Filter = "PNG (*.png)|*.png" })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            int w = aspectCheck.Checked ? 585 : 512, h = 424;
            using (var src = img.Render())
            using (var o = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(o))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(src, new Rectangle(0, 0, w, h));
                }
                o.Save(d.FileName, ImageFormat.Png);
            }
            SetStatus("保存しました: " + d.FileName);
        }
    }

    void ShowHelp()
    {
        MessageBox.Show(this,
            AppName + " " + AppVersion + "\n\n" +
            "1. 「MSX 側を準備…」で ESERAMair に表示プログラムを書き込み、MSX を再起動します (最初の 1 回だけ)\n" +
            "2. イラストをドラッグ＆ドロップ (または「開く…」/ Ctrl+V)\n" +
            "3. 切り抜き枠で MSX に出す範囲を決めます (比率は MSX の画面に固定)\n" +
            "4. 画面モード・ディザを選び、右の見え方を確認\n" +
            "5. 「▶ MSX に送る」(F5) で、2 秒ほどで MSX に表示されます\n\n" +
            "SCREEN 10/11/12 は MSX2+ 専用です。MSX 側は ESC で BASIC に戻ります。",
            AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.F5: Send(); return true;
            case Keys.Control | Keys.O: OpenFiles(); return true;
            case Keys.Control | Keys.S: SaveBsave(); return true;
            case Keys.Control | Keys.V:
                if (!hostBox.Focused) { PasteImage(); return true; }
                break;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---------------------------------------------------------------- 設定
    string SettingsPath { get { return Path.Combine(dataDir, "settings.txt"); } }

    void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                foreach (var line in File.ReadAllLines(SettingsPath, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) settings[line.Substring(0, i)] = line.Substring(i + 1);
                }
        }
        catch { }
    }

    int SettingInt(string key, int def) { string v; int n; return settings.TryGetValue(key, out v) && int.TryParse(v, out n) ? n : def; }

    void ApplySettings()
    {
        string host;
        // 空で保存されていたら初期値に戻す (空のままだと接続できない)
        hostBox.Text = settings.TryGetValue("host", out host) && host.Trim().Length > 0 ? host : "eseram.local";
        int mode = SettingInt("mode", 8);
        int mi = Array.FindIndex(ModeItems, m => (int)m.Value == mode);
        modeBox.SelectedIndex = mi < 0 ? 2 : mi;
        ditherBox.SelectedIndex = Math.Min(2, Math.Max(0, SettingInt("dither", 2)));
        scaleBox.SelectedIndex = Math.Min(1, Math.Max(0, SettingInt("scale", 0)));
        aspectCheck.Checked = SettingInt("realAspect", 1) != 0;
        scanCheck.Checked = SettingInt("scanlines", 0) != 0;
        bandCheck.Checked = SettingInt("infoBand", 1) != 0;
        cropView.Aspect = CropAspectNow();
        preview.RealAspect = aspectCheck.Checked;
    }

    void SaveSettings()
    {
        try
        {
            settings["host"] = hostBox.Text;
            settings["mode"] = ((int)SelectedMode).ToString();
            settings["dither"] = ditherBox.SelectedIndex.ToString();
            settings["scale"] = scaleBox.SelectedIndex.ToString();
            settings["realAspect"] = aspectCheck.Checked ? "1" : "0";
            settings["scanlines"] = scanCheck.Checked ? "1" : "0";
            settings["infoBand"] = bandCheck.Checked ? "1" : "0";
            Directory.CreateDirectory(dataDir);
            File.WriteAllLines(SettingsPath, settings.Select(kv => kv.Key + "=" + kv.Value), Encoding.UTF8);
        }
        catch { }
    }

    // ---------------------------------------------------------------- 動作確認用
    // --snapshot <出力.png> [画像...]: 画像を読み込んで変換が終わった画面を PNG に描いて終了する
    public void Snapshot(string outPng, string[] images, int modeOverride)
    {
        Shown += async (s, e) =>
        {
          try
          {
            if (images.Length > 0) AddFiles(images);
            if (modeOverride > 0) { int mi = Array.FindIndex(ModeItems, m => (int)m.Value == modeOverride); if (mi >= 0) modeBox.SelectedIndex = mi; }
            for (int i = 0; i < 100 && current != null && lastImageVersion != version; i++) await Task.Delay(100);
            await Task.Delay(300);
            using (var b = new Bitmap(Width, Height))
            {
                DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
                b.Save(outPng, ImageFormat.Png);
            }
          }
          catch (Exception ex) { File.WriteAllText(outPng + ".txt", ex.ToString()); }
            Close();
        };
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AirFrame");
        var files = new List<string>();
        string snap = null; int mode = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data" && i + 1 < args.Length) data = args[++i];
            else if (args[i] == "--snapshot" && i + 1 < args.Length) snap = args[++i];
            else if (args[i] == "--mode" && i + 1 < args.Length) int.TryParse(args[++i], out mode);
            else files.Add(args[i]);
        }
        var f = new MainForm(data);
        if (snap != null) f.Snapshot(snap, files.ToArray(), mode);
        else if (files.Count > 0) f.Shown += (s, e) => f.AddFiles(files.ToArray());
        Application.Run(f);
        return 0;
    }
}
