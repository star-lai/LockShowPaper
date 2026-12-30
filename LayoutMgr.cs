// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
// LayoutMgr.cs —— 布局配置读写 + 应用逻辑（UI 与 LockOverlay 共用）
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Mini;

namespace MSS
{
    public class ScreenCfg
    {
        public string Device = "";        // \\.\DISPLAY1
        public bool Enabled = true;
        public string Mode = "image";     // none / image / video / solid
        public string Source = "";        // screen2 / vid2 / #RRGGBB
        public string Group = "";         // 合并分组名，空=独立
        public int Fps = 30;
        public string Fit = "cover";      // cover / contain / stretch / tile
        public int OffX = int.MinValue;   // 用户在可视化里调整的 X 偏移
        public int OffY = int.MinValue;   // 用户在可视化里调整的 Y 偏移
        public bool Primary = false;
        public int W = 0;                 // ★ 手动指定分辨率宽（0 = 用系统值）
        public int H = 0;                 // ★ 手动指定分辨率高（0 = 用系统值）
    }

    public class GroupCfg
    {
        public string Name = "";
        public List<string> Members = new List<string>();
        public string Mode = "image";
        public string Source = "";
        public int Fps = 30;
        public string Fit = "cover";
    }

    public class MssLayout
    {
        public Dictionary<string, ScreenCfg> Screens = new Dictionary<string, ScreenCfg>();
        public Dictionary<string, GroupCfg> Groups = new Dictionary<string, GroupCfg>();

        public string UiBg = "";   // 设置界面背景图（不影响锁屏画面）
        // ★ 主屏是否也显示内容（true 时在登录框位置挖洞）
        public bool DrawOnPrimary = false;
        public bool HoleOnClick = true;   // true=点主屏才露出登录界面
        public int HoleX = -1, HoleY = -1, HoleW = 0, HoleH = 0;

        // ★ 与 LockOverlay.ResolveDataDir 保持同一套规则：有新目录用新目录，
    //   只有旧目录且里面真有 layout.json 时才沿用旧目录。
    static string _dir = null;
    public static string Dir
    {
        get
        {
            if (_dir != null) return _dir;
            if (AppConfig.DataDirOverride.Length > 0) { _dir = AppConfig.DataDirOverride; return _dir; }   // config.json 配置优先
            string neu = @"C:\ProgramData\LockShow";
            string oldDir = @"C:\ProgramData\MultiScreenSaver";
            try
            {
                if (Directory.Exists(neu)) { _dir = neu; return _dir; }
                if (Directory.Exists(oldDir) && File.Exists(Path.Combine(oldDir, "layout.json")))
                { _dir = oldDir; return _dir; }
            }
            catch { }
            _dir = neu;
            return _dir;
        }
    }
        public static string Path_ { get { return Path.Combine(Dir, "layout.json"); } }
        public static string SceneryDir { get { return AppConfig.SceneryDirOverride.Length > 0 ? AppConfig.SceneryDirOverride : Path.Combine(Dir, "scenery"); } }

        public static MssLayout Load()
        {
            MssLayout L = new MssLayout();
            try
            {
                if (!File.Exists(Path_)) { L.AutoDetect(); return L; }
                JVal root = Json.Parse(File.ReadAllText(Path_, Encoding.UTF8));

                JVal gs = root.GetObj("groups");
                if (gs != null && gs.Obj != null)
                {
                    foreach (KeyValuePair<string, JVal> kv in gs.Obj)
                    {
                        GroupCfg g = new GroupCfg();
                        g.Name = kv.Key;
                        g.Mode = kv.Value.GetStr("mode", "image");
                        g.Source = kv.Value.GetStr("source", "");
                        g.Fps = kv.Value.GetInt("fps", 30);
                        g.Fit = kv.Value.GetStr("fit", "cover");
                        JVal mem = kv.Value.GetObj("members");
                        if (mem != null && mem.Arr != null)
                            foreach (JVal m in mem.Arr) if (m.Str != null) g.Members.Add(m.Str);
                        L.Groups[g.Name] = g;
                    }
                }

                L.DrawOnPrimary = root.GetBool("drawOnPrimary", false);
                L.HoleOnClick = root.GetBool("holeOnClick", true);
            L.UiBg = root.GetStr("uiBg", "");
                JVal hobj = root.GetObj("hole");
                if (hobj != null)
                {
                    L.HoleX = hobj.GetInt("x", -1);
                    L.HoleY = hobj.GetInt("y", -1);
                    L.HoleW = hobj.GetInt("w", 0);
                    L.HoleH = hobj.GetInt("h", 0);
                }

                JVal ss = root.GetObj("screens");
                if (ss != null && ss.Obj != null)
                {
                    foreach (KeyValuePair<string, JVal> kv in ss.Obj)
                    {
                        ScreenCfg s = new ScreenCfg();
                        s.Device = kv.Key;
                        s.Enabled = kv.Value.GetBool("enabled", true);
                        s.Mode = kv.Value.GetStr("mode", "image");
                        s.Source = kv.Value.GetStr("source", "");
                        s.Group = kv.Value.GetStr("group", "");
                        s.Fps = kv.Value.GetInt("fps", 30);
                        s.Fit = kv.Value.GetStr("fit", "cover");
                        s.OffX = kv.Value.GetInt("offx", int.MinValue);
                        s.OffY = kv.Value.GetInt("offy", int.MinValue);
                        s.W = kv.Value.GetInt("w", 0);
                        s.H = kv.Value.GetInt("h", 0);
                        L.Screens[s.Device] = s;
                    }
                }
                return L;
            }
            catch (Exception ex)
            {
                L.AutoDetect();
                return L;
            }
        }

        /// <summary>没配置时按当前实际情况自动生成一份</summary>
        public void AutoDetect()
        {
            Screens.Clear();
            foreach (Screen s in Screen.AllScreens)
            {
                ScreenCfg c = new ScreenCfg();
                c.Device = s.DeviceName;
                int idx = ScreenIndexOf(s.DeviceName);
                if (s.Primary)
                {
                    // 主屏：默认留白给登录界面
                    c.Enabled = false; c.Mode = "none";
                }
                else
                {
                    c.Enabled = true;
                    c.Mode = "video";
                    c.Source = "vid" + idx;
                    if (!Directory.Exists(Path.Combine(SceneryDir, "vid" + idx)))
                    {
                        c.Mode = "image";
                        c.Source = "screen" + idx;
                    }
                }
                Screens[c.Device] = c;
            }
        }

        public static int ScreenIndexOf(string dev)
        {
            int i = dev.ToUpperInvariant().LastIndexOf("DISPLAY");
            if (i < 0) return 0;
            int n = 0;
            for (int k = i + 7; k < dev.Length; k++)
            {
                if (dev[k] >= '0' && dev[k] <= '9') n = n * 10 + (dev[k] - '0'); else break;
            }
            return n - 1;
        }

        public void Save()
        {
            try
            {
                if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
                StringBuilder sb = new StringBuilder();
                sb.Append("{\n  \"version\": 1,\n");
                sb.Append("  \"drawOnPrimary\": " + (DrawOnPrimary ? "true" : "false") + ",\n");
                sb.Append("  \"holeOnClick\": " + (HoleOnClick ? "true" : "false") + ",\n");
            sb.Append("  \"uiBg\": \"" + Esc(UiBg) + "\",\n");
                sb.Append("  \"hole\": { \"x\": " + HoleX + ", \"y\": " + HoleY
                          + ", \"w\": " + HoleW + ", \"h\": " + HoleH + " },\n");

                if (Groups.Count > 0)
                {
                    sb.Append("  \"groups\": {\n");
                    bool first = true;
                    foreach (GroupCfg g in Groups.Values)
                    {
                        if (!first) sb.Append(",\n");
                        first = false;
                        sb.Append("    \"" + Esc(g.Name) + "\": {\n");
                        sb.Append("      \"members\": [");
                        for (int i = 0; i < g.Members.Count; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append("\"" + Esc(g.Members[i]) + "\"");
                        }
                        sb.Append("],\n");
                        sb.Append("      \"mode\": \"" + Esc(g.Mode) + "\",\n");
                        sb.Append("      \"source\": \"" + Esc(g.Source) + "\",\n");
                        sb.Append("      \"fps\": " + g.Fps + ",\n");
                        sb.Append("      \"fit\": \"" + Esc(g.Fit) + "\"\n");
                        sb.Append("    }");
                    }
                    sb.Append("\n  },\n");
                }

                sb.Append("  \"screens\": {\n");
                bool f2 = true;
                foreach (ScreenCfg s in Screens.Values)
                {
                    if (!f2) sb.Append(",\n");
                    f2 = false;
                    sb.Append("    \"" + Esc(s.Device) + "\": {");
                    sb.Append("\"enabled\": " + (s.Enabled ? "true" : "false"));
                    sb.Append(", \"mode\": \"" + Esc(s.Mode) + "\"");
                    sb.Append(", \"source\": \"" + Esc(s.Source) + "\"");
                    if (!string.IsNullOrEmpty(s.Group)) sb.Append(", \"group\": \"" + Esc(s.Group) + "\"");
                    sb.Append(", \"fps\": " + s.Fps);
                    sb.Append(", \"fit\": \"" + Esc(s.Fit) + "\"");
                    if (s.OffX != int.MinValue) sb.Append(", \"offx\": " + s.OffX);
                    if (s.OffY != int.MinValue) sb.Append(", \"offy\": " + s.OffY);
                    if (s.W > 0 && s.H > 0) sb.Append(", \"w\": " + s.W + ", \"h\": " + s.H);
                    sb.Append("}");
                }
                sb.Append("\n  }\n}\n");
                File.WriteAllText(Path_, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败: " + ex.Message, "MSS 设置");
            }
        }

        static string Esc(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        /// <summary>列出某屏可用的素材</summary>
        public static List<string> ListSources()
        {
            List<string> r = new List<string>();
            try
            {
                if (Directory.Exists(SceneryDir))
                {
                    foreach (string d in Directory.GetDirectories(SceneryDir))
                        if (Path.GetFileName(d).StartsWith("vid"))
                            r.Add(Path.GetFileName(d));
                    foreach (string f in Directory.GetFiles(SceneryDir, "*.jpg"))
                        r.Add(Path.GetFileNameWithoutExtension(f));
                }
            }
            catch { }
            return r;
        }
    }
}
