// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
// LockOverlay.cs — 锁屏覆盖层投放器（Winlogon 桌面）
//
// 原理（全部已实测验证）：
//  · 锁屏时，winlogon 会把桌面切到 Winlogon 安全桌面并启动 LogonUI
//  · 我们以 SYSTEM 身份在 Session 1 运行，OpenDesktop("Winlogon")
//    + SetThreadDesktop 切到该桌面，在上面建全屏窗口
//  · 窗口铺满每块屏，但主屏中央留出「解锁区」（不遮挡密码框）
//  · 解锁后（切回 Default 桌面）自动销毁窗口
//
// 启动方式（必须 SYSTEM + Session 1）：
//   计划任务 /ru SYSTEM → CreateProcessAsUser 不可靠
//   → 用 PsExec64.exe -s -i 1 -d <exe>
//   → 或计划任务 /ru SYSTEM /it（交互式）
//
// 编译：
//   csc /nologo /target:winexe /out:LockOverlay.exe LockOverlay.cs /reference:System.Drawing.dll

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

public static class LockOverlay
{
    // ---------- Win32: 桌面 / 窗口站 ----------
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenDesktop(string desktop, uint flags, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetThreadDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetProcessWindowStation(IntPtr hWinSta);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr OpenWindowStation(string name, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr hObj, int index, StringBuilder buf, int len, out int needed);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr GetProcessWindowStation();

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    static extern IntPtr GetThreadDesktop(uint threadId);

    // ---------- Win32: 窗口 ----------
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint exStyle, string cls, string title, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool ShowWindow(IntPtr hWnd, int cmd);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    // ---------- 权限 ----------
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool AdjustTokenPrivileges(IntPtr token, bool disable,
        ref TOKEN_PRIVILEGES newState, uint len, IntPtr prev, IntPtr ret);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool LookupPrivilegeValue(string sys, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr token);

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    public struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    const uint DESKTOP_ALL = 0x01FF;
    const uint WINSTA_ALL = 0x37F;
    const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    const uint TOKEN_QUERY = 0x0008;
    const uint SE_PRIVILEGE_ENABLED = 0x0002;

    const uint WS_POPUP = 0x80000000;
    const uint WS_VISIBLE = 0x10000000;
    const uint WS_EX_TOPMOST = 0x00000008;
    const uint WS_EX_TOOLWINDOW = 0x00000080;
    const uint WS_EX_NOACTIVATE = 0x08000000;
    const uint SWP_SHOWWINDOW = 0x0040;
    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOMOVE = 0x0002;
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    const uint SWP_NOACTIVATE = 0x0010;

    // ★ LockShow 改名后：优先用新目录，但若只有旧目录存在就沿用旧目录 ——
    //   绝不能因为改名把用户已经配好的 layout.json 和素材弄丢。
    static readonly string APP_DIR = ResolveDataDir();
    static readonly string LOGDIR = APP_DIR;
    static readonly string MEDIA_DIR = Path.Combine(APP_DIR, "scenery");

    static string ResolveDataDir()
    {
        if (MSS.AppConfig.DataDirOverride.Length > 0) return MSS.AppConfig.DataDirOverride;   // config.json 配置优先
        string neu = @"C:\ProgramData\LockShow";
        string oldDir = @"C:\ProgramData\MultiScreenSaver";
        try
        {
            if (Directory.Exists(neu)) return neu;
            if (Directory.Exists(oldDir) && File.Exists(Path.Combine(oldDir, "layout.json")))
                return oldDir;      // 旧目录有真实配置 → 原样沿用
        }
        catch { }
        return neu;
    }

    static List<IntPtr> _windows = new List<IntPtr>();
    static Dictionary<IntPtr, string> _deviceOf = new Dictionary<IntPtr, string>();
    static Dictionary<IntPtr, bool> _isPrimary = new Dictionary<IntPtr, bool>();
    static Dictionary<IntPtr, Image> _images = new Dictionary<IntPtr, Image>();
    // v1.3.1：_showClock 已删 —— 时钟一直默认关闭且该字段从未被读取（CS0414）

    // ★★★ 视频（帧序列）支持 ★★★
    //   约定：每屏一个视频 → ffmpeg 抽帧到 scenery\vid{N}\vid{N}_0001.jpg ...
    //   该屏有帧序列就播视频，否则退回静态 screen{N}.jpg
    static Dictionary<IntPtr, List<string>> _frames = new Dictionary<IntPtr, List<string>>();
    static Dictionary<IntPtr, int> _frameIdx = new Dictionary<IntPtr, int>();
    static Dictionary<IntPtr, Image> _frameCache = new Dictionary<IntPtr, Image>();
    static int _fps = 30;
    static bool _videoEnabled = true;

    // ★★★ 布局配置（layout.json，由 SettingsUI 编辑）★★★
    static string _layoutPath = null;
    static string LayoutPath
    {
        get
        {
            if (_layoutPath == null) _layoutPath = Path.Combine(APP_DIR, "layout.json");
            return _layoutPath;
        }
    }
    static Dictionary<string, LayoutScreen> _layout = new Dictionary<string, LayoutScreen>();
    static Dictionary<string, LayoutGroup> _groups = new Dictionary<string, LayoutGroup>();
    // v1.3.1：_layoutLoaded 已删 —— 只写不读的死标志（CS0414）

    public class LayoutScreen
    {
        public bool Enabled = true;
        public string Mode = "image";
        public string Source = "";
        public string Group = "";
        public int Fps = 30;
        public string Fit = "cover";
        public int OffX = int.MinValue;   // 用户在可视化里调整的 X 偏移
        public int OffY = int.MinValue;   // 用户在可视化里调整的 Y 偏移
        public int W = 0;                 // ★ 手动指定宽（0 = 用系统值）
        public int H = 0;                 // ★ 手动指定高（0 = 用系统值）
    }
    public class LayoutGroup
    {
        public List<string> Members = new List<string>();
        public string Mode = "image";
        public string Source = "";
        public int Fps = 30;
        public string Fit = "cover";
    }

    /// <summary>分组画布：组内所有屏的整体矩形 + 每屏在画布里的位置</summary>
    public class GroupCanvas
    {
        public int X, Y, W, H;                 // 整体矩形（物理像素）
        public Dictionary<string, Rectangle> Parts = new Dictionary<string, Rectangle>();
    }

    // ★★★ 性能关键：帧全量预加载到内存（避免每帧读盘卡顿）★★★
    //   Dictionary<hwnd, List<Image>>  ← 每屏一份完整的帧序列
    static Dictionary<IntPtr, List<Image>> _frameMem = new Dictionary<IntPtr, List<Image>>();
    // ★ 环形缓冲：只保留最近 N 帧，后台线程持续补帧（内存恒定，不爆）
    static int _ringSize = 24;              // 环形缓冲帧数（24 帧 @24fps = 1 秒余量）
    static Dictionary<IntPtr, int> _ringBase = new Dictionary<IntPtr, int>();  // 缓冲起始帧序号
    static Dictionary<IntPtr, int> _ringFill = new Dictionary<IntPtr, int>();  // 已填充数
    static Dictionary<IntPtr, string[]> _ringFiles = new Dictionary<IntPtr, string[]>();
    static Dictionary<IntPtr, int[]> _ringSizePx = new Dictionary<IntPtr, int[]>();
    // ★ 合并组：每屏在组画布中的裁切区 + 画布整体尺寸
    static Dictionary<IntPtr, Rectangle> _canvasPart = new Dictionary<IntPtr, Rectangle>();
    static Dictionary<IntPtr, Size> _canvasSize = new Dictionary<IntPtr, Size>();
    static Thread _prefetchThread;
    static volatile bool _prefetchRunning = false;

    // ★★★ 直连播放（免抽帧）：mode=file 时每个窗口一个 Media Foundation 解码器 ★★★
    /// <summary>★ 合并组共享表面：一组只有一个解码器 + 一块画布 DIB，各屏从中裁自己的部分</summary>
    class GroupSurface
    {
        public MSS.MfDecoder Dec;
        public IntPtr Bmp, DC, Bits, Old;
        public int W, H;
        public double Fps = 24;
        public long NextDue = 0;
    }
    static Dictionary<string, GroupSurface> _grpSurf = new Dictionary<string, GroupSurface>();
    static Dictionary<IntPtr, string> _hwndGroup = new Dictionary<IntPtr, string>();
    static HashSet<IntPtr> _dbgDrawn = new HashSet<IntPtr>();
    static HashSet<IntPtr> _dbgPresent = new HashSet<IntPtr>();   // 上屏诊断每窗口只打一次
    static Dictionary<IntPtr, long> _lastTopmost = new Dictionary<IntPtr, long>();  // TOPMOST 重抢限流
    static List<string> _enumLog = new List<string>();
    static string DevOf(IntPtr h) { string d; return _deviceOf.TryGetValue(h, out d) ? d : h.ToString(); }

    static Dictionary<IntPtr, MSS.MfDecoder> _mfDec = new Dictionary<IntPtr, MSS.MfDecoder>();
    static Dictionary<IntPtr, Bitmap> _mfFrame = new Dictionary<IntPtr, Bitmap>();
    static Dictionary<IntPtr, double> _mfFps = new Dictionary<IntPtr, double>();
    static Dictionary<IntPtr, long> _mfNextDue = new Dictionary<IntPtr, long>();
    static long _ringNextDue = 0;
    static readonly string[] VEXT = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv" };
    // ★ 双缓冲：每屏一个内存位图，画好后一次性 BitBlt 到窗口（减少安全桌面 GDI 调用）
    static Dictionary<IntPtr, Bitmap> _backBuf = new Dictionary<IntPtr, Bitmap>();
    static readonly object _ringLock = new object();   // ★ 环形缓冲锁（多线程访问 List 必须锁）
    static Dictionary<IntPtr, IntPtr> _backBmp = new Dictionary<IntPtr, IntPtr>();  // 缓存的 HBITMAP
    static Dictionary<IntPtr, Image> _lastDrawn = new Dictionary<IntPtr, Image>();  // 上一帧（下一轮释放）
    // ★ gdi32 P/Invoke（双缓冲用）
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hWnd);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    // ★ 真透明挖洞（主屏显示画面 + 露出登录框）
    // ★ 点击主屏才露出登录界面：子类化窗口收点击 + 消息循环 + 模拟点击唤醒 LogonUI
    delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    static extern IntPtr CallWindowProc(IntPtr prev, IntPtr hWnd, uint msg, IntPtr wp, IntPtr lp);
    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int x; public int y; }
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint rm);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X; public int Y; }
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hWnd, ref POINT p);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    // ★ z-order 诊断 + 抢层级
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowBand(IntPtr hWnd, IntPtr hwndInsertAfter, uint band);
    const uint ZBID_SYSTEM_TOOLS = 16;

    // ★ 外部 BitBlt 写窗口表面后，必须让重定向表面重新合成，否则屏幕不更新
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    const uint RDW_INVALIDATE = 0x0001, RDW_NOERASE = 0x0020, RDW_UPDATENOW = 0x0100;

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, IntPtr port, IntPtr initData);
    [DllImport("user32.dll")] static extern bool ValidateRect(IntPtr hWnd, IntPtr rect);
    const int VK_LBUTTON = 0x01;
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
    const int GWLP_WNDPROC = -4;
    const uint WM_LBUTTONDOWN = 0x0201;
    const uint WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014;

    [StructLayout(LayoutKind.Sequential)]
    struct PAINTSTRUCT
    {
        public IntPtr hdc; public bool fErase;
        public int rcPaint_left, rcPaint_top, rcPaint_right, rcPaint_bottom;
        public bool fRestore, fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }
    [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    const uint PM_REMOVE = 1;
    const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    static WndProcDelegate _wndProcDel;
    static Dictionary<IntPtr, IntPtr> _oldProc = new Dictionary<IntPtr, IntPtr>();
    static IntPtr _hwndPrimary = IntPtr.Zero;

    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr dst, IntPtr s1, IntPtr s2, int mode);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
    const int RGN_DIFF = 4;

    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr hdcD, int x, int y, int w, int h,
        IntPtr hdcS, int sx, int sy, int sw, int sh, int rop);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
    const int COLORONCOLOR = 3;
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);

    // ══════ 上屏诊断（2026-11-14）：DIB 有内容但屏幕黑 → 分清是没贴出去还是被遮挡 ══════
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr hdc, int x, int y);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);

    // ---------- v1.3.1 P0-4：会话状态（WTS + 输入桌面）----------
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseDesktop(IntPtr hDesktop);
    const uint DESKTOP_READOBJECTS = 0x0001;
    const int SRCCOPY = 0x00CC0020;

    // ══════════════════════════════════════════════════════════════════════
    //  v1.3.1 P0-4：内存从「硬上限自杀」改成【预算制】
    //   旧逻辑：WorkingSet 超 1.5GB → Environment.Exit(3)   ← 已【删除】
    //     问题：① 要吃到 1.5GB 才动作 ≈ 等于没有保护
    //           ② 用户看到的现象是"锁屏程序莫名消失"
    //   新逻辑：先按「分辨率 × 缓冲帧数」算预算，再决定每屏到底缓冲几帧。
    //     参考量级：2560×1440×4B = 14.1MB/帧 → 3 帧/屏 ≈ 42MB/屏；双屏 ≈ 84MB
    //               1920×1080×4B =  8.3MB/帧 → 24 帧/屏 = 199MB/屏 ← 旧配置就是这里爆的
    //     单帧都放不进该屏份额时 → 退化成 1 帧静态图（不缩小画布，避免破坏跨屏合并坐标）
    // ══════════════════════════════════════════════════════════════════════
    const long FRAME_BUDGET_BYTES = 256L * 1048576L;   // 全进程帧缓冲总预算
    const int FRAME_BUDGET_MAX_PER_SCREEN = 24;        // 每屏帧数上限（再多也没有流畅度收益）
    static readonly Dictionary<IntPtr, int> _ringCap = new Dictionary<IntPtr, int>();  // 每屏实际缓冲帧数
    static int _preloadWidth = 1280;   // 预加载时的帧宽（帧序列缺省尺寸时用）

    /// <summary>按预算算某屏允许的缓冲帧数，并落一行日志（可观测）</summary>
    static int PlanRingFrames(int w, int h)
    {
        int screens = 1;
        try { screens = Math.Max(1, Screen.AllScreens.Length); } catch { }
        long share = FRAME_BUDGET_BYTES / screens;                  // 每屏份额
        long per = (long)Math.Max(1, w) * Math.Max(1, h) * 4;       // 单帧字节（RGBA）
        int n = (int)(share / Math.Max(1, per));
        if (n < 1) n = 1;
        if (n > FRAME_BUDGET_MAX_PER_SCREEN) n = FRAME_BUDGET_MAX_PER_SCREEN;
        Log("[budget] " + w + "x" + h + " = " + (per / 1048576.0).ToString("F1") + "MB/帧 → "
            + n + " 帧/屏  (预算 " + (FRAME_BUDGET_BYTES / 1048576) + "MB ÷ " + screens
            + " 屏 = " + (share / 1048576) + "MB/屏, 实占 " + ((per * n) / 1048576) + "MB)"
            + (n <= 1 ? "  ★ 单帧已超份额 → 退化为 1 帧静态图" : ""));
        return n;
    }

    /// <summary>该屏的缓冲帧数上限（预算算过的值；没有则退回全局默认）</summary>
    static int RingCap(IntPtr hwnd)
    {
        int cap;
        if (_ringCap.TryGetValue(hwnd, out cap) && cap > 0) return cap;
        return _ringSize;
    }

    // ══════════════════════════════════════════════════════════════════════
    //  v1.3.1 P0-4：解锁后必须立刻停止解码/绘制
    //   根因：渲染线程在 BuildAll 之前就被 SetThreadDesktop 永久绑定到 Winlogon 桌面，
    //         所以 CurrentDesktopName() 永远返回 "Winlogon"，旧退出判据
    //         (cur != "Winlogon") 恒不成立 → 解锁后继续满负荷解码。
    //         实测未锁屏：CPU 31.6% / WS 900MB / 16fps 空转 / 13 小时 440 万帧。
    //   修法：任一信号确认【已解锁】就把渲染线程挂在 _decodeGate 上
    //         （无超时 WaitOne → 不解码、不绘制、不空转，CPU 归零）
    //     ① SystemEvents.SessionSwitch（主信号）
    //     ② WTSRegisterSessionNotification + WM_WTSSESSION_CHANGE（兜底，走窗口消息）
    //     ③ OpenInputDesktop 探针（决定进程启动时的初始状态）
    // ══════════════════════════════════════════════════════════════════════
    static readonly ManualResetEvent _decodeGate = new ManualResetEvent(true);  // 有信号 = 允许解码
    static volatile bool _sessionLocked = true;        // 我们认定的会话状态（true = 锁屏中）
    static volatile bool _sessionWatcherStarted = false;
    static IntPtr _wtsNotifyHwnd = IntPtr.Zero;
    static SessionWatchForm _watchForm;
    const int WM_WTSSESSION_CHANGE = 0x02B1;
    const int WTS_SESSION_LOCK = 0x7;
    const int WTS_SESSION_UNLOCK = 0x8;
    const int NOTIFY_FOR_THIS_SESSION = 0;

    // v1.3.1：_showClockOverride 已删 —— 声明后从未被读写（CS0414）
    // 主屏是否也画内容。false = 主屏留白给登录框（默认，安全）
    static bool _drawOnPrimary = false;
    static int _holeX = -1, _holeY = -1, _holeW = 0, _holeH = 0;   // 登录框挖洞区（-1/w=0 = 自动）
    static bool _holeApplied = false;
    static bool _holeOnClick = true;   // true=点主屏才露出登录界面；false=一开始就挖
    // ★ 主屏露出方式：0=挖洞(旧)；1=隐藏主屏覆盖层（默认，露出 LogonUI + Bing 锁屏图 + 密码框）
    static int _revealMode = 1;
    static int _revealClicks = 2;      // 需要点几次才露出（默认双击）
    static int _primaryClickCount = 0;
    static long _lastPrimaryClickMs = 0;
    static bool _primaryRevealed = false;
    static bool _mouseWasDown = false;   // 自己维护按下状态，不依赖系统边沿位
    const int SW_HIDE = 0;
    static int _lastSec = -1;
    static Mutex _singleInstance;
    static string _dumpDir = null;     // ★ --dump：画满 N 帧后把每屏后台缓冲存 PNG 后退出
    static int _dumpAt = 40;

    // ★★★ 必须有 [STAThread]：WinForms 的 OpenFileDialog / 剪贴板 / 拖放都依赖 shell COM，
    //      在 MTA 线程上 ShowDialog() 会永久阻塞 —— 表现就是「点选择素材，程序卡死」，
    //      不报错也不崩溃。这是 2026-11-14 用户实测卡死的根因。
    [STAThread]
    public static void Main(string[] args)
    {
        // ★★★ 2026-11-14：--ui/--uidump 需要 STA（OpenFileDialog 在 MTA 上会卡死），
        //     但 overlay / --dump / --shot 路径【绝不能】在 STA 主线程上切桌面：
        //     STA 线程上 Ole32 已建隐藏消息窗，SetThreadDesktop 必返回 170(ERROR_BUSY)。
        //     所以非 UI 模式一律丢到干净的 MTA 工作线程执行。
        bool needSta = false;
        foreach (string a in args)
            if (a == "--ui" || a == "/ui" || a == "--uidump" || a == "/uidump") needSta = true;
        if (!needSta)
        {
            System.Threading.Thread wt = new System.Threading.Thread(delegate () {
                try { MainBody(args); }
                catch (Exception ex)
                {
                    try { Log("!!! UNCAUGHT(worker): " + ex.GetType().FullName + ": " + ex.Message); } catch { }
                }
            });
            wt.SetApartmentState(System.Threading.ApartmentState.MTA);
            wt.IsBackground = false;
            wt.Start();
            wt.Join();
            return;
        }
        MainBody(args);
    }

    static void MainBody(string[] args)
    {
        // ★★★ 必须在创建任何窗口/取屏尺寸之前设置，否则 Screen.Bounds 返回缩放后的逻辑像素
        //     实测主屏 2560×1440 在 125% 缩放下被报成 2048×1152
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }   // PER_MONITOR_AWARE_V2

        // ★★★ v1.3.1 P0-1：锁屏禁用策略改走【受支持的注册表策略】★★★
        //   旧做法（takeown + icacls 改 LockApp 权限）已废弃，不再使用。
        //   这里给 mss.cmd 一个稳定入口，安装/还原只走这条路径。
        foreach (string a in args)
        {
            if (a == "--lockpolicy-apply") { Environment.ExitCode = MSS.NoLockScreen.Apply(); return; }
            if (a == "--lockpolicy-restore") { Environment.ExitCode = MSS.NoLockScreen.Restore(); return; }
            if (a == "--lockpolicy-status") { Environment.ExitCode = MSS.NoLockScreen.Status(); return; }
        }

        try
        {
            // ★ --ui：打开设置窗口（不投放到 Winlogon，直接在用户桌面显示）
            foreach (string a in args)
            {
                if (a == "--ui" || a == "/ui")
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new MSS.SettingsForm());
                    return;
                }
                // ★ 排障用：--uidump [输出文件] —— 导出设置窗口所有控件的真实坐标
                // ★ --uishot <路径>：窗口自己把自己画进 PNG。
                //   不依赖前台焦点，比外部截屏可靠（外部截屏会被 cmd 窗口挡住）。
                if (a == "--uishot" || a == "/uishot")
                {
                    int ui2 = Array.IndexOf(args, a);
                    string fp2 = (ui2 + 1 < args.Length && !args[ui2 + 1].StartsWith("--"))
                        ? args[ui2 + 1] : Path.Combine(APP_DIR, "ui_self.png");
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    MSS.SettingsForm sf2 = new MSS.SettingsForm();
                    sf2.Show();
                    for (int k = 0; k < 12; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(80); }
                    Bitmap bmp2 = new Bitmap(sf2.Width, sf2.Height);
                    sf2.DrawToBitmap(bmp2, new Rectangle(0, 0, sf2.Width, sf2.Height));
                    bmp2.Save(fp2, System.Drawing.Imaging.ImageFormat.Png);
                    bmp2.Dispose();
                    sf2.Close();
                    return;
                }
                if (a == "--uidump" || a == "/uidump")
                {
                    int ui = Array.IndexOf(args, a);
                    string fp = (ui + 1 < args.Length && !args[ui + 1].StartsWith("--"))
                        ? args[ui + 1] : Path.Combine(MSS.AppConfig.DebugOutputDir, "uidump.txt");
                    try
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        MSS.SettingsForm f = new MSS.SettingsForm();
                        f.CreateControl();
                        MSS.SettingsForm.DumpTree(f, fp);
                    }
                    catch (Exception ex)
                    {
                        try { File.WriteAllText(fp + ".err", ex.ToString()); } catch { }
                    }
                    return;
                }

                // ★ 验收用：--dump [输出目录] —— 画满 40 帧后把各屏后台缓冲存 PNG，然后退出
                if (a == "--dump" || a == "/dump")
                {
                    int di = Array.IndexOf(args, a);
                    _dumpDir = (di + 1 < args.Length && !args[di + 1].StartsWith("--"))
                        ? args[di + 1] : MSS.AppConfig.DebugOutputDir;
                    try { Directory.CreateDirectory(_dumpDir); } catch { }
                }

                // ★ 验收用：--shot [输出目录] —— 切到 Winlogon 桌面后截全屏（锁屏内容只能这样拍）
                if (a == "--shot" || a == "/shot")
                {
                    int idx = Array.IndexOf(args, a);
                    string outDir = (idx + 1 < args.Length && !args[idx + 1].StartsWith("--"))
                        ? args[idx + 1] : MSS.AppConfig.DebugOutputDir;
                    System.Text.StringBuilder diag = new System.Text.StringBuilder();
                    try
                    {
                        diag.AppendLine("session=" + Process.GetCurrentProcess().SessionId);
                        IntPtr wsS = OpenWindowStation("winsta0", false, 0x37F);
                        diag.AppendLine("winsta=" + wsS);
                        if (wsS != IntPtr.Zero) SetProcessWindowStation(wsS);
                        IntPtr dtS = OpenDesktop("Winlogon", 0, false, 0x01FF);
                        diag.AppendLine("desktop=" + dtS);
                        if (dtS != IntPtr.Zero) SetThreadDesktop(dtS);

                        Directory.CreateDirectory(outDir);
                        Screen[] all = Screen.AllScreens;
                        diag.AppendLine("screens=" + all.Length);
                        Rectangle vs = SystemInformation.VirtualScreen;
                        diag.AppendLine("virtual=" + vs.X + "," + vs.Y + "," + vs.Width + "x" + vs.Height);

                        int n = 0;
                        if (all.Length == 0)
                        {
                            // 兜底：整块虚拟屏当一张
                            try
                            {
                                using (Bitmap bmp = new Bitmap(vs.Width, vs.Height, PixelFormat.Format32bppRgb))
                                {
                                    using (Graphics g = Graphics.FromImage(bmp))
                                        g.CopyFromScreen(vs.X, vs.Y, 0, 0, vs.Size);
                                    bmp.Save(Path.Combine(outDir, "wshot_0.png"), ImageFormat.Png);
                                }
                                n = 1;
                            }
                            catch (Exception e2) { diag.AppendLine("fallback fail: " + e2.Message); }
                        }
                        foreach (Screen s in all)
                        {
                            Bitmap shot = null;
                            // ① 首选：纯 GDI 从桌面窗口 DC BitBlt（SYSTEM+Winlogon 桌面下可Work）
                            try { shot = GdiShot(s.Bounds); } catch (Exception e3) { diag.AppendLine("gdi fail: " + e3.Message); }
                            // ② 兜底：CopyFromScreen
                            if (shot == null)
                            {
                                try
                                {
                                    shot = new Bitmap(s.Bounds.Width, s.Bounds.Height, PixelFormat.Format32bppRgb);
                                    using (Graphics g = Graphics.FromImage(shot))
                                        g.CopyFromScreen(s.Bounds.X, s.Bounds.Y, 0, 0, s.Bounds.Size);
                                }
                                catch (Exception e4) { diag.AppendLine("cfs fail: " + e4.Message); shot = null; }
                            }
                            if (shot != null)
                            {
                                try { shot.Save(Path.Combine(outDir, "wshot_" + n + ".png"), ImageFormat.Png); n++; }
                                catch (Exception e5) { diag.AppendLine("save fail: " + e5.Message); }
                                finally { shot.Dispose(); }
                            }
                        }
                        diag.AppendLine("shots=" + n);
                    }
                    catch (Exception ex)
                    {
                        diag.AppendLine("EX: " + ex.Message);
                    }
                    try { File.WriteAllText(Path.Combine(outDir, "wshot_done.txt"), diag.ToString()); } catch { }
                    return;
                }
            }
            Run(args);
        }
        catch (Exception ex)
        {
            Log("!!! UNCAUGHT: " + ex.GetType().FullName + ": " + ex.Message);
            Log(ex.StackTrace ?? "");
        }
    }

    static void Run(string[] args)
    {
        Log("=== LockOverlay start ===");
        Log("PID=" + Process.GetCurrentProcess().Id + " Session=" + Process.GetCurrentProcess().SessionId);
        Log("USER=" + Environment.UserName + "@" + Environment.UserDomainName);
        Log("desktop=" + CurrentDesktopName());

        // 参数：--noclock 关闭时钟（v1.3.1：时钟早已默认关闭，此参数保留只为兼容旧脚本，
        //        无实际操作 —— 原 _showClock 字段只写不读，已删除）

        EnablePrivilege("SeTcbPrivilege");
        EnablePrivilege("SeIncreaseQuotaPrivilege");

        // 1) 切到 winsta0
        IntPtr ws = OpenWindowStation("winsta0", false, WINSTA_ALL);
        Log("OpenWindowStation(winsta0)=" + ws + " err=" + Marshal.GetLastWin32Error());
        if (ws != IntPtr.Zero)
        {
            SetProcessWindowStation(ws);
            Log("winsta now=" + CurrentWinstaName());
        }

        // ★★★ 单实例锁：防止重复启动（重复启动 = 两套窗口 + 双倍内存/CPU）
        try
        {
            bool createdNew;
            _singleInstance = new Mutex(true, "MSS_LockOverlay_SINGLE_2026", out createdNew);
            if (!createdNew)
            {
                Log("another instance already running → exit this one");
                return;
            }
        }
        catch (Exception exl) { Log("single-instance mutex FAILED: " + exl.Message); }

        // ★★★ v1.3.1 P0-4：会话监视必须在 BuildAll（= SetThreadDesktop 绑死 Winlogon）之前起来，
        //     并且用输入桌面探针决定【初始】闸门状态：
        //     锁屏中 → 开闸门；已解锁（比如人工起进程调试）→ 直接挂起，CPU 归零。
        StartSessionWatcher();
        _sessionLocked = ProbeSessionLocked();
        if (_sessionLocked) _decodeGate.Set(); else _decodeGate.Reset();
        Log("[session] 初始状态=" + (_sessionLocked ? "锁屏(解码开启)" : "已解锁(解码挂起)"));


        // 2) 切到 Winlogon 桌面
        IntPtr hDesk = OpenDesktop("Winlogon", 0, false, DESKTOP_ALL);
        Log("OpenDesktop('Winlogon')=" + hDesk + " err=" + Marshal.GetLastWin32Error());
        if (hDesk == IntPtr.Zero) { Log("FAIL: cannot open Winlogon desktop"); return; }
        if (!SetThreadDesktop(hDesk)) { Log("FAIL: SetThreadDesktop err=" + Marshal.GetLastWin32Error()); return; }
        Log("now on desktop=" + CurrentDesktopName());

        // 3) 每屏建窗
        //   ★ 主屏【不建窗】—— 让 LogonUI 登录界面完整显示，密码框可点击
        //     副屏才覆盖内容（需求：只在主屏登录，其余屏显示风景）
        BuildAll();

        // 4) 主循环：直连解码 / 帧序列按各自 fps 拉帧；静态屏按秒节流
        int tick = 0;
        Stopwatch sw = Stopwatch.StartNew();
        long lastStamp = LayoutStamp();
        long lastReloadMs = 0;

        while (true)
        {
            // ★★★ v1.3.1 P0-4：已解锁 → 立刻挂起（不解码、不绘制、不空转）★★★
            //   WaitOne 无超时 = 线程真正阻塞，CPU 归零；SessionLock 到达时由
            //   SessionSwitch / WM_WTSSESSION_CHANGE 把闸门 Set 回来。
            if (!_decodeGate.WaitOne(0))
            {
                sw.Stop();
                Log("[session] 渲染线程挂起（解锁）tick=" + tick);
                _decodeGate.WaitOne();
                // 恢复：重置全部时间基准，避免解锁期间累积的 due 造成一次性追帧
                sw = Stopwatch.StartNew();
                lastReloadMs = 0;
                lastStamp = LayoutStamp();
                foreach (IntPtr hz in new List<IntPtr>(_mfNextDue.Keys)) _mfNextDue[hz] = 0;
                foreach (var kz in new List<KeyValuePair<string, GroupSurface>>(_grpSurf))
                    if (kz.Value != null) kz.Value.NextDue = 0;
                _ringNextDue = 0;
                Log("[session] 渲染线程恢复（锁屏）tick=" + tick + " → 继续解码");
                continue;
            }

            // ★ 派发窗口消息（否则子类化的 WndProc 收不到鼠标点击）
            MSG m;
            int msgBudget = 20;   // ★ 限流：消息再多也不能饿死绘制
            while (msgBudget-- > 0 && PeekMessage(out m, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                // ★★★ 绝不 DispatchMessage ★★★
                //   一旦派发给窗口默认过程：STATIC 会擦背景(白)、反复 WM_PAINT，
                //   把我们 BitBlt 直写到窗口表面的画面盖掉 → 侧屏全黑/频闪。
                //   只在这里自己挑需要的消息用，其余全部丢弃。
                if (m.message == WM_LBUTTONDOWN && m.hwnd == _hwndPrimary && !_holeApplied && _holeOnClick)
                {
                    RECT pr; GetClientRect(_hwndPrimary, out pr);
                    Log("★ primary clicked (msg) → reveal login area");
                    ApplyHole(_hwndPrimary, pr.Right, pr.Bottom);
                    _holeApplied = true;
                    WakeLogonUI(_hwndPrimary, pr.Right, pr.Bottom);
                }
            }

            // ★ 兜底：不依赖消息，直接查左键状态（消息链路万一失效也能点出来）
            if (_hwndPrimary != IntPtr.Zero && !_primaryRevealed && _holeOnClick)
            {
                // ★★ 只调用一次 GetAsyncKeyState。
                //    重复调用会把 0x0001（自上次以来按过）这个边沿位清掉，
                //    之前就是因为先调一次判 0x8000、再调一次判 0x0001，永远拿不到边沿
                //    → 点击完全无反应。
                //    现在自己维护上一帧的按下状态，不依赖系统边沿位。
                short ks = GetAsyncKeyState(VK_LBUTTON);
                bool isDown = (ks & 0x8000) != 0;

                if (isDown && !_mouseWasDown)
                {
                    POINT cp; RECT pr;
                    if (GetCursorPos(out cp) && GetClientRect(_hwndPrimary, out pr))
                    {
                        POINT tl = new POINT(); ClientToScreen(_hwndPrimary, ref tl);
                        bool inside = (cp.X >= tl.X && cp.X < tl.X + pr.Right &&
                                       cp.Y >= tl.Y && cp.Y < tl.Y + pr.Bottom);
                        Log("mouse-down at " + cp.X + "," + cp.Y + " primaryRect=" + tl.X + "," + tl.Y
                            + " " + pr.Right + "x" + pr.Bottom + " inside=" + inside);
                        if (inside) OnPrimaryClick();
                    }
                }
                _mouseWasDown = isDown;
            }

            // ★★★ 热重载：layout.json 被改（UI 点「保存并应用」）→ 1 秒内自动重建 ★★★
            long st = LayoutStamp();
            if (st != 0 && st != lastStamp && sw.ElapsedMilliseconds - lastReloadMs > 1200)
            {
                lastStamp = st; lastReloadMs = sw.ElapsedMilliseconds;
                Log("=== layout.json changed → hot reload ===");
                _primaryRevealed = false; _primaryClickCount = 0; _lastPrimaryClickMs = 0;
                try { TearDownAll(); } catch (Exception ex) { Log("teardown fail: " + ex.Message); }
                try { BuildAll(); } catch (Exception ex) { Log("rebuild fail: " + ex.Message); }
                lastStamp = LayoutStamp();   // 重读后同步，避免重复触发
                Log("=== hot reload done, windows=" + _windows.Count + " ===");
            }

            bool hasVideo = (_frameMem.Count > 0) || (_mfDec.Count > 0) || (_grpSurf.Count > 0);
            if (hasVideo)
            {
                long now = sw.ElapsedMilliseconds;
                bool needDraw = false;

                // ── 帧序列屏（旧方案，兼容）──
                if (_frameMem.Count > 0 && now >= _ringNextDue)
                {
                    foreach (IntPtr h in new List<IntPtr>(_frameMem.Keys)) AdvanceRing(h);
                    double rf = _fps > 0 ? _fps : 18;
                    _ringNextDue = now + (long)Math.Max(1, 1000.0 / rf);
                    needDraw = true;
                }

                // ── 直连解码屏（★ 免抽帧，运行时读 mp4）──
                foreach (IntPtr h in new List<IntPtr>(_mfDec.Keys))
                {
                    long due;
                    if (!_mfNextDue.TryGetValue(h, out due)) due = 0;
                    if (now < due) continue;

                    MSS.MfDecoder dec = _mfDec[h];
                    // 确保 DIB 就绪，解码直接写进 DIB（无 Bitmap、无 GC、无额外拷贝）
                    IntPtr bits; int cw, ch;
                    if (_dibBits.TryGetValue(h, out bits) && _dibW.TryGetValue(h, out cw) && _dibH.TryGetValue(h, out ch))
                    {
                        bool ok = false;
                        try { ok = dec.ReadInto(bits, cw * 4); } catch (Exception ex) { Log("mf read fail: " + ex.Message); }
                        if (ok) needDraw = true;
                    }
                    double f = _mfFps.ContainsKey(h) ? _mfFps[h] : 24;
                    long step = (long)Math.Max(1, 1000.0 / f);
                    _mfNextDue[h] = (due == 0 || due < now - 1000 ? now : due) + step;
                }

                                // ── ★ 合并组共享解码：一组只解一次 ──
                foreach (var kv in new List<KeyValuePair<string, GroupSurface>>(_grpSurf))
                {
                    GroupSurface gs = kv.Value;
                    if (gs == null || gs.Dec == null) continue;
                    if (now < gs.NextDue) continue;
                    bool gok = false;
                    try { gok = gs.Dec.ReadInto(gs.Bits, gs.W * 4); }
                    catch (Exception ex) { Log("group read fail: " + ex.Message); }
                    if (gok) needDraw = true;
                    long gstep = (long)Math.Max(1, 1000.0 / Math.Max(1.0, gs.Fps));
                    gs.NextDue = (gs.NextDue == 0 || gs.NextDue < now - 1000 ? now : gs.NextDue) + gstep;
                }

if (needDraw) { DrawAll(); tick++; }
                Thread.Sleep(2);   // 别空转烧 CPU

                // ★ --dump：画满 N 帧就把各屏后台缓冲存图后退出（验收用）
                if (_dumpDir != null && tick >= _dumpAt)
                {
                    int k = 0;
                    foreach (IntPtr hw in _windows)
                    {
                        try
                        {
                            if (!_dibBits.ContainsKey(hw)) continue;
                            int dw = _dibW[hw], dh = _dibH[hw];
                            RECT crd = new RECT(); GetClientRect(hw, out crd);
                            int ww = crd.Right - crd.Left, wh = crd.Bottom - crd.Top;

                            using (Bitmap full = new Bitmap(dw, dh, dw * 4, PixelFormat.Format32bppRgb, _dibBits[hw]))
                            {
                                // ① DIB 原图（解码输出，含两侧待裁部分）
                                using (Bitmap c1 = new Bitmap(full)) c1.Save(Path.Combine(_dumpDir, "dump_" + k + ".png"), ImageFormat.Png);

                                // ② 上屏视角：按 CoverSrc 裁出窗口该显示的那块
                                Rectangle cs = new Rectangle(0, 0, dw, dh);
                                MSS.MfDecoder dcp;
                                if (_mfDec.TryGetValue(hw, out dcp) && dcp != null && dcp.CoverSrc.Width > 0
                                    && dcp.CoverSrc.Right <= dw && dcp.CoverSrc.Bottom <= dh)
                                    cs = dcp.CoverSrc;
                                using (Bitmap c2 = full.Clone(cs, full.PixelFormat))
                                    c2.Save(Path.Combine(_dumpDir, "crop_" + k + ".png"), ImageFormat.Png);

                                Log("dump " + k + ": dib=" + dw + "x" + dh + " client=" + ww + "x" + wh
                                    + " cover=" + cs.X + "," + cs.Y + "," + cs.Width + "x" + cs.Height);
                            }
                            k++;
                        }
                        catch (Exception ed) { Log("dump fail: " + ed.Message); }
                    }
                    Log("=== DUMP DONE (" + k + " screens) tick=" + tick + " ===");
                    Environment.Exit(0);
                }


                // ★★★ v1.3.1 P0-4：原来的「WS > 1.5GB → Environment.Exit(3)」自杀逻辑【已删除】。
                //   理由：① 要吃到 1.5GB 才动作 ≈ 没有保护
                //         ② 表现成"锁屏程序莫名消失"
                //   现在内存由 PlanRingFrames 在【建立缓冲之前】按预算算好（见 [budget] 日志），
                //   运行时这里只观测、只记日志，绝不杀进程。
                if ((tick & 0x3FF) == 0)
                {
                    long wsMem = 0;
                    try { using (Process me = Process.GetCurrentProcess()) wsMem = me.WorkingSet64; } catch { }
                    if (wsMem > FRAME_BUDGET_BYTES * 2)
                        Log("[budget] WARN WS=" + (wsMem / 1048576) + "MB 超预算 2 倍（只记录，不退出）");
                }
            }
            else
            {
                Thread.Sleep(500);
                tick++;
                int sec = DateTime.Now.Second;
                if (sec != _lastSec) { _lastSec = sec; DrawAll(); }
            }

            // 还在 Winlogon 桌面？（每 2 秒查一次，别每次帧都查）
            if (tick % (hasVideo ? 60 : 4) == 0)
            {
                string cur = CurrentDesktopName();
                if (cur != "Winlogon")
                {
                    Log("desktop changed to '" + cur + "' → unlocking, closing overlays");
                    break;
                }
                if (tick % 120 == 0) Log("tick " + tick + " alive, desktop=" + cur);
                if (!_didShot && tick >= 180) { _didShot = true; DeskShot("after"); }
            }

            foreach (IntPtr h in _windows)
            {
                if (!IsWindowVisible(h)) { Log("window " + h + " invisible → exiting"); return; }
            }
        }

        // 5) 清理
        _prefetchRunning = false;
        try { if (_prefetchThread != null) _prefetchThread.Join(500); } catch { }
        foreach (IntPtr h in _windows) { try { DestroyWindow(h); } catch { } }
        foreach (List<Image> l in _frameMem.Values)
        {
            if (l == null) continue;
            foreach (Image im in l) { try { im.Dispose(); } catch { } }
        }
        _frameMem.Clear();
        foreach (Bitmap b in _backBuf.Values) { try { b.Dispose(); } catch { } }
        _backBuf.Clear();
        try { if (_singleInstance != null) { _singleInstance.ReleaseMutex(); _singleInstance.Dispose(); } } catch { }
        foreach (IntPtr hw in new List<IntPtr>(_dibBits.Keys)) { try { ReleaseDib(hw); } catch { } }
        _backBmp.Clear(); _backBuf.Clear(); _lastDrawn.Clear();
        // ★ 释放直连解码器
        foreach (MSS.MfDecoder d in _mfDec.Values) { try { d.Dispose(); } catch { } }
        _mfDec.Clear();
        foreach (Bitmap fb in _mfFrame.Values) { try { fb.Dispose(); } catch { } }
        _mfFrame.Clear();
        _mfFps.Clear(); _mfNextDue.Clear();
        foreach (Image im2 in _lastDrawn.Values) { try { im2.Dispose(); } catch { } }
        _lastDrawn.Clear();
        GC.Collect();
        Log("=== LockOverlay done ===");
    }

    /// <summary>读一帧并按 cover 规则缩放成目标屏尺寸（绘制时 1:1 贴，零缩放开销）</summary>
    static Image LoadFrameScaled(string path, int tw, int th)
    {
        try
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read))
            using (Image tmp = Image.FromStream(fs))
            {
                if (tw <= 0 || th <= 0)
                {
                    tw = _preloadWidth;
                    th = (int)(tmp.Height * ((float)tw / tmp.Width));
                }
                float srcRatio = (float)tmp.Width / tmp.Height;
                float dstRatio = (float)tw / th;
                Rectangle src;
                if (srcRatio > dstRatio)
                {
                    int nw = (int)(tmp.Height * dstRatio);
                    src = new Rectangle((tmp.Width - nw) / 2, 0, nw, tmp.Height);
                }
                else
                {
                    int nh = (int)(tmp.Width / dstRatio);
                    src = new Rectangle(0, (tmp.Height - nh) / 2, tmp.Width, nh);
                }
                Bitmap result = new Bitmap(tw, th);
                using (Graphics gg = Graphics.FromImage(result))
                {
                    gg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    gg.DrawImage(tmp, new Rectangle(0, 0, tw, th), src, GraphicsUnit.Pixel);
                }
                return result;
            }
        }
        catch { return null; }
    }

    /// <summary>后台预取线程：持续把下一批帧塞进环形缓冲（内存恒定）</summary>
    static void PrefetchLoop()
    {
        while (_prefetchRunning)
        {
            // ★ v1.3.1 P0-4：解锁期间不许后台补帧（否则解码/缩放照样烧 CPU）
            if (!_decodeGate.WaitOne(0)) { Thread.Sleep(200); continue; }
            try
            {
                bool did = false;
                foreach (IntPtr h in new List<IntPtr>(_ringFiles.Keys))
                {
                    string[] files;
                    List<Image> buf;
                    if (!_ringFiles.TryGetValue(h, out files)) continue;
                    if (!_frameMem.TryGetValue(h, out buf)) continue;
                    if (files == null || buf == null || files.Length == 0) continue;

                    // ★ 缓冲没满 → 继续往后填（必须加锁 + 严格限长，否则内存爆）
                    bool need = false;
                    int cap = RingCap(h);
                    lock (_ringLock)
                    {
                        need = buf.Count < cap;
                    }
                    if (need)
                    {
                        int next;
                        lock (_ringLock) { next = (_ringBase[h] + buf.Count) % files.Length; }
                        int[] sz; _ringSizePx.TryGetValue(h, out sz);
                        Image im = LoadFrameScaled(files[next], sz == null ? 0 : sz[0], sz == null ? 0 : sz[1]);
                        if (im != null)
                        {
                            lock (_ringLock)
                            {
                                // ★ 双重检查：可能主线程已经消费过了
                                if (buf.Count < cap) { buf.Add(im); did = true; }
                                else { try { im.Dispose(); } catch { } }
                            }
                        }
                    }
                }
                if (!did) Thread.Sleep(60);
            }
            catch { Thread.Sleep(200); }
        }
    }

    /// <summary>主循环推进环形缓冲：消费掉第一帧，后台补上新的</summary>
    static void AdvanceRing(IntPtr h)
    {
        // ★★ 全程 TryGetValue：主循环/预取/热重载并发时字典可能已无此 hwnd，
        //    以前 _lastDrawn[h] 一旦缺键就抛 KeyNotFoundException → 进程整只崩掉
        List<Image> buf;
        string[] files;
        if (!_frameMem.TryGetValue(h, out buf) || buf == null) return;
        if (!_ringFiles.TryGetValue(h, out files) || files == null || files.Length == 0) return;
        Image removed = null;
        lock (_ringLock)
        {
            if (buf.Count == 0) return;
            int b;
            _ringBase.TryGetValue(h, out b);
            _ringBase[h] = (b + 1) % files.Length;
            removed = buf[0];
            // ★ 只移除引用，不 Dispose —— DrawAll 下一帧才画新队首
            //   ★★ Dispose 必须在 DrawAll 之后做（否则画到已释放的图）
            buf.RemoveAt(0);
        }
        // ★★ 释放【上一帧】的图（上一帧已经在本轮 DrawAll 里画完了）
        Image old = null;
        _lastDrawn.TryGetValue(h, out old);
        if (old != null) { try { old.Dispose(); } catch { } }
        _lastDrawn[h] = removed;
    }

    /// <summary>取当前帧（带 LRU 式缓存：只留最近一帧，读盘失败则回退）</summary>
    static Image GetFrame(IntPtr h, string path)
    {
        try
        {
            if (_frameCache.ContainsKey(h))
            {
                Image old = _frameCache[h];
                old.Dispose();
                _frameCache.Remove(h);
            }
            Image im;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read))
            using (Image tmp = Image.FromStream(fs))
            {
                im = new Bitmap(tmp);
            }
            _frameCache[h] = im;
            return im;
        }
        catch (Exception ex)
        {
            Log("  GetFrame fail: " + ex.Message);
            return null;
        }
    }


    // ══════ 桌面快照（画完之后拍，才能看出 overlay 有没有真的上屏）══════
    static void DeskShot(string tag)
    {
        try
        {
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77);
            int vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            if (vw <= 0 || vh <= 0) return;
            using (Bitmap bmp = new Bitmap(vw, vh))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(vx, vy, 0, 0, new Size(vw, vh));
                string shot = Path.Combine(APP_DIR, "desktop_" + tag + "_" + DateTime.Now.ToString("HHmmss") + ".png");
                bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
                Log("DESKSHOT " + shot + " " + vw + "x" + vh);
            }
        }
        catch (Exception ex) { Log("DESKSHOT fail: " + ex.Message); }
    }

    static bool _didShot = false;
    static void DrawAll()
    {
        foreach (IntPtr h in _windows)
        {
            try
            {
                RECT cr = new RECT();
                GetClientRect(h, out cr);
                int w = cr.Right - cr.Left, hgt = cr.Bottom - cr.Top;
                if (w <= 0 || hgt <= 0) continue;
                bool paintedDirect = false;   // ★ 帧序列/静态图直接写窗口表面（和 file 路径一致）
                MSS.MfDecoder dec;
                // ★★ 合并组窗口：从组共享画布 DIB 裁自己那块直接上屏
                string gname;
                if (_hwndGroup.TryGetValue(h, out gname))
                {
                    GroupSurface gs;
                    if (_grpSurf.TryGetValue(gname, out gs) && gs != null && gs.Dec != null)
                    {
                        Rectangle part;
                        if (!_canvasPart.TryGetValue(h, out part) || part.Width <= 0)
                        {
                            if (_dbgDrawn.Add(h))
                                Log("  [SKIP] " + DevOf(h) + " 没有 canvasPart → 不画（黑屏）");
                            continue;
                        }
                        Rectangle cs = gs.Dec.CoverSrc;
                        int sx = cs.X + part.X, sy = cs.Y + part.Y;
                        if (_dbgDrawn.Add(h))
                            Log("  [DRAW] " + DevOf(h) + " win=" + w + "x" + hgt
                                + " part=" + part.X + "," + part.Y + "," + part.Width + "x" + part.Height
                                + " cover=" + cs.X + "," + cs.Y + "," + cs.Width + "x" + cs.Height
                                + " gs=" + gs.W + "x" + gs.H + " → src=" + sx + "," + sy);
                        if (sx >= 0 && sy >= 0 && sx + part.Width <= gs.W && sy + part.Height <= gs.H)
                        {
                            IntPtr wdc = GetDC(h);
                            if (wdc != IntPtr.Zero)
                            {
                                SetStretchBltMode(wdc, COLORONCOLOR);
                                StretchBlt(wdc, 0, 0, w, hgt, gs.DC, sx, sy, part.Width, part.Height, SRCCOPY);
                                ReleaseDC(h, wdc);
                            }
                            continue;
                        }
                        Log("  [OOB!] " + DevOf(h) + " 源矩形越界 sx=" + sx + " sy=" + sy
                            + " w=" + part.Width + " h=" + part.Height + " gs=" + gs.W + "x" + gs.H);
                    }
                    else Log("  [NOGS] " + DevOf(h) + " 组表面缺失");
                }

                bool isFile = _mfDec.TryGetValue(h, out dec) && dec != null;

                // ★★ DIB 尺寸必须等于「解码输出尺寸」，不能等于窗口尺寸
                //    （解码按 1600×900 写入，若 DIB 建成 1440×900 就会行错位 + 右边留黑）
                if (isFile) { if (!EnsureDib(h, dec.Width, dec.Height)) continue; }
                else { if (!EnsureDib(h, w, hgt)) continue; }

                int srcX = 0, srcY = 0, srcW = 0, srcH = 0;
                bool useSrcRect = false;

                if (isFile)
                {
                    Rectangle cs = dec.CoverSrc;
                    if (cs.Width > 0 && cs.Height > 0)
                    {
                        srcX = cs.X; srcY = cs.Y; srcW = cs.Width; srcH = cs.Height;
                        useSrcRect = true;
                        // 合并组：再按本屏在画布中的位置偏移
                        Rectangle part;
                        if (_canvasPart.TryGetValue(h, out part) && part.Width > 0
                            && srcX + part.X + part.Width <= dec.Width
                            && srcY + part.Y + part.Height <= dec.Height)
                        {
                            srcX += part.X; srcY += part.Y; srcW = part.Width; srcH = part.Height;
                        }
                    }
                }
                else
                {
                    // ★ 静态图 / 帧序列 / 纯色：用 GDI+ 画进 DIB（不经过 HBITMAP 快照）
                    Image im = null;
                    if (_frameMem.ContainsKey(h))
                    {
                        List<Image> mem = _frameMem[h];
                        lock (_ringLock) { if (mem.Count > 0) im = mem[0]; }
                    }
                    if (im == null && _images.ContainsKey(h)) im = _images[h];

                    // 画进内存 DIB（GDI+ 画内存 DC 是安全的），最后用纯 GDI BitBlt 上屏
                    IntPtr dcDraw = _dibDC[h];
                    bool directPaint = false;
                    using (Graphics g = Graphics.FromHdc(dcDraw))
                    {
                        g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                        g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;

                        Rectangle part;
                        bool hasPart = _canvasPart.TryGetValue(h, out part) && part.Width > 0;
                        Size csz;
                        bool hasCanvas = _canvasSize.TryGetValue(h, out csz) && csz.Width > 0 && csz.Height > 0;

                        if (im != null)
                        {
                            if (hasPart && hasCanvas)
                            {
                                // ★★ 合并组 + 帧序列：帧图是【单屏】尺寸，画布是【多屏】尺寸。
                                //    不能直接按 part 去裁帧图（第二块屏必然越界 → 全黑）。
                                //    正确做法：先把整帧 cover 映射到画布，再从映射结果里取 part。
                                float s = Math.Max((float)csz.Width / im.Width, (float)csz.Height / im.Height);
                                float sw = im.Width * s, sh = im.Height * s;
                                float ox = (sw - csz.Width) / 2f, oy = (sh - csz.Height) / 2f;
                                float fx = (part.X + ox) / s, fy = (part.Y + oy) / s;
                                float fw = part.Width / s, fh = part.Height / s;

                                // 夹到帧图范围内，避免越界
                                if (fx < 0) { fw += fx; fx = 0; }
                                if (fy < 0) { fh += fy; fy = 0; }
                                if (fx + fw > im.Width) fw = im.Width - fx;
                                if (fy + fh > im.Height) fh = im.Height - fy;

                                if (fw > 0.5f && fh > 0.5f)
                                {
                                    if (!_dbgDrawn.Contains(h))
                                    {
                                        _dbgDrawn.Add(h);
                                        Log("  [DRAW-RING] " + DevOf(h) + " img=" + im.Width + "x" + im.Height
                                            + " canvas=" + csz.Width + "x" + csz.Height + " part=" + part.X + "," + part.Y
                                            + " → srcf=" + fx.ToString("F1") + "," + fy.ToString("F1")
                                            + " " + fw.ToString("F1") + "x" + fh.ToString("F1"));
                                    }
                                    g.DrawImage(im, new Rectangle(0, 0, w, hgt), fx, fy, fw, fh, GraphicsUnit.Pixel);
                                }
                                else
                                {
                                    g.DrawImage(im, new Rectangle(0, 0, w, hgt), 0, 0, im.Width, im.Height, GraphicsUnit.Pixel);
                                }
                            }
                            else
                            {
                                Rectangle src = new Rectangle(0, 0, im.Width, im.Height);
                                if (src.Width == w && src.Height == hgt) g.DrawImage(im, 0, 0, src, GraphicsUnit.Pixel);
                                else g.DrawImage(im, new Rectangle(0, 0, w, hgt), src, GraphicsUnit.Pixel);
                            }
                        }
                        else
                        {
                            g.Clear(Color.Black);
                        }
                    }
                    if (directPaint) ReleaseDC(h, dcDraw);   // 释放提前拿的窗口 DC
                }

                // ★ 已直接画到窗口表面的，不再走 DIB 上屏（否则会用旧内容盖掉）
                if (paintedDirect) continue;

                // ★ 一次性贴到窗口
                IntPtr hdc = GetDC(h);
                if (hdc == IntPtr.Zero)
                {
                    if (_dbgPresent.Add(h))
                        Log("  [PRESENT-FAIL] " + DevOf(h) + " GetDC 返回 0 err=" + Marshal.GetLastWin32Error());
                    continue;
                }
                try
                {
                    // ★★ 不再抢 TOPMOST：SetWindowPos 会触发窗口重绘，而消息循环不派发
                    //    → 重绘没人处理 → 窗口内容被清空 → 侧屏全黑（实测）
                    
                    SetStretchBltMode(hdc, COLORONCOLOR);
                    bool bltOk = useSrcRect
                        ? StretchBlt(hdc, 0, 0, w, hgt, _dibDC[h], srcX, srcY, srcW, srcH, SRCCOPY)
                        : BitBlt(hdc, 0, 0, w, hgt, _dibDC[h], srcX, srcY, SRCCOPY);


                    if (_dbgPresent.Add(h))
                    {
                        int bltErr = Marshal.GetLastWin32Error();
                        uint dibPx = GetPixel(_dibDC[h], w / 2, hgt / 2);
                        RECT wr; GetWindowRect(h, out wr);
                        POINT cp; cp.X = (wr.Left + wr.Right) / 2; cp.Y = (wr.Top + wr.Bottom) / 2;
                        IntPtr under = WindowFromPoint(cp);
                        StringBuilder cn = new StringBuilder(128);
                        if (under != IntPtr.Zero) GetClassName(under, cn, cn.Capacity);
                        Log("  [ONTOP] " + DevOf(h) + " underHwnd=" + under + " class=" + cn.ToString());
                        Log("  [PRESENT] " + DevOf(h) + " blt=" + bltOk + " err=" + bltErr
                            + " mode=" + (useSrcRect ? "stretch" : "blt")
                            + " win=" + wr.Left + "," + wr.Top + " " + (wr.Right - wr.Left) + "x" + (wr.Bottom - wr.Top)
                            + " vis=" + IsWindowVisible(h) + " onTop=" + (under == h)
                            + " dib=" + w + "x" + hgt + " dibPx=" + dibPx.ToString("X8"));

                        // ★★ 桌面 DC 取样：GetDC(NULL) 拿到的是本桌面合成后的真实画面。
                        //    这里非黑 = 用户真的看得见；黑而 DIB 非黑 = 还是没上屏。
                        // ★ 按【该显示器】建 DC 取样。GetDC(NULL) 只覆盖主屏，
                        //   副屏坐标会返回 CLR_INVALID(0xFFFFFFFF)，之前那个"白色"其实是取样失败。
                        IntPtr sdc = CreateDC(null, DevOf(h), IntPtr.Zero, IntPtr.Zero);
                        if (sdc != IntPtr.Zero)
                        {
                            int sw2 = wr.Right - wr.Left, sh2 = wr.Bottom - wr.Top;
                            uint sp1 = GetPixel(sdc, sw2 / 2, sh2 / 2);
                            uint sp2 = GetPixel(sdc, 40, 40);
                            uint sp3 = GetPixel(sdc, sw2 - 40, sh2 - 40);
                            DeleteDC(sdc);
                            bool fail = (sp1 == 0xFFFFFFFF && sp2 == 0xFFFFFFFF && sp3 == 0xFFFFFFFF);
                            Log("  [SCREEN] " + DevOf(h) + " px=" + sp1.ToString("X8") + "/" + sp2.ToString("X8") + "/" + sp3.ToString("X8")
                                + (fail ? " → 取样失败(CLR_INVALID)" : (sp1 == 0 && sp2 == 0 && sp3 == 0 ? " → 屏幕黑（没上屏）" : " → 屏幕有画面")));
                        }

                        // ★ 上屏回读：从窗口 DC 反向拷 64×64 回内存，判断到底画没画到屏幕
                        IntPtr mdc = CreateCompatibleDC(hdc);
                        if (mdc != IntPtr.Zero)
                        {
                            IntPtr bmp = CreateCompatibleBitmap(hdc, 64, 64);
                            IntPtr oldbmp = SelectObject(mdc, bmp);
                            int bx = Math.Max(0, w / 2 - 32), by = Math.Max(0, hgt / 2 - 32);
                            bool rb = BitBlt(mdc, 0, 0, 64, 64, hdc, bx, by, SRCCOPY);
                            uint r1 = GetPixel(mdc, 4, 4), r2 = GetPixel(mdc, 32, 32), r3 = GetPixel(mdc, 60, 60);
                            Log("  [READBACK] " + DevOf(h) + " ok=" + rb
                                + " px=" + r1.ToString("X8") + "/" + r2.ToString("X8") + "/" + r3.ToString("X8")
                                + ((rb && r1 == 0 && r2 == 0 && r3 == 0) ? " → 屏幕确实全黑" : " → 屏幕有像素"));
                            SelectObject(mdc, oldbmp); DeleteObject(bmp); DeleteDC(mdc);
                        }
                    }
                    InvalidateRect(h, IntPtr.Zero, false);   // 触发 WM_PAINT → DWM 合成
                }
                finally { ReleaseDC(h, hdc); }
            }
            catch (Exception ex) { Log("draw fail: " + ex.Message); }
        }
    }

    static bool IsUnlocked()
    {
        // 简单策略：锁屏 8 秒后才挖洞，给 LogonUI 时间画密码框
        return _startTime.AddSeconds(8) < DateTime.Now;
    }
    static DateTime _startTime = DateTime.Now;

    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    static string PickImage(string dev)
    {
        int idx = 0;
        for (int i = 0; i < dev.Length; i++)
        {
            if (dev[i] >= '0' && dev[i] <= '9') { idx = (dev[i] - '0') - 1; break; }
        }
        if (idx < 0 || idx > 3) idx = 0;
        string p = Path.Combine(MEDIA_DIR, "screen" + idx + ".jpg");
        return File.Exists(p) ? p : null;
    }

    /// <summary>设备名 → 屏序号（\\.\DISPLAY1 → 0, DISPLAY2 → 1 ...）</summary>
    static int ScreenIndex(string deviceName)
    {
        try
        {
            int i = deviceName.ToUpperInvariant().LastIndexOf("DISPLAY");
            if (i < 0) return 0;
            int n = 0;
            for (int k = i + 7; k < deviceName.Length; k++)
            {
                if (deviceName[k] >= '0' && deviceName[k] <= '9') n = n * 10 + (deviceName[k] - '0');
                else break;
            }
            return n - 1;
        }
        catch { return 0; }
    }

    /// <summary>读 layout.json（缺失则用默认推断）</summary>
    /// <summary>按 layout.json 建窗 + 加载素材。可重复调用（热重载用）</summary>
    static void BuildAll()
    {
        LoadLayout();

        // ★★★ 帧序列（video）模式已废弃：实测在 Winlogon 锁屏桌面上显示不出来。
        //     老配置一律自动迁移到 file，并把 source 里的目录名匹配到已转好的 mp4。
        foreach (var kv in _layout)
        {
            if (kv.Value != null && kv.Value.Mode == "video")
            {
                string oldSrc = kv.Value.Source;
                kv.Value.Mode = "file";
                kv.Value.Source = MigrateSceneSource(oldSrc);
                Log("  [MIGRATE] " + kv.Key + " video → file：source " + oldSrc + " → " + kv.Value.Source);
            }
        }
        foreach (var kv in _groups)
        {
            if (kv.Value != null && kv.Value.Mode == "video")
            {
                string oldSrc = kv.Value.Source;
                kv.Value.Mode = "file";
                kv.Value.Source = MigrateSceneSource(oldSrc);
                Log("  [MIGRATE] group " + kv.Key + " video → file：source " + oldSrc + " → " + kv.Value.Source);
            }
        }

        // ══════ 会话几何自查（2026-11-14）：Session 1 的桌面尺寸可能和交互会话不同，
        //        窗口按交互会话的坐标建出去 → 落在桌面外 → 屏幕全黑 ══════
        Log("GEOM screen=" + GetSystemMetrics(0) + "x" + GetSystemMetrics(1)
            + " virtual=" + GetSystemMetrics(76) + "," + GetSystemMetrics(77)
            + " " + GetSystemMetrics(78) + "x" + GetSystemMetrics(79));
        foreach (Screen sc in Screen.AllScreens)
            Log("GEOM monitor " + sc.DeviceName + " " + sc.Bounds.X + "," + sc.Bounds.Y
                + " " + sc.Bounds.Width + "x" + sc.Bounds.Height + " primary=" + sc.Primary);

        // 枚举当前桌面上的可见窗口，确认我们自己建的窗口到底在不在这个桌面上
        _enumLog.Clear();
        EnumWindows(delegate(IntPtr wh, IntPtr lp)
        {
            if (!IsWindowVisible(wh)) return true;
            RECT r; GetWindowRect(wh, out r);
            StringBuilder c2 = new StringBuilder(128);
            GetClassName(wh, c2, c2.Capacity);
            int ex = GetWindowLong(wh, -20);
            if (_enumLog.Count < 24)
                Log("ENUM hwnd=" + wh + " class=" + c2.ToString() + " rect=" + r.Left + "," + r.Top
                    + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top) + " ex=0x" + ex.ToString("X"));
            return true;
        }, IntPtr.Zero);
        Log("ENUM total logged=" + _enumLog.Count);

        foreach (Screen s in Screen.AllScreens)
        {
            // ★ 读配置决定这一屏要不要显示
            LayoutScreen cfg = CfgFor(s.DeviceName);
            if (cfg == null) { Log("no config for " + s.DeviceName + " → skip"); continue; }
            if (!cfg.Enabled || cfg.Mode == "none")
            {
                Log("skip " + s.DeviceName + " (mode=" + cfg.Mode + ", keep LogonUI visible for unlock)");
                continue;
            }
            // ★ 主屏默认不建窗（登录界面完整显示）；只有配置里 drawOnPrimary=true 才画，
            //   且画的时候必须给窗口挖洞，否则会盖住密码框 → 点哪里都进不去登录界面
            if (s.Primary && !_drawOnPrimary)
            {
                Log("skip primary " + s.DeviceName + " (keep LogonUI visible for unlock)");
                continue;
            }
            // 该屏的素材来源：分组优先
            string src = cfg.Source;
            int srcIdx = ScreenIndex(s.DeviceName);
            if (!string.IsNullOrEmpty(cfg.Group))
            {
                // 合并组：用组内第一块屏的素材
                LayoutGroup g = _groups[cfg.Group];
                if (g != null && g.Members.Count > 0) srcIdx = ScreenIndex(g.Members[0]);
            }
            IntPtr hwnd = CreateWindowEx(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                "STATIC", "MSS LockOverlay " + s.DeviceName,
                WS_POPUP | WS_VISIBLE,
                s.Bounds.X, s.Bounds.Y, SizeOf(s.DeviceName, s).Width, SizeOf(s.DeviceName, s).Height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Log("CreateWindowEx " + s.DeviceName + " hwnd=" + hwnd + " err=" + Marshal.GetLastWin32Error());
            if (hwnd == IntPtr.Zero) continue;

            _windows.Add(hwnd);
            _deviceOf[hwnd] = s.DeviceName;
            _isPrimary[hwnd] = s.Primary;

            // ★ 子类化：让窗口能收到鼠标点击（主屏点了才露出登录界面）
            try
            {
                // ★ 尝试把窗口提到 ZBID_SYSTEM_TOOLS 层（锁屏之上）
                try
                {
                    bool bandOk = SetWindowBand(hwnd, IntPtr.Zero, ZBID_SYSTEM_TOOLS);
                    if (!bandOk) Log("  SetWindowBand fail err=" + Marshal.GetLastWin32Error() + " " + s.DeviceName);
                }
                catch { }

                if (_wndProcDel == null) _wndProcDel = MssWndProc;
                IntPtr prev = SetWindowLongPtr(hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_wndProcDel));
                if (prev != IntPtr.Zero) _oldProc[hwnd] = prev;
            }
            catch (Exception ex) { Log("subclass fail: " + ex.Message); }

            // ★★★ 直连播放（免抽帧）：mode=file → 运行时解 mp4，换视频只改路径 ★★★
            if (cfg.Mode == "file")
            {
                Size szCfg = SizeOf(s.DeviceName, s);
                int dw = szCfg.Width, dh = szCfg.Height;
                bool isGroup = !string.IsNullOrEmpty(cfg.Group) && _groups.ContainsKey(cfg.Group);
                if (isGroup)
                {
                    GroupCanvas gc = BuildCanvas(_groups[cfg.Group]);
                    if (gc.W > 0 && gc.H > 0)
                    {
                        dw = gc.W; dh = gc.H;
                        _canvasSize[hwnd] = new Size(gc.W, gc.H);
                        if (gc.Parts.ContainsKey(s.DeviceName))
                            _canvasPart[hwnd] = gc.Parts[s.DeviceName];
                    }
                }
                string vpath = ResolveVideoPath(src);

                // ★★ 合并组：一组只解一次 → 一份解码器 + 一块画布 DIB，各屏裁自己的部分
                if (isGroup && vpath != null)
                {
                    if (EnsureGroupSurface(cfg.Group, vpath, dw, dh) != null)
                    {
                        _hwndGroup[hwnd] = cfg.Group;
                        Log("  window " + s.DeviceName + " → group surface " + cfg.Group);
                    }
                    else Log("  GROUP bind FAILED for " + s.DeviceName);
                }

                if (vpath != null && !_hwndGroup.ContainsKey(hwnd))
                {
                    MSS.MfDecoder dec = new MSS.MfDecoder();
                    MSS.MfDecoder.LogHook = Log;   // 静态成员
                    if (dec.Open(vpath, dw, dh))
                    {
                        _mfDec[hwnd] = dec;
                        _mfFps[hwnd] = dec.Fps > 0 ? dec.Fps : 24;
                        _mfNextDue[hwnd] = 0;
                        EnsureDib(hwnd, dec.Width, dec.Height);   // ★ 解码目标 DIB
                        Log("  FILE mode OK: " + Path.GetFileName(vpath)
                            + " decode=" + dec.Width + "x" + dec.Height
                            + " cover=" + dec.CoverSrc.X + "," + dec.CoverSrc.Y
                            + "," + dec.CoverSrc.Width + "x" + dec.CoverSrc.Height
                            + " fps=" + dec.Fps.ToString("F2"));
                    }
                    else Log("  FILE mode FAILED: " + dec.LastError);
                }
                else if (vpath == null) Log("  FILE mode: video NOT FOUND, source=" + src);
                // 不建环形缓冲，直接进绘制
            }

            // ★ 兼容：video → 帧序列（旧方案）；image → 静态图；solid → 纯色
            int screenIdx = srcIdx;
            List<string> frames = null;
            if (cfg.Mode == "video")
            {
                // source 形如 "vid2" → 目录 scenery\vid2
                string vdir = Path.Combine(MEDIA_DIR, src);
                if (Directory.Exists(vdir))
                {
                    string[] raw = Directory.GetFiles(vdir, "*.jpg");
                    if (raw.Length > 0)
                    {
                        Array.Sort(raw, new Comparison<string>(FrameCmp));
                        frames = new List<string>(raw);
                    }
                }
            }
            if (frames != null && frames.Count > 0)
            {
                // ★ 安全桌面绘制开销大，实测 30fps 跑不满（CPU 100% 但只有 7fps）
                //   → 目标帧率压到 18，肉眼看足够流畅
                _fps = cfg.Fps > 0 ? Math.Min(cfg.Fps, 18) : 18;
                _frames[hwnd] = frames;
                _frameIdx[hwnd] = 0;
                Log("  VIDEO mode: " + frames.Count + " frames, fps=" + _fps + " (preloading...)");
                // ★ 环形缓冲初始化：只装 _ringSize 帧，后台线程持续往前补
                _ringFiles[hwnd] = frames.ToArray();

                // ★★ 合并组：帧按【组画布整体尺寸】缩放，各屏画自己那一块 → 跨屏连续
                Size szLoad = SizeOf(s.DeviceName, s);
                int loadW = szLoad.Width, loadH = szLoad.Height;
                if (!string.IsNullOrEmpty(cfg.Group) && _groups.ContainsKey(cfg.Group))
                {
                    GroupCanvas gc = BuildCanvas(_groups[cfg.Group]);
                    if (gc.W > 0 && gc.H > 0)
                    {
                        loadW = gc.W; loadH = gc.H;
                        _canvasSize[hwnd] = new Size(gc.W, gc.H);
                        if (gc.Parts.ContainsKey(s.DeviceName))
                            _canvasPart[hwnd] = gc.Parts[s.DeviceName];
                        Log("  MERGE group=" + cfg.Group + " canvas=" + gc.W + "x" + gc.H
                            + " part=" + _canvasPart[hwnd].X + "," + _canvasPart[hwnd].Y
                            + "," + _canvasPart[hwnd].Width + "x" + _canvasPart[hwnd].Height);
                    }
                }
                _ringSizePx[hwnd] = new int[] { loadW, loadH };
                _ringBase[hwnd] = 0;
                _ringFill[hwnd] = 0;
                // ★ v1.3.1 P0-4：预算制 —— 按「分辨率 × 帧数」先算，再决定缓冲几帧
                _ringCap[hwnd] = PlanRingFrames(loadW, loadH);
                _frameMem[hwnd] = new List<Image>();
                for (int fi = 0; fi < Math.Min(RingCap(hwnd), frames.Count); fi++)
                {
                    int[] lsz; _ringSizePx.TryGetValue(hwnd, out lsz);
                    Image im = LoadFrameScaled(frames[fi], lsz == null ? szLoad.Width : lsz[0], lsz == null ? szLoad.Height : lsz[1]);
                    if (im == null) break;
                    _frameMem[hwnd].Add(im);
                    _ringFill[hwnd] = _frameMem[hwnd].Count;
                }
                Log("  ring buffer init: " + _frameMem[hwnd].Count + "/" + frames.Count
                    + " frames, ws=" + (Environment.WorkingSet / (1024 * 1024)) + "MB");
            }

            string img = null;
            if (cfg.Mode == "image")
            {
                // ★ 兼容两种 Source 写法：带扩展名（新）和无扩展名（老配置）
                string cand = ResolveImagePath(src);
                if (cand != null) img = cand;
                else img = PickImage(s.DeviceName);
            }
            if (img != null)
            {
                try
                {
                    // ★ 用 FileStream + 克隆，释放原始文件句柄
                    //   否则 Image.FromFile 会独占锁住 jpg，换图时 curl 报 (23)
                    Image im;
                    using (FileStream fsImg = new FileStream(img, FileMode.Open, FileAccess.Read))
                    using (Image tmp = Image.FromStream(fsImg))
                    {
                        im = new Bitmap(tmp);
                    }
                    _images[hwnd] = im;
                    Log("  image=" + img);
                }
                catch (Exception ex) { Log("  image load fail: " + ex.Message); }
            }

            // 画一次（时钟只画一次，之后按秒变化重绘）
            DrawAll();
            _lastSec = DateTime.Now.Second;
            IntPtr hdc = GetDC(hwnd);
            try { PrintWindow(hwnd, hdc, 0x00000002 /*PW_RENDERFULLCONTENT*/); } catch { }
            try { if (hdc != IntPtr.Zero) ReleaseDC(hwnd, hdc); } catch { }
            UpdateWindow(hwnd);
            Size szWin = SizeOf(s.DeviceName, s);
            SetWindowPos(hwnd, new IntPtr(-1), s.Bounds.X, s.Bounds.Y,
                szWin.Width, szWin.Height, SWP_SHOWWINDOW | SWP_NOACTIVATE);

            // ★★ 主屏：默认【不】挖洞（整屏都是视频），等用户点一下主屏再露出登录界面
            if (s.Primary && _drawOnPrimary)
            {
                _hwndPrimary = hwnd;
                if (!_holeOnClick) { ApplyHole(hwnd, szWin.Width, szWin.Height); _holeApplied = true; }
                else Log("  primary waits for click to reveal login area");
            }
        }
        Log("windows created: " + _windows.Count);
            DumpZOrder("after-create");

        // ★ 启动后台预取线程（环形缓冲补帧）
        if (_ringFiles.Count > 0)
        {
            _prefetchRunning = true;
            _prefetchThread = new Thread(new ThreadStart(PrefetchLoop));
            _prefetchThread.IsBackground = true;
            _prefetchThread.Priority = ThreadPriority.BelowNormal;
            _prefetchThread.Start();
            Log("prefetch thread started");
        }
    }

    /// <summary>销毁所有窗口并释放全部资源（热重载 / 退出用）</summary>
    static void TearDownAll()
    {
        _prefetchRunning = false;
        try { if (_prefetchThread != null) _prefetchThread.Join(400); } catch { }
        _prefetchThread = null;
        _ringCap.Clear();   // ★ P0-4：热重载时预算重算

        foreach (IntPtr h in new List<IntPtr>(_windows))
        {
            try { ReleaseDib(h); } catch { }
            try { DestroyWindow(h); } catch { }
        }
        _windows.Clear();

        foreach (GroupSurface gs in new List<GroupSurface>(_grpSurf.Values))
        {
            try { if (gs.Dec != null) gs.Dec.Dispose(); } catch { }
            try { if (gs.Old != IntPtr.Zero) SelectObject(gs.DC, gs.Old); } catch { }
            try { if (gs.Bmp != IntPtr.Zero) DeleteObject(gs.Bmp); } catch { }
            try { if (gs.DC != IntPtr.Zero) DeleteDC(gs.DC); } catch { }
        }
        _grpSurf.Clear(); _hwndGroup.Clear();

        foreach (MSS.MfDecoder d in new List<MSS.MfDecoder>(_mfDec.Values))
        { try { d.Dispose(); } catch { } }
        _mfDec.Clear(); _mfFps.Clear(); _mfNextDue.Clear();

        foreach (Bitmap fb in new List<Bitmap>(_mfFrame.Values)) { try { fb.Dispose(); } catch { } }
        _mfFrame.Clear();

        lock (_ringLock)
        {
            foreach (List<Image> l in _frameMem.Values)
                foreach (Image im in l) { try { im.Dispose(); } catch { } }
        }
        _frameMem.Clear(); _ringFill.Clear(); _ringFiles.Clear();

        foreach (Image im in new List<Image>(_images.Values)) { try { im.Dispose(); } catch { } }
        _images.Clear();

        _lastDrawn.Clear();
        foreach (Bitmap bb in new List<Bitmap>(_backBuf.Values)) { try { bb.Dispose(); } catch { } }
        _backBuf.Clear();
        _backBmp.Clear();
        _canvasPart.Clear(); _canvasSize.Clear();
        _hwndPrimary = IntPtr.Zero; _holeApplied = false; _oldProc.Clear(); _dbgDrawn.Clear();

        _layout.Clear(); _groups.Clear();
    }

    /// <summary>layout.json 的修改时间（用于热重载检测）</summary>
    static long LayoutStamp()
    {
        try
        {
            string p = Path.Combine(APP_DIR, "layout.json");
            if (!File.Exists(p)) return 0;
            return File.GetLastWriteTimeUtc(p).Ticks;
        }
        catch { return 0; }
    }

    static void LoadLayout()
    {
        _layout.Clear(); _groups.Clear();
        try
        {
            if (!File.Exists(LayoutPath))
            {
                Log("layout.json not found → auto defaults");
                foreach (Screen s in Screen.AllScreens)
                {
                    LayoutScreen ls = new LayoutScreen();
                    int idx = ScreenIndex(s.DeviceName);
                    if (s.Primary) { ls.Enabled = false; ls.Mode = "none"; }
                    else
                    {
                        // ★★ 不再默认用帧序列（已废弃，装上就黑屏）。
                        //    有素材就挑第一个能用的；一个素材都没有 → 不显示，绝不黑屏。
                        string pick = PickFirstMedia();
                        if (pick != null)
                        {
                            ls.Enabled = true;
                            ls.Mode = IsImageFile(pick) ? "image" : "file";
                            ls.Source = pick;
                        }
                        else { ls.Enabled = false; ls.Mode = "none"; }
                    }
                    _layout[s.DeviceName] = ls;
                }
                return;
            }

            string json = File.ReadAllText(LayoutPath);
            Mini.JVal root = Mini.Json.Parse(json);

            Mini.JVal gs = root.GetObj("groups");
            if (gs != null)
            {
                foreach (KeyValuePair<string, Mini.JVal> kv in gs.Obj)
                {
                    LayoutGroup g = new LayoutGroup();
                    g.Mode = kv.Value.GetStr("mode", "image");
                    g.Source = kv.Value.GetStr("source", "");
                    g.Fps = kv.Value.GetInt("fps", 30);
                    g.Fit = kv.Value.GetStr("fit", "cover");
                    Mini.JVal mem = kv.Value.GetObj("members");
                    if (mem != null && mem.Arr != null)
                        foreach (Mini.JVal m in mem.Arr) if (m.Str != null) g.Members.Add(m.Str);
                    _groups[kv.Key] = g;
                }
            }

            Mini.JVal ss = root.GetObj("screens");
            if (ss != null)
            {
                foreach (KeyValuePair<string, Mini.JVal> kv in ss.Obj)
                {
                    LayoutScreen ls = new LayoutScreen();
                    ls.Enabled = kv.Value.GetBool("enabled", true);
                    ls.Mode = kv.Value.GetStr("mode", "image");
                    ls.Source = kv.Value.GetStr("source", "");
                    ls.Group = kv.Value.GetStr("group", "");
                    ls.Fps = kv.Value.GetInt("fps", 30);
                    ls.Fit = kv.Value.GetStr("fit", "cover");
                    ls.W = kv.Value.GetInt("w", 0);
                    ls.H = kv.Value.GetInt("h", 0);
                    _layout[kv.Key] = ls;
                }
            }
            // ★ 主屏是否也画 + 登录框挖洞区
            _drawOnPrimary = root.GetBool("drawOnPrimary", false);
            _holeOnClick = root.GetBool("holeOnClick", true);
            _revealMode = root.GetInt("revealMode", 1);
            _revealClicks = root.GetInt("revealClicks", 2);
            Log("reveal cfg: drawOnPrimary=" + _drawOnPrimary + " holeOnClick=" + _holeOnClick + " revealMode=" + _revealMode + " revealClicks=" + _revealClicks);
            Mini.JVal hole = root.GetObj("hole");
            if (hole != null)
            {
                _holeX = hole.GetInt("x", -1);
                _holeY = hole.GetInt("y", -1);
                _holeW = hole.GetInt("w", 0);
                _holeH = hole.GetInt("h", 0);
            }
            Log("layout loaded: " + _layout.Count + " screens, " + _groups.Count + " groups"
                + ", drawOnPrimary=" + _drawOnPrimary
                + (_drawOnPrimary ? (" hole=" + _holeX + "," + _holeY + " " + _holeW + "x" + _holeH) : ""));
        }
        catch (Exception ex) { Log("layout load fail: " + ex.Message); }
    }

    /// <summary>取某屏的生效配置（分组的配置优先覆盖）</summary>
    static LayoutScreen CfgFor(string device)
    {
        LayoutScreen ls;
        if (!_layout.TryGetValue(device, out ls)) return null;
        // 分组覆盖
        if (!string.IsNullOrEmpty(ls.Group) && _groups.ContainsKey(ls.Group))
        {
            LayoutGroup g = _groups[ls.Group];
            LayoutScreen eff = new LayoutScreen();
            eff.Enabled = ls.Enabled;
            eff.Group = ls.Group;
            eff.Mode = g.Mode;
            eff.Source = g.Source;
            eff.Fps = g.Fps;
            eff.Fit = g.Fit;
            return eff;
        }
        return ls;
    }

    // ══════ DIB 直绘（替代 GDI+ 双缓冲：去掉 GetHbitmap 快照陷阱 + 大幅提速）══════
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi,
        uint usage, out IntPtr bits, IntPtr hSection, uint offset);

    static Dictionary<IntPtr, IntPtr> _dibBmp = new Dictionary<IntPtr, IntPtr>();
    static Dictionary<IntPtr, IntPtr> _dibDC = new Dictionary<IntPtr, IntPtr>();
    static Dictionary<IntPtr, IntPtr> _dibBits = new Dictionary<IntPtr, IntPtr>();
    static Dictionary<IntPtr, IntPtr> _dibOld = new Dictionary<IntPtr, IntPtr>();
    static Dictionary<IntPtr, int> _dibW = new Dictionary<IntPtr, int>();
    static Dictionary<IntPtr, int> _dibH = new Dictionary<IntPtr, int>();

    /// <summary>给窗口准备一块 32bpp top-down DIB + 内存 DC（尺寸不变就复用）</summary>
    static bool EnsureDib(IntPtr h, int w, int hgt)
    {
        if (w <= 0 || hgt <= 0) return false;
        int cw, ch;
        if (_dibBits.ContainsKey(h) && _dibW.TryGetValue(h, out cw) && _dibH.TryGetValue(h, out ch)
            && cw == w && ch == hgt)
            return true;
        ReleaseDib(h);

        BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
        bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
        bi.biWidth = w;
        bi.biHeight = -hgt;          // ★ 负数 = top-down，与 MF 输出方向一致
        bi.biPlanes = 1;
        bi.biBitCount = 32;
        bi.biCompression = 0;        // BI_RGB (BGRA)

        IntPtr bits;
        IntPtr hbmp = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
        if (hbmp == IntPtr.Zero || bits == IntPtr.Zero) return false;

        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr old = SelectObject(dc, hbmp);
        _dibBmp[h] = hbmp; _dibDC[h] = dc; _dibBits[h] = bits;
        _dibOld[h] = old; _dibW[h] = w; _dibH[h] = hgt;
        return true;
    }

    static void ReleaseDib(IntPtr h)
    {
        IntPtr dc, bmp;
        if (_dibDC.TryGetValue(h, out dc) && dc != IntPtr.Zero)
        {
            IntPtr old; if (_dibOld.TryGetValue(h, out old)) SelectObject(dc, old);
            DeleteDC(dc);
        }
        if (_dibBmp.TryGetValue(h, out bmp) && bmp != IntPtr.Zero) DeleteObject(bmp);
        _dibBmp.Remove(h); _dibDC.Remove(h); _dibBits.Remove(h);
        _dibOld.Remove(h); _dibW.Remove(h); _dibH.Remove(h);
    }

    /// <summary>纯 GDI 截一块屏（不依赖 CopyFromScreen）</summary>
    static Bitmap GdiShot(Rectangle b)
    {
        IntPtr hDesk = GetDesktopWindow();
        IntPtr hdcSrc = GetWindowDC(hDesk);
        if (hdcSrc == IntPtr.Zero) throw new Exception("GetWindowDC=0");
        IntPtr hdcMem = CreateCompatibleDC(hdcSrc);
        IntPtr hBmp = CreateCompatibleBitmap(hdcSrc, b.Width, b.Height);
        IntPtr oldObj = SelectObject(hdcMem, hBmp);
        try
        {
            bool ok = BitBlt(hdcMem, 0, 0, b.Width, b.Height, hdcSrc, b.X, b.Y, SRCCOPY);
            if (!ok) throw new Exception("BitBlt fail err=" + Marshal.GetLastWin32Error());
            using (Bitmap tmp = Image.FromHbitmap(hBmp))
                return new Bitmap(tmp);   // 复制一份，脱离 HBITMAP 生命周期
        }
        finally
        {
            SelectObject(hdcMem, oldObj);
            DeleteObject(hBmp);
            DeleteDC(hdcMem);
            ReleaseDC(hDesk, hdcSrc);
        }
    }

    /// <summary>把配置里的 source 解析成实际视频文件路径（支持单文件 / 目录 / 相对 scenery）</summary>
    /// <summary>帧序列目录名（如 vid1）→ 对应的 mp4 文件名；找不到就原样返回</summary>
    static string MigrateSceneSource(string src)
    {
        if (string.IsNullOrEmpty(src)) return src;
        if (src.IndexOf('.') > 0) return src;          // 已经是文件名
        string[] cand = new string[] { src + "_scene.mp4", src + ".mp4", src + "_snow.mp4", src + "_wave.mp4" };
        foreach (string c in cand)
        {
            if (File.Exists(Path.Combine(MSS.MssLayout.SceneryDir, c))) return c;
            if (File.Exists(Path.Combine(MSS.MssLayout.Dir, c))) return c;
        }
        return src;
    }

    /// <summary>找图片素材：支持带扩展名 / 不带扩展名，素材目录和根目录都找</summary>
    /// <summary>素材目录里第一个可用的视频/图片（给首次运行生成默认配置用）</summary>
    static string PickFirstMedia()
    {
        try
        {
            string[] dirs = new string[] { MSS.MssLayout.SceneryDir, MEDIA_DIR };
            foreach (string d in dirs)
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
                string[] fs = Directory.GetFiles(d);
                Array.Sort(fs);
                foreach (string f in fs)
                {
                    string e = Path.GetExtension(f).ToLowerInvariant();
                    if (e == ".mp4" || e == ".m4v" || e == ".mov" || e == ".wmv" || e == ".avi" || e == ".mkv"
                        || e == ".jpg" || e == ".jpeg" || e == ".png" || e == ".bmp")
                        return Path.GetFileName(f);
                }
            }
        }
        catch { }
        return null;
    }

    static bool IsImageFile(string name)
    {
        string e = Path.GetExtension(name).ToLowerInvariant();
        return e == ".jpg" || e == ".jpeg" || e == ".png" || e == ".bmp";
    }

    static string ResolveImagePath(string src)
    {
        if (string.IsNullOrEmpty(src)) return null;
        string[] dirs = new string[] { MEDIA_DIR, MSS.MssLayout.SceneryDir };
        bool hasExt = src.IndexOf('.') > 0;
        string[] exts = hasExt ? new string[] { "" }
                               : new string[] { ".jpg", ".jpeg", ".png", ".bmp" };
        foreach (string d in dirs)
        {
            if (string.IsNullOrEmpty(d)) continue;
            foreach (string e in exts)
            {
                string p = Path.Combine(d, src + e);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    static string ResolveVideoPath(string src)
    {
        try
        {
            if (string.IsNullOrEmpty(src)) return null;
            if (File.Exists(src)) return src;
            string p = Path.Combine(MEDIA_DIR, src);
            if (File.Exists(p)) return p;
            string d = Path.IsPathRooted(src) ? src : Path.Combine(MEDIA_DIR, src);
            if (Directory.Exists(d))
            {
                foreach (string e in VEXT)
                {
                    string[] fs = Directory.GetFiles(d, "*" + e);
                    if (fs.Length > 0) { Array.Sort(fs); return fs[0]; }
                }
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>计算某分组的整体画布（跨屏连续画面的基础）</summary>
    static GroupCanvas BuildCanvas(LayoutGroup g)
    {
        GroupCanvas c = new GroupCanvas();
        if (g == null || g.Members.Count == 0) return c;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        bool dev2Skip = false;
        foreach (string dev in g.Members)
        {
            // ★★★ 主屏永不建窗 → 不能算进画布
            //   否则画布被撑成 4000×2250，解码量翻倍、帧率掉一半，而那部分是登录界面根本看不到
            foreach (Screen sc in Screen.AllScreens)
                if (sc.DeviceName == dev && sc.Primary && !_drawOnPrimary) { dev2Skip = true; break; }
            if (dev2Skip) { dev2Skip = false; continue; }

            Rectangle b = BoundsOf(dev);
            if (b.Width <= 0) continue;
            if (b.X < minX) minX = b.X;
            if (b.Y < minY) minY = b.Y;
            if (b.X + b.Width > maxX) maxX = b.X + b.Width;
            if (b.Y + b.Height > maxY) maxY = b.Y + b.Height;
        }
        if (minX == int.MaxValue) return c;
        c.X = minX; c.Y = minY;
        c.W = maxX - minX; c.H = maxY - minY;
        foreach (string dev in g.Members)
        {
            // 主屏不建窗 → 不需要 part
            bool skip = false;
            foreach (Screen sc in Screen.AllScreens)
                if (sc.DeviceName == dev && sc.Primary && !_drawOnPrimary) { skip = true; break; }
            if (skip) continue;

            Rectangle b = BoundsOf(dev);
            if (b.Width <= 0) continue;
            c.Parts[dev] = new Rectangle(b.X - c.X, b.Y - c.Y, b.Width, b.Height);
        }
        return c;
    }

    /// <summary>取某屏的物理边界（含用户在可视化里调整的偏移）</summary>
    /// <summary>确保某组有共享解码器 + 画布 DIB（已存在就复用）</summary>
    static GroupSurface EnsureGroupSurface(string gname, string vpath, int cw, int ch)
    {
        GroupSurface gs;
        if (_grpSurf.TryGetValue(gname, out gs) && gs != null && gs.Dec != null)
        {
            // 同一组再次遇到：确认视频和画布尺寸没变
            if (gs.W > 0 && gs.H > 0) return gs;
        }

        MSS.MfDecoder dec = new MSS.MfDecoder();
        MSS.MfDecoder.LogHook = Log;
        if (!dec.Open(vpath, cw, ch)) { Log("  GROUP " + gname + " open FAILED: " + dec.LastError); return null; }

        gs = new GroupSurface();
        gs.Dec = dec;
        gs.W = dec.Width; gs.H = dec.Height;
        gs.Fps = dec.Fps > 0 ? dec.Fps : 24;

        BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
        bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
        bi.biWidth = gs.W; bi.biHeight = -gs.H; bi.biPlanes = 1; bi.biBitCount = 32; bi.biCompression = 0;
        IntPtr bits;
        IntPtr hbmp = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
        if (hbmp == IntPtr.Zero || bits == IntPtr.Zero) { Log("  GROUP DIB create FAILED"); return null; }
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        gs.Old = SelectObject(dc, hbmp);
        gs.Bmp = hbmp; gs.Bits = bits; gs.DC = dc;

        _grpSurf[gname] = gs;
        Log("  GROUP " + gname + " surface OK: " + gs.W + "x" + gs.H
            + " cover=" + dec.CoverSrc.X + "," + dec.CoverSrc.Y + " fps=" + dec.Fps.ToString("F2"));
        return gs;
    }

    /// <summary>枚举当前桌面所有可见顶层窗口，按 z-order 从上到下打印</summary>
    static void DumpZOrder(string tag)
    {
        try
        {
            StringBuilder sb = new StringBuilder();
            int idx = 0;
            EnumWindows((h, lp) =>
            {
                if (!IsWindowVisible(h)) return true;
                RECT r; GetWindowRect(h, out r);
                StringBuilder cn = new StringBuilder(128);
                GetClassName(h, cn, cn.Capacity);
                uint pid; GetWindowThreadProcessId(h, out pid);
                bool mine = _windows.Contains(h);
                sb.Append("  z#" + (idx++) + " hwnd=" + h + " pid=" + pid + " cls=" + cn
                    + " rect=" + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top)
                    + (mine ? "  <<< MINE" : "") + "\n");
                return true;
            }, IntPtr.Zero);
            Log("=== Z-ORDER [" + tag + "] top→bottom ===\n" + sb.ToString());
        }
        catch (Exception ex) { Log("zorder fail: " + ex.Message); }
    }

    /// <summary>★ 把某窗口该显示的画面画进给定 DC（WM_PAINT 里用）——组窗口和普通窗口都要覆盖</summary>
    static void PaintWindow(IntPtr hWnd, IntPtr hdc)
    {
        try
        {
            RECT cr; GetClientRect(hWnd, out cr);
            int w = cr.Right - cr.Left, hgt = cr.Bottom - cr.Top;
            if (w <= 0 || hgt <= 0 || hdc == IntPtr.Zero) return;

            // ① 合并组窗口：它没有自己的 DIB，内容在组共享画布 gs.DC 里
            string gname;
            if (_hwndGroup.TryGetValue(hWnd, out gname))
            {
                GroupSurface gs;
                if (_grpSurf.TryGetValue(gname, out gs) && gs != null && gs.Dec != null)
                {
                    Rectangle part;
                    if (_canvasPart.TryGetValue(hWnd, out part) && part.Width > 0)
                    {
                        Rectangle cs = gs.Dec.CoverSrc;
                        int sx = cs.X + part.X, sy = cs.Y + part.Y;
                        if (sx >= 0 && sy >= 0 && sx + part.Width <= gs.W && sy + part.Height <= gs.H)
                        {
                            SetStretchBltMode(hdc, COLORONCOLOR);
                            StretchBlt(hdc, 0, 0, w, hgt, gs.DC, sx, sy, part.Width, part.Height, SRCCOPY);
                            return;
                        }
                        // 源矩形越界时兜底：整块画布 cover 铺满（至少不黑）
                        SetStretchBltMode(hdc, COLORONCOLOR);
                        StretchBlt(hdc, 0, 0, w, hgt, gs.DC, 0, 0, gs.W, gs.H, SRCCOPY);
                        return;
                    }
                }
            }

            // ② 普通窗口：从自己的 DIB 上屏（带 cover 裁切 + 画布偏移）
            IntPtr dc;
            if (_dibDC.TryGetValue(hWnd, out dc) && dc != IntPtr.Zero)
            {
                int dw = w, dh = hgt;
                _dibW.TryGetValue(hWnd, out dw); _dibH.TryGetValue(hWnd, out dh);
                if (dw <= 0 || dh <= 0) return;
                int sx = 0, sy = 0, sw = dw, sh = dh;
                MSS.MfDecoder dec;
                if (_mfDec.TryGetValue(hWnd, out dec) && dec != null)
                {
                    Rectangle cs = dec.CoverSrc;
                    if (cs.Width > 0 && cs.Height > 0) { sx = cs.X; sy = cs.Y; sw = cs.Width; sh = cs.Height; }
                    Rectangle part;
                    if (_canvasPart.TryGetValue(hWnd, out part) && part.Width > 0
                        && sx + part.X + part.Width <= dw && sy + part.Y + part.Height <= dh)
                    { sx += part.X; sy += part.Y; sw = part.Width; sh = part.Height; }
                }
                SetStretchBltMode(hdc, COLORONCOLOR);
                if (sw == w && sh == hgt) BitBlt(hdc, 0, 0, w, hgt, dc, sx, sy, SRCCOPY);
                else StretchBlt(hdc, 0, 0, w, hgt, dc, sx, sy, sw, sh, SRCCOPY);
            }
        }
        catch (Exception ex) { Log("PaintWindow fail: " + ex.Message); }
    }

    static IntPtr MssWndProc(IntPtr hWnd, uint msg, IntPtr wp, IntPtr lp)
    {
        // ★ 我们自己用 BitBlt 画，绝不能让 STATIC 默认过程重绘（否则整屏刷白/刷灰）
        if (msg == WM_PAINT)
        {
            // ★★ 2026-11-14 修正：原来只 ValidateRect 不画 → DWM 桌面（Win11 锁屏）
            //    窗口表面永远是黑的，用户看到「DIB 有内容但屏幕全黑」。
            //    现在在 WM_PAINT 里把 DIB 贴到窗口 DC，DWM 才能合成出画面。
            PAINTSTRUCT ps;
            IntPtr hdcP = BeginPaint(hWnd, out ps);
            try { PaintWindow(hWnd, hdcP); }
            finally { EndPaint(hWnd, ref ps); }
            return IntPtr.Zero;
        }
        if (msg == WM_ERASEBKGND) return (IntPtr)1;

        if (msg == WM_LBUTTONDOWN && hWnd == _hwndPrimary && !_primaryRevealed && _holeOnClick)
            OnPrimaryClick();
        IntPtr prev;
        if (_oldProc.TryGetValue(hWnd, out prev) && prev != IntPtr.Zero)
            return CallWindowProc(prev, hWnd, msg, wp, lp);
        return IntPtr.Zero;
    }

    /// <summary>挖洞后往洞中心模拟一次点击，让 LogonUI 把密码框弹出来</summary>
    static void WakeLogonUI(IntPtr hwnd, int w, int h)
    {
        try
        {
            int hx = _holeX, hy = _holeY, hw = _holeW, hh = _holeH;
            ComputeHole(w, h, ref hx, ref hy, ref hw, ref hh);
            POINT pt = new POINT();
            pt.X = hwnd == _hwndPrimary ? hx + hw / 2 : w / 2;
            pt.Y = hy + hh / 2;
            ClientToScreen(hwnd, ref pt);
            SetCursorPos(pt.X, pt.Y);
            Thread.Sleep(120);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, IntPtr.Zero);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
            Log("  wake LogonUI click at " + pt.X + "," + pt.Y);
        }
        catch (Exception ex) { Log("wake fail: " + ex.Message); }
    }

    /// <summary>算登录框实际区域。默认：屏幕正中，宽 16% 高 30%（只框住头像+密码框那一块，不是一大片）</summary>
    static void ComputeHole(int w, int h, ref int hx, ref int hy, ref int hw, ref int hh)
    {
        if (hw <= 0 || hh <= 0)
        {
            hw = (int)(w * 0.16);
            hh = (int)(h * 0.30);
            hx = (w - hw) / 2;
            hy = (h - hh) / 2;
        }
        if (hx < 0) hx = 0;
        if (hy < 0) hy = 0;
        if (hx + hw > w) hw = w - hx;
        if (hy + hh > h) hh = h - hy;
    }

    /// <summary>给窗口挖一个洞，让下面的 LogonUI 登录框露出来（真透明，不是半透明遮挡）</summary>
    /// <summary>主屏被点击：累计次数，达到 _revealClicks 才露出登录界面</summary>
    static void OnPrimaryClick()
    {
        if (_primaryRevealed) return;
        long now = Environment.TickCount;
        if (now - _lastPrimaryClickMs > 2500) _primaryClickCount = 0;   // 放宽到 2.5 秒：手动双击很容易超过 0.9 秒
        _lastPrimaryClickMs = now;
        _primaryClickCount++;
        Log("primary clicked #" + _primaryClickCount + "/" + _revealClicks);
        if (_revealClicks < 1) _revealClicks = 1;
        if (_primaryClickCount < _revealClicks) return;
        RevealPrimary();
    }

    /// <summary>露出主屏登录界面。
    /// mode=1（默认）：直接隐藏主屏覆盖窗口 —— LogonUI 连同它的 Windows 锁屏背景
    /// （也就是 Bing 每日图）和密码输入框立刻完整可见，不做任何裁剪。
    /// mode=0：旧的挖洞方式（保留以备回退）。</summary>
    static void RevealPrimary()
    {
        if (_primaryRevealed) return;
        _primaryRevealed = true;
        _holeApplied = true;           // 复用旧标志，避免其他路径重复处理
        if (_hwndPrimary == IntPtr.Zero) { Log("reveal: primary hwnd is null"); return; }
        RECT pr; GetClientRect(_hwndPrimary, out pr);
        if (_revealMode == 1)
        {
            ShowWindow(_hwndPrimary, SW_HIDE);
            Log("★ primary revealed: hidden -> LogonUI (Bing lock image + password) visible");
        }
        else
        {
            ApplyHole(_hwndPrimary, pr.Right, pr.Bottom);
            Log("★ primary revealed: hole mode");
        }
        WakeLogonUI(_hwndPrimary, pr.Right, pr.Bottom);
    }

    static void ApplyHole(IntPtr hwnd, int w, int h)
    {
        try
        {
            int hx = _holeX, hy = _holeY, hw = _holeW, hh = _holeH;
            ComputeHole(w, h, ref hx, ref hy, ref hw, ref hh);
            if (hw <= 0 || hh <= 0) return;

            IntPtr rOuter = CreateRectRgn(0, 0, w, h);
            IntPtr rHole = CreateRectRgn(hx, hy, hx + hw, hy + hh);
            CombineRgn(rOuter, rOuter, rHole, RGN_DIFF);   // 外框 - 洞
            DeleteObject(rHole);
            SetWindowRgn(hwnd, rOuter, true);              // 系统接管 rOuter，不要删
            Log("  hole applied " + hx + "," + hy + " " + hw + "x" + hh + " on " + w + "x" + h);
        }
        catch (Exception ex) { Log("hole fail: " + ex.Message); }
    }

    /// <summary>某屏生效尺寸：配置里手动指定优先，否则用系统值</summary>
    static Size SizeOf(string dev, Screen s)
    {
        LayoutScreen ls;
        if (_layout.TryGetValue(dev, out ls) && ls.W > 0 && ls.H > 0)
            return new Size(ls.W, ls.H);
        return s.Bounds.Size;
    }

    static Rectangle BoundsOf(string dev)
    {
        foreach (Screen s in Screen.AllScreens)
        {
            if (s.DeviceName == dev)
            {
                int ox = 0, oy = 0;
                LayoutScreen ls;
                if (_layout.TryGetValue(dev, out ls))
                {
                    if (ls.OffX != int.MinValue) ox = ls.OffX - s.Bounds.X;
                    if (ls.OffY != int.MinValue) oy = ls.OffY - s.Bounds.Y;
                }
                Size sz = SizeOf(dev, s);
                return new Rectangle(s.Bounds.X + ox, s.Bounds.Y + oy, sz.Width, sz.Height);
            }
        }
        return new Rectangle(0, 0, 0, 0);
    }

    /// <summary>取某屏的视频帧序列（帧序列）</summary>
    static List<string> PickFrames(int idx)
    {
        try
        {
            if (!_videoEnabled) return null;
            string dir = Path.Combine(MEDIA_DIR, "vid" + idx);
            if (!Directory.Exists(dir)) return null;
            string[] fs = Directory.GetFiles(dir, "*.jpg");
            if (fs.Length == 0) return null;
            Array.Sort(fs, new Comparison<string>(FrameCmp));
            Log("  video frames: " + fs.Length + " @ " + dir);
            return new List<string>(fs);
        }
        catch (Exception ex) { Log("  PickFrames fail: " + ex.Message); return null; }
    }

    /// <summary>帧文件排序：取文件名里的数字序号（vid1_0007.jpg → 7）</summary>
    static int FrameCmp(string a, string b)
    {
        return FrameNum(a).CompareTo(FrameNum(b));
    }

    static int FrameNum(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        int last = -1;
        for (int i = name.Length - 1; i >= 0; i--)
        {
            if (name[i] >= '0' && name[i] <= '9') { last = i; }
            else if (last >= 0) break;
        }
        if (last < 0) return 0;
        int v = 0;
        for (int i = last; i >= 0 && name[i] >= '0' && name[i] <= '9'; i--)
        {
            v = v * 10 + (name[i] - '0');
            if (v > 100000000) break;
        }
        return v;
    }

    static void EnablePrivilege(string name)
    {
        try
        {
            IntPtr tok;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out tok))
            { Log("  OpenProcessToken(" + name + ") err=" + Marshal.GetLastWin32Error()); return; }
            LUID luid;
            if (!LookupPrivilegeValue(null, name, out luid))
            { Log("  LookupPrivilegeValue(" + name + ") err=" + Marshal.GetLastWin32Error()); return; }
            TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
            tp.PrivilegeCount = 1; tp.Luid = luid; tp.Attributes = SE_PRIVILEGE_ENABLED;
            if (!AdjustTokenPrivileges(tok, false, ref tp, (uint)Marshal.SizeOf(tp), IntPtr.Zero, IntPtr.Zero))
            { Log("  AdjustTokenPrivileges(" + name + ") err=" + Marshal.GetLastWin32Error()); return; }
            Log("  privilege " + name + " enabled");
        }
        catch (Exception ex) { Log("  EnablePrivilege(" + name + ") ex: " + ex.Message); }
    }

    static string CurrentDesktopName()
    {
        IntPtr d = GetThreadDesktop(GetCurrentThreadId());
        if (d == IntPtr.Zero) return "?";
        StringBuilder sb = new StringBuilder(256); int n;
        GetUserObjectInformation(d, 2, sb, 256, out n);
        return sb.ToString();
    }

    static string CurrentWinstaName()
    {
        IntPtr ws = GetProcessWindowStation();
        if (ws == IntPtr.Zero) return "?";
        StringBuilder sb = new StringBuilder(256); int n;
        GetUserObjectInformation(ws, 2, sb, 256, out n);
        return sb.ToString();
    }

    // ══════════════════════════════════════════════════════════════════════
    //  v1.3.1 P0-4 会话监视：解锁 → 解码/绘制停机
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>只用来接 WM_WTSSESSION_CHANGE 的隐藏顶层窗口。
    /// WTS 通知按【广播】发给会话内顶层窗口，message-only 窗口收不到广播，所以必须真顶层窗口。</summary>
    sealed class SessionWatchForm : Form
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_WTSSESSION_CHANGE)
            {
                int code = m.WParam.ToInt32();
                OnWtsSessionChange(code);
                return;
            }
            base.WndProc(ref m);
        }
    }

    /// <summary>统一状态入口：幂等（同状态重复通知不刷日志），负责日志 + 开关闸门</summary>
    static void NotifySessionState(bool locked, string src)
    {
        if (_sessionLocked == locked) return;
        _sessionLocked = locked;
        if (locked)
        {
            _decodeGate.Set();
            Log("[session] 锁定 → 解码启动  (" + src + ")");
        }
        else
        {
            _decodeGate.Reset();
            Log("[session] 解锁 → 解码停止  (" + src + ")");
        }
    }

    static void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case Microsoft.Win32.SessionSwitchReason.SessionLock:
            case Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect:
            case Microsoft.Win32.SessionSwitchReason.RemoteDisconnect:
                NotifySessionState(true, "SystemEvents:" + e.Reason);
                break;
            case Microsoft.Win32.SessionSwitchReason.SessionUnlock:
            case Microsoft.Win32.SessionSwitchReason.ConsoleConnect:
            case Microsoft.Win32.SessionSwitchReason.RemoteConnect:
                NotifySessionState(false, "SystemEvents:" + e.Reason);
                break;
        }
    }

    static void OnWtsSessionChange(int code)
    {
        if (code == WTS_SESSION_LOCK) NotifySessionState(true, "WTS:WM_WTSSESSION_CHANGE");
        else if (code == WTS_SESSION_UNLOCK) NotifySessionState(false, "WTS:WM_WTSSESSION_CHANGE");
    }

    /// <summary>探针：当前输入桌面是 Winlogon 吗？（= 是否锁屏）。打不开就按"锁屏"保守处理。</summary>
    static bool ProbeSessionLocked()
    {
        IntPtr h = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
        if (h == IntPtr.Zero)
        {
            Log("[session] OpenInputDesktop 失败 err=" + Marshal.GetLastWin32Error() + " → 保守按【锁屏】处理");
            return true;
        }
        try
        {
            StringBuilder sb = new StringBuilder(256); int n;
            GetUserObjectInformation(h, 2, sb, 256, out n);
            string name = sb.ToString();
            bool locked = name.Equals("Winlogon", StringComparison.OrdinalIgnoreCase);
            Log("[session] 输入桌面='" + name + "' → " + (locked ? "锁屏中" : "已解锁"));
            return locked;
        }
        catch { return true; }
        finally { try { CloseDesktop(h); } catch { } }
    }

    /// <summary>启动会话监视：① SystemEvents 订阅 ② WTS 注册 + 专用 STA 消息泵线程</summary>
    static void StartSessionWatcher()
    {
        if (_sessionWatcherStarted) return;
        _sessionWatcherStarted = true;

        // ① SystemEvents.SessionSwitch —— 主信号
        try
        {
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            Log("[session] SystemEvents.SessionSwitch 已订阅");
        }
        catch (Exception ex) { Log("[session] SessionSwitch 订阅失败: " + ex.Message); }

        // ② 兜底：自建隐藏窗口 + WTSRegisterSessionNotification
        //   ★ 常驻开销注意：SystemEvents 依赖隐藏窗口 + 消息泵；
        //     本进程主线程只 PeekMessage 不 DispatchMessage（刻意，防窗口重绘盖掉 BitBlt），
        //     渲染线程又被 SetThreadDesktop 绑死在 Winlogon 桌面。
        //     → 必须自建一条专用 STA 线程跑 Application.Run()，否则订阅会静默失效。
        try
        {
            Thread t = new Thread(delegate ()
            {
                try
                {
                    _watchForm = new SessionWatchForm();
                    _watchForm.ShowInTaskbar = false;
                    _watchForm.FormBorderStyle = FormBorderStyle.None;
                    _watchForm.StartPosition = FormStartPosition.Manual;
                    _watchForm.Location = new Point(-32000, -32000);   // 挪到屏幕外，永不显示
                    _watchForm.Size = new Size(1, 1);
                    _watchForm.Show();
                    _wtsNotifyHwnd = _watchForm.Handle;
                    bool ok = WTSRegisterSessionNotification(_wtsNotifyHwnd, NOTIFY_FOR_THIS_SESSION);
                    Log("[session] WTSRegisterSessionNotification=" + ok
                        + " err=" + Marshal.GetLastWin32Error() + " hwnd=" + _wtsNotifyHwnd);
                    Application.Run(_watchForm);   // 消息泵，撑住上面那个窗口
                }
                catch (Exception ex) { Log("[session] watcher thread died: " + ex.Message); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Name = "SessionWatchPump";
            t.Start();
            Log("[session] watcher STA 消息泵线程已启动");
        }
        catch (Exception ex) { Log("[session] watcher 线程启动失败: " + ex.Message); }
    }

    public static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(LOGDIR);
            File.AppendAllText(Path.Combine(LOGDIR, "lockshow.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " [" + Process.GetCurrentProcess().Id + "] " + msg + Environment.NewLine);
        }
        catch { }
        try { Console.WriteLine(msg); } catch { }
    }
}
