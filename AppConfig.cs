// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
//
// AppConfig.cs —— 运行时配置：读取 exe 同目录的 config.json（可选）
//   · 文件不存在或字段留空 → 全部走默认值（系统目录 / 临时目录 / 相对路径）
//   · 不写死任何机器相关的绝对路径
//   · 解析用自带的 MiniJson，零第三方依赖
using System;
using System.IO;
using System.Text;
using Mini;

namespace MSS
{
    public static class AppConfig
    {
        static bool _loaded = false;
        static string _dataDir = "";
        static string _debugDir = "";
        static string _sceneryDir = "";
        static string _sourceUrl = "";

        static void Ensure()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                if (!File.Exists(p)) return;
                JVal j = Json.Parse(File.ReadAllText(p, Encoding.UTF8));
                if (j == null) return;
                _dataDir = Clean(j.GetStr("dataDir", ""));
                _debugDir = Clean(j.GetStr("debugOutputDir", ""));
                _sceneryDir = Clean(j.GetStr("sceneryDir", ""));
                _sourceUrl = Clean(j.GetStr("sourceUrl", ""));
            }
            catch { }
        }

        static string Clean(string s)
        {
            if (s == null) return "";
            try { return Environment.ExpandEnvironmentVariables(s.Trim()); }
            catch { return s.Trim(); }
        }

        /// <summary>config.json 里显式配置的数据目录（未配置 = 空串）</summary>
        public static string DataDirOverride { get { Ensure(); return _dataDir; } }

        /// <summary>运行时数据目录（layout.json / 日志 / 素材默认放这里）。未配置 = %ProgramData%\LockShow</summary>
        public static string DataDir
        {
            get
            {
                Ensure();
                if (_dataDir.Length > 0) return _dataDir;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LockShow");
            }
        }

        /// <summary>调试输出目录（--dump / --shot / --uidump 的默认值）。未配置 = %TEMP%\LockShowPaper-dbg</summary>
        public static string DebugOutputDir
        {
            get
            {
                Ensure();
                if (_debugDir.Length > 0) return _debugDir;
                return Path.Combine(Path.GetTempPath(), "LockShowPaper-dbg");
            }
        }

        public static string SceneryDirOverride { get { Ensure(); return _sceneryDir; } }

        /// <summary>素材目录（视频/图片）。未配置 = &lt;数据目录&gt;\scenery</summary>
        public static string SceneryDir
        {
            get
            {
                Ensure();
                if (_sceneryDir.Length > 0) return _sceneryDir;
                return Path.Combine(DataDir, "scenery");
            }
        }

        /// <summary>可选的素材/源码镜像地址（scripts/fetch-assets.ps1 用）；留空 = 不联网</summary>
        public static string SourceUrl { get { Ensure(); return _sourceUrl; } }
    }
}
