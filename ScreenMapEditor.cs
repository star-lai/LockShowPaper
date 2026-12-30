// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
// ScreenMapEditor.cs —— 屏幕布局可视化编辑器
//   · 按真实相对位置缩放绘制各屏矩形
//   · 点击选中、拖动移动（改布局偏移）
//   · 多选后可「合并成分组」
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace MSS
{
    public class ScreenMapEditor : Control
    {
        public class Node
        {
            public string Device = "";
            public bool Primary = false;
            public int X, Y, W, H;        // 真实物理像素
            public bool Selected = false;
            public string Label = "";
            public Color Tint = Color.FromArgb(70, 0, 120, 215);
            public Bitmap Thumb = null;      // ★ 该屏素材的缩略图，直接画在矩形里
            public bool Enabled = false;     // 该屏是否启用
            public string ModeLabel = "";    // 视频/图片/纯色/不显示
            public string Group = "";        // 所属分组名
        }

        public List<Node> Nodes = new List<Node>();
        public event EventHandler SelectionChanged;
        public event EventHandler LayoutEdited;

        float scale = 1f;
        int offX = 0, offY = 0;
        Point dragStart;
        Node dragging = null;
        Dictionary<Node, Point> dragOrigin = new Dictionary<Node, Point>();

        public ScreenMapEditor()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(248, 250, 253);
            Height = 260;
        }

        public void SetScreens(List<Node> nodes)
        {
            Nodes = nodes;
            ComputeScale();
            Invalidate();
        }

        void ComputeScale()
        {
            if (Nodes.Count == 0) return;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (Node n in Nodes)
            {
                if (n.X < minX) minX = n.X;
                if (n.Y < minY) minY = n.Y;
                if (n.X + n.W > maxX) maxX = n.X + n.W;
                if (n.Y + n.H > maxY) maxY = n.Y + n.H;
            }
            int totalW = maxX - minX, totalH = maxY - minY;
            int availW = Width - 30, availH = Height - 30;
            if (totalW <= 0 || totalH <= 0) { scale = 1f; offX = 15; offY = 15; return; }
            scale = Math.Min((float)availW / totalW, (float)availH / totalH);
            offX = 15 + (availW - (int)(totalW * scale)) / 2;
            offY = 15 + (availH - (int)(totalH * scale)) / 2;
        }

        /// <summary>计算 cover 裁切源矩形（保持比例、铺满目标）</summary>
        static Rectangle CoverRect(int iw, int ih, int tw, int th)
        {
            if (iw <= 0 || ih <= 0 || tw <= 0 || th <= 0) return new Rectangle(0, 0, iw, ih);
            float s = Math.Max((float)tw / iw, (float)th / ih);
            int cw = (int)(tw / s), ch = (int)(th / s);
            if (cw > iw) cw = iw;
            if (ch > ih) ch = ih;
            return new Rectangle((iw - cw) / 2, (ih - ch) / 2, cw, ch);
        }

        Rectangle NodeRect(Node n)
        {
            int minX = int.MaxValue, minY = int.MaxValue;
            foreach (Node m in Nodes) { if (m.X < minX) minX = m.X; if (n.Y < minY) minY = n.Y; }
            // 用全体最小值
            minX = int.MaxValue; minY = int.MaxValue;
            foreach (Node m in Nodes) { if (m.X < minX) minX = m.X; if (m.Y < minY) minY = m.Y; }
            return new Rectangle(
                offX + (int)((n.X - minX) * scale),
                offY + (int)((n.Y - minY) * scale),
                Math.Max(20, (int)(n.W * scale)),
                Math.Max(16, (int)(n.H * scale)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            if (Nodes.Count == 0)
            {
                g.DrawString("未检测到显示器", Font, Brushes.Gray, 10, 10);
                return;
            }
            ComputeScale();

            // 先画连线（显示拼接关系）
            using (Pen link = new Pen(Color.FromArgb(90, 140, 200), 1.5f))
            {
                for (int i = 0; i < Nodes.Count; i++)
                    for (int j = i + 1; j < Nodes.Count; j++)
                    {
                        Rectangle a = NodeRect(Nodes[i]), b = NodeRect(Nodes[j]);
                        bool touch = (a.Right == b.Left || a.Left == b.Right) && a.Bottom >= b.Top && a.Top <= b.Bottom
                                  || (a.Bottom == b.Top || a.Top == b.Bottom) && a.Right >= b.Left && a.Left <= b.Right;
                        if (touch)
                        {
                            g.DrawLine(link,
                                a.Left + a.Width / 2, a.Top + a.Height / 2,
                                b.Left + b.Width / 2, b.Top + b.Height / 2);
                        }
                    }
            }

            foreach (Node n in Nodes)
            {
                Rectangle r = NodeRect(n);
                if (r.Width < 4 || r.Height < 4) continue;

                bool hasThumb = (n.Thumb != null && n.Enabled);
                if (hasThumb)
                {
                    // ── 素材缩略图铺满屏幕矩形（cover 裁切，不变形）──
                    Rectangle src = CoverRect(n.Thumb.Width, n.Thumb.Height, r.Width, r.Height);
                    Rectangle oldClip = Rectangle.Round(g.ClipBounds);   // .NET 4.x 没有 ToRectangle()
                    g.SetClip(r);
                    try { g.DrawImage(n.Thumb, r, src, GraphicsUnit.Pixel); }
                    catch { }
                    g.SetClip(oldClip);
                    // 底部渐黑，保证白字可读
                    using (LinearGradientBrush sh = new LinearGradientBrush(
                            new Rectangle(r.X, r.Bottom - Math.Max(18, r.Height / 2), r.Width, Math.Max(18, r.Height / 2)),
                            Color.Transparent, Color.FromArgb(190, 0, 0, 0), 90f))
                        g.FillRectangle(sh, r.X, r.Bottom - Math.Max(18, r.Height / 2), r.Width, Math.Max(18, r.Height / 2));
                }
                else
                {
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(235, 238, 244)))
                        g.FillRectangle(br, r);
                }

                // 边框：选中=蓝色粗，否则淡灰
                Color bc = n.Selected ? Color.FromArgb(37, 99, 235) : Color.FromArgb(196, 208, 224);
                using (Pen pen = new Pen(bc, n.Selected ? 3f : 1.4f))
                    g.DrawRectangle(pen, r);

                // ── 文字：一律裁切到矩形内，窄矩形用短名 ──
                Rectangle oldClip2 = Rectangle.Round(g.ClipBounds);
                g.SetClip(Rectangle.Inflate(r, -1, -1));
                try
                {
                    // ── 标签一律用短名（D1/D2/D3），尽量不占缩略图 ──
                    string src2 = string.IsNullOrEmpty(n.Device) ? (n.Label ?? "") : n.Device;
                    int k2 = src2.LastIndexOf("DISPLAY");
                    string shortName = (k2 >= 0 && src2.Length > k2 + 7)
                        ? ("D" + src2.Substring(k2 + 7)) : (string.IsNullOrEmpty(n.Label) ? "?" : n.Label);
                    if (!string.IsNullOrEmpty(n.Group)) shortName += "·" + n.Group;

                    using (Font f = new Font(Font.FontFamily, 7.6f, FontStyle.Bold))
                    {
                        SizeF ls = g.MeasureString(shortName, f);
                        float ly = r.Bottom - ls.Height - 1;
                        if (ly < r.Y) ly = r.Y + 1;
                        if (hasThumb)
                            using (SolidBrush sb = new SolidBrush(Color.FromArgb(165, 0, 0, 0)))
                                g.FillRectangle(sb, r.X + 1, ly, Math.Min(ls.Width + 4, r.Width - 2), ls.Height);
                        using (SolidBrush tb = new SolidBrush(hasThumb ? Color.White : Color.FromArgb(51, 65, 85)))
                            g.DrawString(shortName, f, tb, r.X + 3, ly);
                    }
                }
                finally { g.SetClip(oldClip2); }

                if (n.Primary)
                {
                    using (Pen p = new Pen(Color.FromArgb(37, 99, 235), 1.8f))
                        g.DrawRectangle(p, Rectangle.Inflate(r, 2, 2));
                    using (Font f = new Font(Font.FontFamily, 7f, FontStyle.Bold))
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(37, 99, 235)))
                    {
                        string badge = "主屏";
                        SizeF bs = g.MeasureString(badge, f);
                        RectangleF br2 = new RectangleF(r.Right - bs.Width - 8, r.Y + 3, bs.Width + 6, bs.Height);
                        g.FillRectangle(bb, br2);
                        g.DrawString(badge, f, Brushes.White, br2.X + 3, br2.Y);
                    }
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Node hit = HitTest(e.Location);
            string dbg = "click at " + e.Location.X + "," + e.Location.Y + " btn=" + e.Button + " nodes=" + Nodes.Count;
            foreach (Node nn in Nodes)
            {
                Rectangle rr = NodeRect(nn);
                dbg += " | " + nn.Device + " rect=" + rr.X + "," + rr.Y + " " + rr.Width + "x" + rr.Height
                     + (rr.Contains(e.Location) ? " HIT" : "");
            }
            Dbg(dbg);
            if (hit == null)
            {
                foreach (Node n in Nodes) n.Selected = false;
                Invalidate();
                if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
                return;
            }
            if ((e.Button & MouseButtons.Left) == 0) return;

            if (!hit.Selected && (ModifierKeys & Keys.Shift) == 0)
            {
                foreach (Node n in Nodes) n.Selected = false;
            }
            hit.Selected = !hit.Selected;
            dragging = hit;
            dragStart = e.Location;
            dragOrigin.Clear();
            foreach (Node n in Nodes) dragOrigin[n] = new Point(n.X, n.Y);
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging == null || (e.Button & MouseButtons.Left) == 0) return;
            int dx = (int)((e.X - dragStart.X) / scale);
            int dy = (int)((e.Y - dragStart.Y) / scale);
            Point orig = dragOrigin[dragging];
            dragging.X = orig.X + dx;
            dragging.Y = orig.Y + dy;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging != null)
            {
                dragging = null;
                if (LayoutEdited != null) LayoutEdited(this, EventArgs.Empty);
            }
        }

        /// <summary>点击诊断：写到同一份日志，方便定位「布局图点不动」。</summary>
        static void Dbg(string msg)
        {
            try
            {
                string dir = MSS.MssLayout.Dir;
                File.AppendAllText(Path.Combine(dir, "lockshow.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " [mapui] " + msg + "\r\n");
            }
            catch { }
        }

        Node HitTest(Point p)
        {
            for (int i = Nodes.Count - 1; i >= 0; i--)
                if (NodeRect(Nodes[i]).Contains(p)) return Nodes[i];
            return null;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ComputeScale();
        }
    }
}
