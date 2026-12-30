// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
// SettingsUI.cs —— 多屏锁屏设置窗口（Wallpaper Engine 风格）
//   左侧：屏幕列表（可勾选启用 / 选择分组）
//   右侧：当前屏的属性（模式 / 素材 / 帧率 / 填充方式）
//   顶部：分组管理（合并屏幕）
//   底部：保存 / 应用 / 恢复默认 / 打开素材目录
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MSS
{
    public class SettingsForm : Form
    {
        MssLayout L;
        CheckedListBox lbScreens;
        ScreenMapEditor mapEditor;
        List<ScreenMapEditor.Node> _mapNodes = new List<ScreenMapEditor.Node>();
        ComboBox cbMode, cbSource, cbFit, cbGroup;
        CheckBox ckEnabled;
        NumericUpDown nudFps;
        ComboBox cbRes;   // ★ 分辨率下拉
        bool _supRes = false;   // ★ 防递归：重建下拉列表时会触发 SelectedIndexChanged
        CheckBox ckPrimary, ckClick;
        NumericUpDown nudHoleX, nudHoleY, nudHoleW, nudHoleH;
        Label lblInfo;
        Label lblHint;
        Button btnSave, btnApply, btnReset, btnOpenDir, btnMerge, btnUnmerge;
        ListBox lbGroups;
        // 预览已改为直接画在布局图的每块屏上（ScreenMapEditor.Node.Thumb）
        string curDevice = null;

        public SettingsForm()
        {
            L = MssLayout.Load();
            Build();
            RefreshLists();
            // ★ 初始化期间控件事件（CheckedChanged 等）会把状态置成「未保存」，
            //   必须在全部初始化之后才能定最终状态。
            MarkDirty(false);
        }

        // ══ LSP 蓝白调色板（浅底 + 蓝主色，屏幕上不再满屏深蓝）══
        static readonly Color C_BG     = Color.FromArgb(244, 247, 252);   // 页面底
        static readonly Color C_PANEL  = Color.FromArgb(255, 255, 255);   // 卡片
        static readonly Color C_INPUT  = Color.FromArgb(255, 255, 255);
        static readonly Color C_CY     = Color.FromArgb(37, 99, 235);     // 主蓝 #2563EB
        static readonly Color C_PU     = Color.FromArgb(14, 165, 233);    // 次强调 #0EA5E9
        static readonly Color C_TXT    = Color.FromArgb(15, 23, 42);      // 主文字
        static readonly Color C_DIM    = Color.FromArgb(100, 116, 139);   // 次文字
        static readonly Color C_LINE   = Color.FromArgb(219, 228, 240);   // 边框
        static readonly Color C_BLUE_L = Color.FromArgb(232, 240, 254);   // 浅蓝底
        static readonly Color C_OK     = Color.FromArgb(16, 185, 129);    // 成功
        static readonly Color C_WARN   = Color.FromArgb(245, 158, 11);    // 未保存
        Panel _canvas;
        const int TITLE_H = 52;

        void Build()
        {
            Text = "LockShowPaper (LSP) \u00b7 \u9501\u5c4f\u7eb8 \u00b7 \u591a\u5c4f\u63a7\u5236\u53f0";
            FormBorderStyle = FormBorderStyle.None;
            ClientSize = new Size(900, 712);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = C_BG;
            DoubleBuffered = true;
            Font = new Font("Microsoft YaHei UI", 9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _canvas = new Panel
            {
                Left = 0, Top = TITLE_H,
                Width = ClientSize.Width,
                Height = ClientSize.Height - TITLE_H,
                BackColor = C_BG
            };
            _canvas.Paint += (s, e) => PaintGrid(e.Graphics, _canvas.Width, _canvas.Height);

            // ── 顶部说明 ──
            var lblTop = new Label
            {
                Text = "锁屏时各屏显示你指定的视频或图片；相邻屏幕可「合并」成一张连续大图；主屏可挖洞露出登录框。",
                Left = 12, Top = 10, Width = 820, Height = 20, AutoSize = false
            };
            _canvas.Controls.Add(lblTop);

            // ── 左上：屏幕布局可视化（可拖动 / 可选 / 可合并）──
            var lblM = new Label { Text = "屏幕布局（拖动可调整位置，勾选后可合并）", Left = 12, Top = 36, Width = 420, Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold) };
            _canvas.Controls.Add(lblM);
            mapEditor = new ScreenMapEditor { Left = 12, Top = 58, Width = 420, Height = 340 };
            mapEditor.SelectionChanged += (s, e) => { SyncMapToList(); };
            mapEditor.LayoutEdited += (s, e) => { SyncMapToConfig(); };
            _canvas.Controls.Add(mapEditor);

            // ── 左下：屏幕列表（与可视化同步）──
            var lblS = new Label { Text = "显示器", Left = 12, Top = 406, Width = 200, Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold) };
            _canvas.Controls.Add(lblS);
            lbScreens = new CheckedListBox { Left = 12, Top = 428, Width = 214, Height = 130, IntegralHeight = false, CheckOnClick = true };
            lbScreens.SelectedIndexChanged += OnScreenChanged;
            _canvas.Controls.Add(lbScreens);

            // ── 左下：分组列表 ──
            var lblG = new Label { Text = "分组（合并屏幕）", Left = 234, Top = 406, Width = 200, Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold) };
            _canvas.Controls.Add(lblG);
            lbGroups = new ListBox { Left = 234, Top = 428, Width = 212, Height = 130, IntegralHeight = false };
            _canvas.Controls.Add(lbGroups);

            // ── 右：属性 ──
            int rx = 460;   // ★ 左侧布局图占 12..432，右侧必须从 460 起（原来是 240，整个压在图上）
            var lblP = new Label { Text = "当前显示器属性", Left = rx, Top = 40, Width = 300, Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold) };
            _canvas.Controls.Add(lblP);

            ckEnabled = new CheckBox { Text = "启用（锁屏时在此屏显示内容）", Left = rx, Top = 64, Width = 320, Height = 22 };
            ckEnabled.CheckedChanged += (s, e) => { if (curDevice != null) L.Screens[curDevice].Enabled = ckEnabled.Checked; };
            _canvas.Controls.Add(ckEnabled);

            _canvas.Controls.Add(new Label { Text = "显示内容", Left = rx, Top = 94, Width = 90 });
            cbMode = new ComboBox { Left = rx + 95, Top = 91, Width = 175, DropDownStyle = ComboBoxStyle.DropDownList };
            cbMode.Items.AddRange(new object[] { "file（视频文件 · 推荐）", "image（静态图）", "none（不显示）", "solid（纯色）" });
            cbMode.SelectedIndexChanged += OnModeChanged;
            _canvas.Controls.Add(cbMode);

            _canvas.Controls.Add(new Label { Text = "素材", Left = rx, Top = 126, Width = 90 });
            cbSource = new ComboBox { Left = rx + 95, Top = 123, Width = 118, DropDownStyle = ComboBoxStyle.DropDownList };
            cbSource.SelectedIndexChanged += (s, e) =>
            {
                if (curDevice == null || cbSource.SelectedItem == null) return;
                string pick = cbSource.SelectedItem.ToString();
                if (pick.StartsWith("＋"))          // ★ 下拉里的“从文件夹选择”入口
                {
                    OnPickVideo(null, EventArgs.Empty);
                    return;
                }
                L.Screens[curDevice].Source = pick;
            };
            var btnPick = new Button { Text = "选素材…", Left = rx + 218, Top = 121, Width = 134, Height = 26 };
            btnPick.Click += OnPickVideo;
            _canvas.Controls.Add(btnPick);
            _canvas.Controls.Add(cbSource);

            _canvas.Controls.Add(new Label { Text = "填充方式", Left = rx, Top = 158, Width = 90 });
            cbFit = new ComboBox { Left = rx + 95, Top = 155, Width = 175, DropDownStyle = ComboBoxStyle.DropDownList };
            cbFit.Items.AddRange(new object[] { "cover（铺满）", "contain（完整）", "stretch（拉伸）", "tile（平铺）" });
            cbFit.SelectedIndexChanged += (s, e) => { if (curDevice != null) { L.Screens[curDevice].Fit = FitOf(cbFit.Text); MarkDirty(true); } };
            _canvas.Controls.Add(cbFit);

            _canvas.Controls.Add(new Label { Text = "帧率", Left = rx, Top = 190, Width = 90 });
            nudFps = new NumericUpDown { Left = rx + 95, Top = 187, Width = 80, Minimum = 1, Maximum = 60, Value = 30 };
            nudFps.ValueChanged += (s, e) => { if (curDevice != null) { L.Screens[curDevice].Fps = (int)nudFps.Value; MarkDirty(true); } };
            _canvas.Controls.Add(nudFps);

            _canvas.Controls.Add(new Label { Text = "所属分组", Left = rx, Top = 222, Width = 90 });
            cbGroup = new ComboBox { Left = rx + 95, Top = 219, Width = 175, DropDownStyle = ComboBoxStyle.DropDownList };
            _canvas.Controls.Add(cbGroup);

            // ★ 分辨率：下拉选该屏系统支持的模式，第一项「自动」= 跟随系统
            _canvas.Controls.Add(new Label { Text = "分辨率", Left = rx, Top = 254, Width = 60 });
            cbRes = new ComboBox { Left = rx + 62, Top = 251, Width = 240, DropDownStyle = ComboBoxStyle.DropDownList };
            cbRes.SelectedIndexChanged += (s, e) =>
            {
                if (_supRes) return;   // ★ 重建列表期间不回调，否则 UpdateInfo→重建→回调→UpdateInfo 无限递归→栈溢出
                if (curDevice == null || cbRes.SelectedIndex < 0) return;
                ScreenCfg sc = L.Screens[curDevice];
                ApplyResChoice(sc, cbRes.SelectedItem.ToString());
                UpdateInfo(sc);
            };
            _canvas.Controls.Add(cbRes);

            // ★ 主屏也显示内容（在登录框位置挖洞）
            ckPrimary = new CheckBox { Text = "主屏也显示内容", Left = rx, Top = 284, Width = 172, Height = 22 };
            ckPrimary.CheckedChanged += (s, e) =>
            {
                L.DrawOnPrimary = ckPrimary.Checked;
                bool on = ckPrimary.Checked;
                nudHoleX.Enabled = nudHoleY.Enabled = nudHoleW.Enabled = nudHoleH.Enabled = on;
            };
            _canvas.Controls.Add(ckPrimary);

            ckClick = new CheckBox { Text = "点主屏才露出登录界面", Left = rx + 180, Top = 284, Width = 195, Height = 22 };
            ckClick.CheckedChanged += (s, e) => { L.HoleOnClick = ckClick.Checked; };
            _canvas.Controls.Add(ckClick);

            _canvas.Controls.Add(new Label { Text = "登录框区", Left = rx, Top = 312, Width = 110 });
            nudHoleX = new NumericUpDown { Left = rx + 104, Top = 310, Width = 62, Minimum = -1, Maximum = 8000, Enabled = false };
            nudHoleY = new NumericUpDown { Left = rx + 168, Top = 310, Width = 62, Minimum = -1, Maximum = 8000, Enabled = false };
            nudHoleW = new NumericUpDown { Left = rx + 232, Top = 310, Width = 62, Minimum = 0, Maximum = 8000, Enabled = false };
            nudHoleH = new NumericUpDown { Left = rx + 296, Top = 310, Width = 62, Minimum = 0, Maximum = 8000, Enabled = false };
            _canvas.Controls.Add(nudHoleX); _canvas.Controls.Add(nudHoleY); _canvas.Controls.Add(nudHoleW); _canvas.Controls.Add(nudHoleH);
            

            // ★ .NET Framework 4.x 的 csc 不支持局部函数（C# 7），用 lambda
            Action syncHole = () =>
            {
                L.HoleX = (int)nudHoleX.Value; L.HoleY = (int)nudHoleY.Value;
                L.HoleW = (int)nudHoleW.Value; L.HoleH = (int)nudHoleH.Value;
            };
            nudHoleX.ValueChanged += (s, e) => syncHole();
            nudHoleY.ValueChanged += (s, e) => syncHole();
            nudHoleW.ValueChanged += (s, e) => syncHole();
            nudHoleH.ValueChanged += (s, e) => syncHole();

            lblInfo = new Label { Left = rx, Top = 344, Width = 372, Height = 46, ForeColor = Color.DimGray };
            _canvas.Controls.Add(lblInfo);

            // ── 按钮 ──
            btnMerge = new Button { Text = "合并选中屏幕", Left = rx, Top = 396, Width = 130, Height = 28 };
            btnMerge.Click += OnMerge;
            _canvas.Controls.Add(btnMerge);

            btnUnmerge = new Button { Text = "解除分组", Left = rx + 140, Top = 396, Width = 100, Height = 28 };
            btnUnmerge.Click += OnUnmerge;
            _canvas.Controls.Add(btnUnmerge);

            btnSave = new Button { Text = "保存配置", Left = rx, Top = 440, Width = 95, Height = 32 };
            btnSave.Click += (s, e) =>
            {
                L.Save();
                MarkDirty(false);
                if (lblHint != null) lblHint.Text = "✓ 已保存到 layout.json（下次锁屏生效）";
                MessageBox.Show("已保存。下次锁屏时生效。", "LSP · 保存成功");
            };
            _canvas.Controls.Add(btnSave);

            btnApply = new Button { Text = "保存并应用", Left = rx + 101, Top = 440, Width = 115, Height = 32 };
            btnApply.Click += OnApply;
            _canvas.Controls.Add(btnApply);

            btnReset = new Button { Text = "恢复默认", Left = rx + 222, Top = 440, Width = 95, Height = 32 };
            btnReset.Click += OnReset;
            _canvas.Controls.Add(btnReset);

            btnOpenDir = new Button { Text = "打开素材目录", Left = rx, Top = 480, Width = 120, Height = 28 };
            btnOpenDir.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", MssLayout.SceneryDir); }
                catch (Exception ex) { MessageBox.Show(ex.Message); }
            };
            _canvas.Controls.Add(btnOpenDir);

            // ── UI 背景图设置 ──
            _canvas.Controls.Add(new Label { Text = "\u754c\u9762\u80cc\u666f", Left = rx, Top = 570, Width = 90, Height = 20 });
            Button btnBg = new Button { Text = "\u9009\u62e9\u80cc\u666f\u56fe\u2026", Left = rx + 95, Top = 566, Width = 118, Height = 26 };
            btnBg.Click += (s, e) =>
            {
                using (OpenFileDialog d2 = new OpenFileDialog())
                {
                    d2.Title = "\u9009\u62e9\u754c\u9762\u80cc\u666f\u56fe";
                    d2.Filter = "\u56fe\u7247|*.jpg;*.jpeg;*.png;*.bmp";
                    if (d2.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        string dir = Path.Combine(MssLayout.Dir, "uibg");
                        Directory.CreateDirectory(dir);
                        string dst2 = Path.Combine(dir, Path.GetFileName(d2.FileName));
                        File.Copy(d2.FileName, dst2, true);
                        L.UiBg = dst2;
                        LoadUiBg();
                        MarkDirty(true);
                        lblHint.Text = "\u80cc\u666f\u56fe\u5df2\u66f4\u6362\uff0c\u8bb0\u5f97\u70b9\u300c\u4fdd\u5b58\u914d\u7f6e\u300d\u3002";
                    }
                    catch (Exception ex2) { MessageBox.Show("\u8bbe\u7f6e\u80cc\u666f\u5931\u8d25\uff1a" + ex2.Message, "LSP"); }
                }
            };
            _canvas.Controls.Add(btnBg);

            Button btnBgClr = new Button { Text = "\u6e05\u9664", Left = rx + 219, Top = 566, Width = 56, Height = 26 };
            btnBgClr.Click += (s, e) =>
            {
                L.UiBg = "";
                LoadUiBg();
                MarkDirty(true);
                lblHint.Text = "\u5df2\u6e05\u9664\u80cc\u666f\u56fe\uff0c\u8bb0\u5f97\u70b9\u300c\u4fdd\u5b58\u914d\u7f6e\u300d\u3002";
            };
            _canvas.Controls.Add(btnBgClr);

            lblHint = new Label
            {
                Text = "提示：选素材会自动复制到素材目录。变更后要点「保存配置」才生效。",
                Left = rx, Top = 516, Width = 372, Height = 48,
                AutoSize = false, ForeColor = Color.DimGray,
                Font = new Font("Microsoft YaHei UI", 8.3f)
            };
            _canvas.Controls.Add(lblHint);

            // ══ 装配：canvas + 自绘标题栏 + 全控件深色主题 ══
            _canvas.Paint += (s, e) => PaintGrid(e.Graphics, _canvas.Width, _canvas.Height);
            Controls.Add(_canvas);
            ApplyTheme(_canvas);
            BuildTitleBar();
            Paint += (s, e) => PaintFrame(e.Graphics);
            MouseDown += TitleBarDragStart;
            MouseMove += TitleBarDragMove;
            MouseUp += (s, e) => { _dragging = false; };

            LoadUiBg();        // ★ 加载用户选的 UI 背景图（已淡化）

            SyncPrimaryUi();   // ★ 载入配置后同步主屏开关/挖洞参数
            MarkDirty(false);  // ★ 必须放在所有 Sync 之后，否则刚打开就显示「未保存」
        }

        // ══════════════════ 素材预览 ══════════════════

        static string MediaDirOrNull()
        {
            try { return MssLayout.SceneryDir; } catch { return null; }
        }

        /// <summary>把 Source 解析成真实文件路径（兼容带/不带扩展名）</summary>
        string ResolveMedia(string src, bool isImage)
        {
            if (string.IsNullOrEmpty(src)) return null;
            string[] dirs = new string[] { MediaDirOrNull(), MssLayout.Dir };
            string[] exts = isImage
                ? (src.IndexOf('.') > 0 ? new string[] { "" } : new string[] { ".jpg", ".jpeg", ".png", ".bmp" })
                : (src.IndexOf('.') > 0 ? new string[] { "" } : new string[] { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv" });
            foreach (string d in dirs)
            {
                if (string.IsNullOrEmpty(d)) continue;
                foreach (string e in exts)
                {
                    try { string f = Path.Combine(d, src + e); if (File.Exists(f)) return f; } catch { }
                }
            }
            return null;
        }

        // ── Windows Shell 缩略图（IShellItemImageFactory）──
        //   为什么不用 MfDecoder：它的 ReadInto 要求目标缓冲严格匹配
        //   Open 时的尺寸与 stride，尺寸不对会直接 AccessViolation 崩掉进程
        //   （AV 异常在 .NET 4.x 捕不住）。Shell 接口由系统管理缓存，不会崩。

        [StructLayout(LayoutKind.Sequential)]
        struct SIZE2 { public int cx; public int cy; }

        [Flags]
        enum SIIGBF : uint
        {
            RESIZETOFIT = 0x00,
            BIGGERSIZEOK = 0x01,
            MEMORYONLY = 0x02,
            ICONONLY = 0x04,
            THUMBNAILONLY = 0x08,
            INCACHEONLY = 0x10
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            void GetImage(SIZE2 size, SIIGBF flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        /// <summary>用系统 Shell 取素材缩略图（视频取首帧），失败返回 null 不崩。</summary>
        static Bitmap ShellThumb(string path, int w, int h)
        {
            IntPtr hbm = IntPtr.Zero;
            try
            {
                Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                IShellItemImageFactory f;
                SHCreateItemFromParsingName(path, IntPtr.Zero, iid, out f);
                if (f == null) return null;
                SIZE2 sz = new SIZE2 { cx = w, cy = h };
                f.GetImage(sz, SIIGBF.THUMBNAILONLY | SIIGBF.BIGGERSIZEOK, out hbm);
                if (hbm == IntPtr.Zero) return null;
                Bitmap bmp = Image.FromHbitmap(hbm);
                return bmp;
            }
            catch { return null; }
            finally
            {
                if (hbm != IntPtr.Zero) { try { DeleteObject(hbm); } catch { } }
            }
        }

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hObject);

        /// <summary>把每块屏的素材缩略图填进布局图（直接画在对应屏幕矩形里）。
        /// 缩略图缓存在 Node.Thumb，同一个源只生成一次。</summary>
        void UpdatePreview()
        {
            try
            {
                if (mapEditor == null) return;
                foreach (ScreenMapEditor.Node n in _mapNodes)
                {
                    ScreenCfg sc = null;
                    try { if (n.Device != null && L.Screens.ContainsKey(n.Device)) sc = L.Screens[n.Device]; }
                    catch { }
                    if (sc == null) { n.Enabled = false; n.ModeLabel = "不显示"; continue; }

                    n.Enabled = sc.Enabled && sc.Mode != "none";
                    n.ModeLabel = sc.Mode == "file" ? "视频"
                                : sc.Mode == "image" ? "图片"
                                : sc.Mode == "solid" ? "纯色" : "不显示";

                    string key = sc.Mode + "|" + sc.Source;
                    if (n.Thumb != null && n.ModeLabel + "|" + sc.Source == _thumbKey[n.Device]) continue;   // 没变就不重建
                    if (n.Thumb != null) { try { n.Thumb.Dispose(); } catch { } n.Thumb = null; }

                    if (!n.Enabled) { _thumbKey[n.Device] = n.ModeLabel + "|" + sc.Source; continue; }

                    if (sc.Mode == "solid")
                    {
                        Bitmap sb = new Bitmap(160, 90);
                        using (Graphics gg = Graphics.FromImage(sb)) gg.Clear(Color.FromArgb(20, 30, 50));
                        n.Thumb = sb;
                    }
                    else
                    {
                        string path = ResolveMedia(sc.Source, sc.Mode == "image");
                        if (path != null) n.Thumb = ShellThumb(path, 320, 180);
                    }
                    _thumbKey[n.Device] = n.ModeLabel + "|" + sc.Source;
                }
                mapEditor.Invalidate();
            }
            catch { }
        }

        System.Collections.Generic.Dictionary<string, string> _thumbKey = new System.Collections.Generic.Dictionary<string, string>();

        // ══════════════════════════ 主题引擎（蓝白）══════════════════════════

        bool _dragging = false;
        Point _dragBase;
        bool _dirty = false;              // 未保存标记
        Image _bgRaw = null;              // 原始背景图

        /// <summary>加载背景图并先做淡化处理 —— 直接合成到图片里，
        /// 这样上面的文字永远清晰（不靠控件透明去抖机制）。</summary>
        void LoadUiBg()
        {
            string path = L.UiBg;
            if (string.IsNullOrEmpty(path))
            {
                // ★ 没设过就用程序自带的默认风景背景图
                try
                {
                    string def = Path.Combine(Application.StartupPath, "bg-default.jpg");
                    if (File.Exists(def)) path = def;
                }
                catch { }
            }
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { _canvas.BackgroundImage = null; _bgRaw = null; return; }
            try
            {
                byte[] b = File.ReadAllBytes(path);          // 不用 FromFile，避免锁文件
                using (MemoryStream ms = new MemoryStream(b))
                {
                    Image src = Image.FromStream(ms);
                    Bitmap bmp = new Bitmap(src.Width, src.Height);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.DrawImage(src, 0, 0, src.Width, src.Height);
                        // 白色半透明遮罩：保证上面的深色文字清晰
                        using (SolidBrush br = new SolidBrush(Color.FromArgb(214, 250, 252, 255)))
                            g.FillRectangle(br, 0, 0, bmp.Width, bmp.Height);
                    }
                    _bgRaw = bmp;
                    _canvas.BackgroundImage = bmp;
                    _canvas.BackgroundImageLayout = ImageLayout.Zoom;
                }
            }
            catch { _canvas.BackgroundImage = null; _bgRaw = null; }
        }

        void MarkDirty(bool dirty)
        {
            _dirty = dirty;
            try { Invalidate(new Rectangle(Width - 420, 0, 420, TITLE_H)); } catch { }
        }

        void PaintGrid(Graphics g, int w, int h) { }

        void PaintFrame(Graphics g)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            // —— 标题栏：实心蓝色 ——
            using (var br = new SolidBrush(C_CY))
                g.FillRectangle(br, 0, 0, Width, TITLE_H);
            using (var br = new LinearGradientBrush(
                    new Rectangle(0, 0, Width, TITLE_H), C_CY, Color.FromArgb(29, 78, 216), 0f))
                g.FillRectangle(br, 0, 0, Width, TITLE_H);
            g.DrawLine(new Pen(Color.FromArgb(40, 0, 0, 0), 1f), 0, TITLE_H, Width, TITLE_H);

            DrawTitleLogo(g);

            // —— 保存状态 ——
            string st = _dirty ? "● 有未保存的修改" : "✓ 已保存";
            Color stc = _dirty ? Color.FromArgb(255, 236, 179) : Color.FromArgb(200, 255, 235);
            using (var f = new Font("Microsoft YaHei UI", 9f))
            using (var br = new SolidBrush(stc))
            {
                SizeF sz = g.MeasureString(st, f);
                g.DrawString(st, f, br, Width - 96 - sz.Width, (TITLE_H - sz.Height) / 2);
            }

            // —— 右上按钮 ——
            using (var f3 = new Font("Segoe UI Symbol", 10f))
            using (var br3 = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
            {
                g.DrawString("—", f3, br3, Width - 80, TITLE_H / 2 - 12);
                g.DrawString("✕", f3, br3, Width - 42, TITLE_H / 2 - 12);
            }

            // —— 外框 ——
            using (var pn = new Pen(C_LINE, 1f))
                g.DrawRectangle(pn, 0, 0, Width - 1, Height - 1);
        }

        void DrawTitleLogo(Graphics g)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pn = new Pen(Color.White, 3.2f)
                   { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
            {
                g.DrawLine(pn, 20, 15, 20, TITLE_H - 17);          // L 竖
                g.DrawLine(pn, 20, TITLE_H - 17, 31, TITLE_H - 17); // L 横
                g.DrawLines(pn, new PointF[] {                       // S
                    new PointF(54,16), new PointF(45,16), new PointF(45,26),
                    new PointF(54,30), new PointF(54,40), new PointF(45,40) });
                g.DrawLine(pn, 66, 15, 66, TITLE_H - 17);           // P 竖
                g.DrawArc(pn, 66, 15, 20, 20, -90, 180);             // P 弧
            }
            using (var f = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold))
            using (var br = new SolidBrush(Color.White))
                g.DrawString("LockShowPaper", f, br, 96, 9);
            using (var f2 = new Font("Microsoft YaHei UI", 8.4f))
            using (var br2 = new SolidBrush(Color.FromArgb(196, 219, 255)))
                g.DrawString("LSP · 锁屏纸 · 多屏控制台", f2, br2, 96, 31);
        }

        void BuildTitleBar()
        {
            Label mn = new Label { Left = Width - 86, Top = 14, Width = 26, Height = 26,
                                   Text = "", BackColor = Color.Transparent, Cursor = Cursors.Hand };
            mn.Click += (s, e) => WindowState = FormWindowState.Minimized;
            Controls.Add(mn);
            Label cl = new Label { Left = Width - 48, Top = 14, Width = 26, Height = 26,
                                   Text = "", BackColor = Color.Transparent, Cursor = Cursors.Hand };
            cl.Click += (s, e) => Close();
            Controls.Add(cl);
            mn.BringToFront(); cl.BringToFront();
        }

        void TitleBarDragStart(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && e.Y <= TITLE_H)
            { _dragging = true; _dragBase = new Point(e.X, e.Y); }
        }

        void TitleBarDragMove(object s, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point sc = PointToScreen(new Point(e.X, e.Y));
            Location = new Point(sc.X - _dragBase.X, sc.Y - _dragBase.Y);
        }

        /// <summary>LSP 白底主题。.NET Framework 4.x 的 csc 不支持 C# 7 的 `is X v` 模式匹配。</summary>
        void ApplyTheme(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is Label)
                {
                    Label lb = (Label)c;
                    lb.BackColor = Color.Transparent;
                    if (lb == lblHint) lb.ForeColor = C_DIM;
                    else lb.ForeColor = (lb.Font != null && lb.Font.Bold) ? C_CY : C_TXT;
                }
                else if (c is Button)
                {
                    Button b = (Button)c;
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderSize = 1;
                    b.FlatAppearance.BorderColor = C_LINE;
                    b.FlatAppearance.MouseOverBackColor = C_BLUE_L;
                    b.FlatAppearance.MouseDownBackColor = Color.FromArgb(210, 226, 252);
                    b.BackColor = C_PANEL;
                    b.ForeColor = C_CY;
                    b.Cursor = Cursors.Hand;
                    if (b.Font == null || Math.Abs(b.Font.Size - 9f) > 0.01f) { /* 保留单独设的字号 */ }
                    else b.Font = new Font("Microsoft YaHei UI", 9f);
                    // 主操作按钮用实心蓝
                    if (b == btnSave || b == btnApply)
                    {
                        b.BackColor = C_CY;
                        b.ForeColor = Color.White;
                        b.FlatAppearance.BorderColor = C_CY;
                        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
                        if (b == btnApply) b.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
                    }
                }
                else if (c is CheckBox)
                {
                    c.BackColor = Color.Transparent;
                    c.ForeColor = C_TXT;
                }
                else if (c is ComboBox)
                {
                    ComboBox cb = (ComboBox)c;
                    cb.FlatStyle = FlatStyle.Flat;
                    cb.BackColor = C_INPUT;
                    cb.ForeColor = C_TXT;
                }
                else if (c is NumericUpDown)
                {
                    c.BackColor = C_INPUT;
                    c.ForeColor = C_TXT;
                    ((NumericUpDown)c).BorderStyle = BorderStyle.FixedSingle;
                }
                else if (c is ListBox)
                {
                    c.BackColor = C_INPUT;
                    c.ForeColor = C_TXT;
                    ((ListBox)c).BorderStyle = BorderStyle.FixedSingle;
                }
                else if (c is Panel)
                {
                    c.BackColor = Color.Transparent;
                }
                else if (c is PictureBox)
                {
                    c.BackColor = Color.White;
                }
                ApplyTheme(c);
            }
        }

        /// <summary>把当前屏幕配置刷到可视化编辑器</summary>
        void SyncPrimaryUi()
        {
            if (ckPrimary == null) return;
            ckPrimary.Checked = L.DrawOnPrimary;
            if (ckClick != null) ckClick.Checked = L.HoleOnClick;
            bool on = L.DrawOnPrimary;
            nudHoleX.Enabled = nudHoleY.Enabled = nudHoleW.Enabled = nudHoleH.Enabled = on;
            nudHoleX.Value = Math.Max(-1, Math.Min(8000, L.HoleX));
            nudHoleY.Value = Math.Max(-1, Math.Min(8000, L.HoleY));
            nudHoleW.Value = Math.Max(0, Math.Min(8000, L.HoleW));
            nudHoleH.Value = Math.Max(0, Math.Min(8000, L.HoleH));
        }

        void RefreshMap()
        {
            if (mapEditor == null) return;
            _mapNodes.Clear();
            foreach (ScreenCfg sc in L.Screens.Values)
            {
                Screen s = null;
                foreach (Screen ss in Screen.AllScreens) if (ss.DeviceName == sc.Device) { s = ss; break; }
                if (s == null) continue;
                ScreenMapEditor.Node n = new ScreenMapEditor.Node();
                n.Device = sc.Device;
                n.Primary = s.Primary;
                n.X = s.Bounds.X; n.Y = s.Bounds.Y;
                n.W = s.Bounds.Width; n.H = s.Bounds.Height;
                n.Selected = sc.Enabled;
                n.Group = sc.Group;
                n.Label = sc.Device.Replace("\\\\.\\", "") + (string.IsNullOrEmpty(sc.Group) ? "" : " [" + sc.Group + "]");
                n.Tint = sc.Primary ? Color.FromArgb(70, 190, 120, 60)
                        : (sc.Mode == "none" ? Color.FromArgb(50, 90, 90, 90)
                        : Color.FromArgb(70, 0, 120, 215));
                _mapNodes.Add(n);
            }
            mapEditor.SetScreens(_mapNodes);
        }

        /// <summary>可视化选中 → 列表勾选</summary>
        /// <summary>布局图选中 → 让左侧列表也选中同一块屏（右侧属性面板跟着切）。
        /// ★ 这里曾经用 `lbScreens.Items[i].ToString().Contains(n.Device)` 匹配，
        ///   但列表文字已经改成「主屏 D1 · 视频」，不含 \\.\DISPLAY1，匹配永远失败；
        ///   再加上末尾一句 `n.Selected = sel.Any(...)` 会把刚点选的屏重置成未选中，
        ///   表现就是「布局图点不动」。现在改为按索引一一对应，且绝不反向覆盖 Selected。</summary>
        void SyncMapToList()
        {
            if (mapEditor == null) return;
            try
            {
                var list = new List<ScreenCfg>(L.Screens.Values);
                int n = Math.Min(Math.Min(_mapNodes.Count, list.Count), lbScreens.Items.Count);
                for (int i = 0; i < n; i++)
                {
                    if (!_mapNodes[i].Selected) continue;
                    if (_mapNodes[i].Device != list[i].Device) continue;
                    if (lbScreens.SelectedIndex != i)
                    {
                        _suppressListSync = true;
                        lbScreens.SelectedIndex = i;
                        _suppressListSync = false;
                        try {
                            System.IO.File.AppendAllText(System.IO.Path.Combine(MssLayout.Dir, "lockshow.log"),
                                DateTime.Now.ToString("HH:mm:ss.fff") + " [mapui] -> list index " + i + " dev=" + list[i].Device + "\r\n");
                        } catch { }
                    }
                    break;
                }
            }
            catch { }
            mapEditor.Invalidate();
        }

        bool _suppressListSync = false;

        /// <summary>可视化拖动 → 写回配置（记录偏移）</summary>
        void SyncMapToConfig()
        {
            if (mapEditor == null) return;
            foreach (ScreenMapEditor.Node n in _mapNodes)
            {
                if (!L.Screens.ContainsKey(n.Device)) continue;
                // ★ 记录用户调整的位置偏移（用于合并时的画布计算）
                L.Screens[n.Device].OffX = n.X;
                L.Screens[n.Device].OffY = n.Y;
            }
        }

        // ── 数据绑定 ──
        void RefreshLists()
        {
            RefreshMap();
            var keep = new List<string>();
            foreach (object o in lbScreens.CheckedItems) keep.Add(o.ToString());
            lbScreens.Items.Clear();
            foreach (ScreenCfg s in L.Screens.Values)
            {
                string tag = s.Enabled ? "✔" : "✘";
                bool prim = false;
                try { prim = (Screen.PrimaryScreen != null && s.Device != null
                              && string.Equals(s.Device, Screen.PrimaryScreen.DeviceName, StringComparison.OrdinalIgnoreCase)); }
                catch { }
                string devShort = s.Device == null ? "?" : s.Device.Replace("\\\\.\\", "");
                string extra = string.IsNullOrEmpty(s.Group) ? "" : (" [" + s.Group + "]");
                string modeShort = s.Mode == "file" ? "视频" : s.Mode == "image" ? "图片"
                                     : s.Mode == "solid" ? "纯色" : "不显示";
                if (devShort.StartsWith("DISPLAY")) devShort = "D" + devShort.Substring(7);
                lbScreens.Items.Add(tag + " " + (prim ? "主屏" : "副屏") + " " + devShort
                                    + " · " + modeShort + extra);
            }
            // 恢复勾选
            for (int i = 0; i < lbScreens.Items.Count; i++)
                if (keep.Contains(lbScreens.Items[i].ToString())) lbScreens.SetItemChecked(i, true);
            if (L.Screens.Count > 0 && lbScreens.SelectedIndex < 0) lbScreens.SelectedIndex = 0;

            lbGroups.Items.Clear();
            lbGroups.Items.Add("(无)");
            foreach (GroupCfg g in L.Groups.Values)
{
    System.Collections.Generic.List<string> shortM = new System.Collections.Generic.List<string>();
                foreach (string mm in g.Members) shortM.Add("D" + mm.Substring(mm.Length - 1));
    lbGroups.Items.Add(g.Name + " → " + string.Join("+", shortM.ToArray()) + " [" + g.Members.Count + "]");
}
            if (lbGroups.Items.Count > 0) lbGroups.SelectedIndex = 0;
            try { UpdatePreview(); } catch { }
        }

        void OnScreenChanged(object sender, EventArgs e)
        {
            int i = lbScreens.SelectedIndex;
            if (i < 0 || i >= L.Screens.Count) return;
            var list = new List<ScreenCfg>(L.Screens.Values);
            ScreenCfg s = list[i];
            curDevice = s.Device;

            ckEnabled.Checked = s.Enabled;
            cbMode.SelectedIndex = ModeIdx(s.Mode);
            cbFit.SelectedIndex = FitIdx(s.Fit);
            nudFps.Value = Math.Max(1, Math.Min(60, s.Fps));

            cbGroup.Items.Clear();
            cbGroup.Items.Add("(独立)");
            foreach (GroupCfg g in L.Groups.Values) cbGroup.Items.Add(g.Name);
            int gi = string.IsNullOrEmpty(s.Group) ? 0 : cbGroup.Items.IndexOf(s.Group);
            cbGroup.SelectedIndex = gi < 0 ? 0 : gi;

            FillSources(s.Mode, s.Source);
            UpdateInfo(s);
            try { UpdatePreview(); } catch { }
        }

        void FillSources(string mode, string cur)
        {
            cbSource.Items.Clear();
            if (mode == "file")
            {
                cbSource.DropDownStyle = ComboBoxStyle.DropDown;   // 可手动输入/粘贴路径
                try
                {
                    if (Directory.Exists(MssLayout.SceneryDir))
                        foreach (string f in Directory.GetFiles(MssLayout.SceneryDir))
                        {
                            string e = Path.GetExtension(f).ToLowerInvariant();
                            if (e == ".mp4" || e == ".m4v" || e == ".mov" || e == ".wmv" || e == ".avi" || e == ".mkv")
                                cbSource.Items.Add(Path.GetFileName(f));
                        }
                }
                catch { }
                cbSource.Items.Insert(0, "＋ 从文件夹选择…（会自动复制进来）");
                cbSource.Text = cur == null ? "" : cur;
                return;
            }
            cbSource.DropDownStyle = ComboBoxStyle.DropDownList;
            if (mode == "video")   // 帧序列已移除，旧配置只会看到这一行并被自动迁移成 file
            {
                cbSource.Items.Add("(帧序列模式已移除，请改用视频文件)");
            }
            else if (mode == "image")
            {
                try
                {
                    if (Directory.Exists(MssLayout.SceneryDir))
                        foreach (string f in Directory.GetFiles(MssLayout.SceneryDir))
                        {
                            string e = Path.GetExtension(f).ToLowerInvariant();
                            if (e == ".jpg" || e == ".jpeg" || e == ".png" || e == ".bmp")
                                cbSource.Items.Add(Path.GetFileName(f));   // ★ 存完整文件名（含扩展名）
                        }
                }
                catch { }
                cbSource.Items.Insert(0, "＋ 从文件夹选择…（会自动复制进来）");
            }
            else if (mode == "solid")
            {
                cbSource.Items.Add("#1A2B3C");
                cbSource.Items.Add("#000000");
                cbSource.Items.Add("#203040");
            }
            else cbSource.Items.Add("-");

            int i = cbSource.Items.IndexOf(cur);
            cbSource.SelectedIndex = i >= 0 ? i : 0;
        }

        void OnModeChanged(object sender, EventArgs e)
        {
            if (curDevice == null) return;
            string m = ModeOf(cbMode.SelectedIndex);
            L.Screens[curDevice].Mode = m;
            ScreenCfg s = L.Screens[curDevice];
            FillSources(m, s.Source);
            UpdateInfo(s);
            RefreshLists();
        }

        void UpdateInfo(ScreenCfg s)
        {
            var scr = FindScreen(s.Device);
            string res = scr == null ? "" : scr.Bounds.Width + "×" + scr.Bounds.Height;

            // ★ 分辨率下拉同步
            if (cbRes != null)
            {
                _supRes = true;
                try {
                cbRes.Items.Clear();
                cbRes.Items.Add("自动（用系统值）");
                foreach (string m in SupportedModes(s.Device)) cbRes.Items.Add(m);
                string pick = (s.W > 0 && s.H > 0) ? (s.W + " × " + s.H) : "自动（用系统值）";
                int idx = cbRes.Items.IndexOf(pick);
                cbRes.SelectedIndex = idx >= 0 ? idx : 0;
                } finally { _supRes = false; }
            }

            lblInfo.Text = "设备: " + s.Device + "    分辨率: " + res +
                "\n模式: " + ModeCn(s.Mode) + "    素材: " + (s.Source == "" ? "-" : s.Source) +
                "\n分组: " + (string.IsNullOrEmpty(s.Group) ? "(独立)" : s.Group);
        }

        // ── 枚举某块屏支持的所有显示模式（分辨率下拉用）──
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType;
            public int dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }
        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

        /// <summary>把下拉选中的文本写进配置（"自动"→0/0）。
        /// ★ 必须校验该分辨率确实属于这块屏。
        ///   之前无校验，UI 切换屏幕时把主屏的 2560×1440 写进了副屏（实际 2560×1600），
        ///   渲染尺寸算错 → 锁屏后黑屏。</summary>
        static void ApplyResChoice(ScreenCfg sc, string choice)
        {
            if (sc == null || string.IsNullOrEmpty(choice) || choice.StartsWith("自动"))
            { sc.W = 0; sc.H = 0; return; }

            string[] parts = choice.Split('×');
            int w, h;
            if (parts.Length != 2) return;
            if (!int.TryParse(parts[0].Trim(), out w)) return;
            if (!int.TryParse(parts[1].Trim(), out h)) return;
            if (w <= 0 || h <= 0) return;

            // 校验：不在这块屏支持的模式列表里 → 拒绝写入
            try
            {
                if (!SupportedModes(sc.Device).Contains(choice))
                {
                    MapDbg("ApplyResChoice REJECT " + choice + " for " + sc.Device
                           + " (not in supported modes)");
                    return;
                }
            }
            catch { }

            sc.W = w; sc.H = h;
            MapDbg("ApplyResChoice " + sc.Device + " -> " + w + "x" + h);
        }

        static void MapDbg(string m)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(MssLayout.Dir, "lockshow.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " [uimap] " + m + "\r\n");
            }
            catch { }
        }

        /// <summary>该屏支持的分辨率列表（去重、从大到小）</summary>
        static List<string> SupportedModes(string dev)
        {
            var set = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
            var list = new List<string>();
            try
            {
                DEVMODE dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                for (int i = 0; i < 400; i++)
                {
                    if (!EnumDisplaySettings(dev, i, ref dm)) break;
                    if (dm.dmPelsWidth <= 0 || dm.dmPelsHeight <= 0) continue;
                    int key = dm.dmPelsWidth * 100000 + dm.dmPelsHeight;
                    if (set.Add(key)) list.Add(dm.dmPelsWidth + " × " + dm.dmPelsHeight);
                }
            }
            catch { }
            var cur = FindScreen(dev);
            if (cur != null)
            {
                string now = cur.Bounds.Width + " × " + cur.Bounds.Height;
                if (!list.Contains(now)) list.Insert(0, now);
            }
            return list;
        }

        static Screen FindScreen(string dev)
        {
            foreach (Screen s in Screen.AllScreens) if (s.DeviceName == dev) return s;
            return null;
        }

        /// <summary>选视频文件（file 模式）</summary>
        void OnPickVideo(object sender, EventArgs e)
        {
            if (curDevice == null) { MessageBox.Show("请先在左侧选一块屏。", "LockShow"); return; }

            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "选择素材（会自动复制到程序素材目录）";
                ofd.Filter = "视频和图片|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.jpg;*.jpeg;*.png;*.bmp"
                           + "|视频文件|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv"
                           + "|图片文件|*.jpg;*.jpeg;*.png;*.bmp"
                           + "|所有文件|*.*";
                try { ofd.InitialDirectory = MssLayout.SceneryDir; } catch { }
                if (ofd.ShowDialog(this) != DialogResult.OK) return;

                string finalName = ImportMedia(ofd.FileName);
                if (finalName == null) return;

                bool isImg = IsImageExt(finalName);
                ScreenCfg sc = L.Screens[curDevice];
                sc.Mode = isImg ? "image" : "file";
                sc.Source = finalName;
                cbMode.SelectedIndex = ModeIdx(sc.Mode);
                FillSources(sc.Mode, finalName);
                UpdateInfo(sc);
                RefreshLists();
                MarkDirty(true);
                try { UpdatePreview(); } catch { }
                if (lblHint != null)
                    lblHint.Text = "已导入 " + finalName + "（还未保存，记得点「保存配置」）";
            }
        }

        static bool IsImageExt(string name)
        {
            string e = Path.GetExtension(name).ToLowerInvariant();
            return e == ".jpg" || e == ".jpeg" || e == ".png" || e == ".bmp";
        }

        /// <summary>★ 把用户选的文件复制进素材目录，返回文件名（配置里只存文件名，换机/挪文件都不失效）</summary>
        string ImportMedia(string srcPath)
        {
            try
            {
                string dir = MssLayout.SceneryDir;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string name = Path.GetFileName(srcPath);
                string dst = Path.Combine(dir, name);

                // 已经在素材目录里 → 直接用
                if (string.Equals(Path.GetFullPath(srcPath), Path.GetFullPath(dst),
                                  StringComparison.OrdinalIgnoreCase))
                    return name;

                // 重名但大小不同 → 自动加序号，绝不覆盖已有素材
                int idx = 1;
                while (File.Exists(dst) && new FileInfo(dst).Length != new FileInfo(srcPath).Length)
                {
                    dst = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + "_" + idx + Path.GetExtension(name));
                    idx++;
                }
                if (!File.Exists(dst)) File.Copy(srcPath, dst, true);
                return Path.GetFileName(dst);
            }
            catch (Exception ex)
            {
                MessageBox.Show("导入失败：" + ex.Message + "\n请改用「打开素材目录」，把文件手动拖进去。",
                                "LockShow");
                return null;
            }
        }

        // ── 合并 ──
        void OnMerge(object sender, EventArgs e)
        {
            // ★ 从可视化编辑器取选中的屏（拖动/点击选中的那些）
            var picked = new List<string>();
            foreach (ScreenMapEditor.Node n in _mapNodes)
                if (n.Selected) picked.Add(n.Device);

            if (picked.Count == 0)
            {
                MessageBox.Show("请先在上面的屏幕布局图里点选要合并的屏幕（按住 Shift 可多选）。", "LockShow");
                return;
            }
            if (picked.Count < 2)
            {
                MessageBox.Show("合并至少需要选中 2 块屏幕。", "LockShow");
                return;
            }

            // ★ 主屏始终保留 Windows 登录界面，不参与画面显示 —— 合并前先说清
            if (picked.Any(d => { var sc = L.Screens[d]; return sc != null && sc.Primary; }))
            {
                if (MessageBox.Show(
                    "选中的组合里包含主屏。\n\n主屏会【始终】显示 Windows 登录界面（否则无法解锁），" +
                    "不参与画面显示 —— 画面会在主屏位置断开，从旁边的屏继续。\n\n继续合并？",
                    "LockShow", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
            }

            string name = "g" + (L.Groups.Count + 1);
            GroupCfg g = new GroupCfg();
            g.Name = name;
            g.Members = picked;
            // 分组内容沿用第一块屏的素材
            ScreenCfg first = L.Screens[picked[0]];
            g.Mode = first.Mode == "none" ? "image" : first.Mode;
            g.Source = first.Source;
            g.Fps = first.Fps;
            g.Fit = first.Fit;
            L.Groups[name] = g;
            foreach (string d in picked) L.Screens[d].Group = name;

            L.Save();
            RefreshLists();
            MessageBox.Show("已合并 " + string.Join(" + ", picked.ToArray()) +
                "\n分组名: " + name +
                "\n\n★ 合并后两块屏显示同一张图，按各自在桌面上的位置裁切，跨屏处画面连续。" +
                "\n★ 前提：两屏在 Windows 显示设置里边缘相邻（无间隙），拖动布局图可以让它们贴紧。",
                "LockShow");
        }

        void OnUnmerge(object sender, EventArgs e)
        {
            if (curDevice == null) return;
            ScreenCfg s = L.Screens[curDevice];
            if (string.IsNullOrEmpty(s.Group)) { MessageBox.Show("该屏本来就没分组。"); return; }
            string gname = s.Group;
            GroupCfg g = L.Groups[gname];
            if (g != null)
            {
                foreach (string d in g.Members) L.Screens[d].Group = "";
                L.Groups.Remove(gname);
            }
            s.Group = "";
            L.Save();
            RefreshLists();
        }

        void OnReset(object sender, EventArgs e)
        {
            if (MessageBox.Show("恢复默认布局？\n（主屏不显示，副屏用 vidN / screenN）", "LockShow",
                MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                L.AutoDetect();
                L.Save();
                RefreshLists();
            }
        }

        void OnApply(object sender, EventArgs e)
        {
            try { L.Save(); }
            catch (Exception ex) { MessageBox.Show("保存失败：\n" + ex.Message, "LockShow"); return; }

            // ★ 覆盖层会监视 layout.json，1~2 秒内自动重建，不需要重启进程
            bool running = System.Diagnostics.Process.GetProcessesByName("LockOverlay").Length > 0;
            if (running)
                MessageBox.Show("已保存并应用。\n\n锁屏画面会在 1~2 秒内自动刷新，不用重启。",
                    "LockShow");
            else
                MessageBox.Show("已保存。\n\n但覆盖层当前没有运行 —— 请在安装向导里点「启动覆盖层」，" +
                    "或直接按 Win+L 之前先启动它。", "LockShow");
        }

        /// <summary>把所有控件实际坐标导出（排障用）</summary>
        public static void DumpTree(System.Windows.Forms.Form f, string path)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("DPI_SCALE=" + f.DeviceDpi);
            sb.AppendLine("form=" + f.Width + "x" + f.Height
                + "  client=" + f.ClientSize.Width + "x" + f.ClientSize.Height
                + "  autoscale=" + f.AutoScaleMode);
            foreach (Control c in f.Controls)
            {
                string txt = (c.Text ?? "").Replace("\r", " ").Replace("\n", " ");
                if (txt.Length > 18) txt = txt.Substring(0, 18);
                sb.AppendLine(string.Format("{0,-14} L={1,4} T={2,4} W={3,4} H={4,4} R={5,4}  [{6}]",
                    c.GetType().Name, c.Left, c.Top, c.Width, c.Height, c.Right, txt));
            }
            File.WriteAllText(path, sb.ToString(), System.Text.Encoding.UTF8);
        }

        // ── 工具 ──
        static string ModeCn(string m)
        {
            switch (m)
            {
                case "file": return "视频文件";
                case "none": return "不显示";
                case "image": return "静态图";
                case "video": return "视频";
                case "solid": return "纯色";
                default: return m;
            }
        }
        // 顺序必须与 cbMode.Items 一致
        static int ModeIdx(string m)
        {
            switch (m)
            {
                case "file": return 0;
                case "image": return 1;
                case "video": return 2;
                case "none": return 3;
                case "solid": return 4;
                default: return 1;
            }
        }
        static string ModeOf(int i)
        {
            string[] a = { "file", "image", "none", "solid" };   // ★ 已移除 video（帧序列）
            return (i >= 0 && i < 5) ? a[i] : "image";
        }
        static int FitIdx(string f)
        {
            string[] a = { "cover", "contain", "stretch", "tile" };
            for (int i = 0; i < 4; i++) if (a[i] == f) return i;
            return 0;
        }
        static string FitOf(string cn)
        {
            if (cn.StartsWith("cover")) return "cover";
            if (cn.StartsWith("contain")) return "contain";
            if (cn.StartsWith("stretch")) return "stretch";
            if (cn.StartsWith("tile")) return "tile";
            return "cover";
        }
    }
}
