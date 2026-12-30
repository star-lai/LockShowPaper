// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;

// 多屏风景屏保：每屏不同风景 + 时钟
public class ScenerySaver : Form
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int ht, uint f);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);

    // 素材目录由 config.json 的 sceneryDir 决定，留空 = <数据目录>\\scenery
    static readonly string[] FALLBACK = BuildFallback();

    static string[] BuildFallback()
    {
        string dir = MSS.AppConfig.SceneryDir;
        return new string[] {
            System.IO.Path.Combine(dir, "screen0.jpg"),
            System.IO.Path.Combine(dir, "screen1.jpg"),
            System.IO.Path.Combine(dir, "screen2.jpg"),
            System.IO.Path.Combine(dir, "screen3.jpg")
        };
    }

    public ScenerySaver()
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.TopMost = true;
        this.StartPosition = FormStartPosition.Manual;
        this.BackColor = Color.Black;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        foreach (Screen s in Screen.AllScreens)
        {
            Form f = new Form();
            f.FormBorderStyle = FormBorderStyle.None;
            f.ShowInTaskbar = false;
            f.TopMost = true;
            f.BackColor = Color.Black;
            f.StartPosition = FormStartPosition.Manual;
            f.Bounds = s.Bounds;
            string img = PickImage(s.DeviceName);
            string tag = s.DeviceName;
            f.Paint += delegate(object o, PaintEventArgs pe)
            {
                Rectangle r = f.ClientRectangle;
                if (img != null)
                {
                    try
                    {
                        using (Image im = Image.FromFile(img))
                        {
                            pe.Graphics.DrawImage(im, r);
                            using (SolidBrush sh = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                                pe.Graphics.FillRectangle(sh, new Rectangle(0, r.Height - 90, r.Width, 90));
                            using (Font ft = new Font("Consolas", 30f, FontStyle.Bold))
                            using (SolidBrush br = new SolidBrush(Color.White))
                                pe.Graphics.DrawString(DateTime.Now.ToString("HH:mm:ss"), ft, br, 30, r.Height - 65);
                            using (Font ft2 = new Font("Segoe UI", 14f))
                            using (SolidBrush br2 = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
                                pe.Graphics.DrawString(tag, ft2, br2, 30, r.Height - 30);
                        }
                    }
                    catch { }
                }
                else
                {
                    using (LinearGradientBrush br = new LinearGradientBrush(r, Color.DarkSlateBlue, Color.DarkOrange, 45f))
                        pe.Graphics.FillRectangle(br, r);
                    using (Font ft = new Font("Consolas", 24f, FontStyle.Bold))
                    using (SolidBrush br = new SolidBrush(Color.White))
                        pe.Graphics.DrawString("SCENERY " + tag, ft, br, 30, 40);
                }
            };
            f.Show();
            SetWindowPos(f.Handle, new IntPtr(-1), s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height, 0x0040 | 0x0010);
        }
    }

    static string PickImage(string dev)
    {
        int idx = 0;
        for (int i = 0; i < dev.Length; i++)
        {
            if (dev[i] >= '0' && dev[i] <= '9')
            {
                idx = (dev[i] - '0') - 1;
                break;
            }
        }
        if (idx < 0 || idx >= FALLBACK.Length) idx = 0;
        return System.IO.File.Exists(FALLBACK[idx]) ? FALLBACK[idx] : null;
    }
}

public class SceneryProgram
{
    [STAThread]
    public static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new ScenerySaver());
    }
}
