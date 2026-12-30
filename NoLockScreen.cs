// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
// NoLockScreen.cs —— v1.3.1 P0-1：用【受支持的注册表策略】替代 ACL 篡改
//
// 背景（v1.3.0 及以前的做法，已废止）：
//   旧方案用  takeown  +  icacls /deny SYSTEM:(RX)
//   去改 C:\Windows\SystemApps\Microsoft.LockApp_...\LockApp.exe 的权限，
//   让系统锁屏 UWP 起不来。问题：① 杀软判黑（改系统目录 ACL + 抢所有权）
//   ② Windows 更新/系统修复会把权限还原 → 静默失效
//   ③ 卸载脚本靠"猜"还原（icacls /grant:r），实际经常还原不干净
//
// 现在的做法（受支持、可完全还原）：
//   HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization\NoLockScreen = 1
//   这是组策略 "Do not display the lock screen" 的落地注册表项，微软文档化行为，
//   不动系统文件、不抢所有权、重启后仍生效，删值即完全还原。
//
// 契约：
//   Apply()   : 环境自检 → 备份原值(存在/不存在都记) → 写 1 → 回读校验
//   Restore() : 按 install-state.json 还原（原来=1 写 1；原来不存在 → 删值）
//   备份文件  : %ProgramData%\LockShowPaper\install-state.json
//               {"noLockScreen":{"existed":bool,"value":int},"appliedAt":"...","appVersion":"1.3.1"}
//
// 所有注册表操作 try/catch + 落盘日志（%ProgramData%\LockShowPaper\install.log），
// 绝不静默失败。

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace MSS
{
    public static class NoLockScreen
    {
        public const string AppVersion = "1.3.1";
        public const string PolicyKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\Personalization";
        public const string ValueName = "NoLockScreen";

        // 退出码约定（mss.cmd 可直接判断）
        public const int RC_OK = 0;            // 成功
        public const int RC_UNSUPPORTED = 2;   // 环境不支持（域控 / 需 Ctrl+Alt+Del / 非管理员）
        public const int RC_FAILED = 3;        // 写注册表失败
        public const int RC_NO_BACKUP = 4;     // Restore 时找不到备份

        // ───────────────────────── 路径 ─────────────────────────
        static string StateDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "LockShowPaper");
            }
        }
        public static string StateFile { get { return Path.Combine(StateDir, "install-state.json"); } }
        public static string LogFile { get { return Path.Combine(StateDir, "install.log"); } }

        // ───────────────────────── 日志 ─────────────────────────
        public static void Log(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [nls] " + msg;
            try
            {
                Directory.CreateDirectory(StateDir);
                File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { /* 日志本身失败也不能让主流程崩 */ }
            try { Console.WriteLine(line); } catch { }
        }

        // ───────────────────────── 数据结构 ─────────────────────────
        public class CheckResult
        {
            public bool Supported = true;
            public string Reason = "";
            public List<string> Notes = new List<string>();
        }

        public class BackupState
        {
            public bool Existed;     // 写之前 HKLM 里有没有这个值
            public int Value;        // 有的话，原值是多少
        }

        // ───────────────────────── 环境自检 ─────────────────────────
        /// <summary>
        /// 判断这台机器能不能用 NoLockScreen 策略。不支持时给出人话原因，绝不"猜着写"。
        /// </summary>
        public static CheckResult CheckEnvironment()
        {
            CheckResult r = new CheckResult();

            // ① 必须管理员/SYSTEM（写 HKLM\SOFTWARE\Policies 需要）
            bool isAdmin = false;
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    isAdmin = new WindowsPrincipal(id).IsInRole(new SecurityIdentifier(
                        new byte[] { 1, 2, 0, 0, 0, 0, 0, 5, 32, 0, 0, 0, 32, 2, 0, 0 }, 0));   // 本地管理员组 SID S-1-5-32-544
            }
            catch (Exception ex) { Log("CheckEnvironment: 取当前身份失败: " + ex.Message); }
            if (!isAdmin)
            {
                r.Supported = false;
                r.Reason = "当前进程不是管理员/SYSTEM，无法写 HKLM 策略项。请以管理员身份运行。";
                return r;
            }

            // ② 域控：组策略会被域上推的 Personalization 策略覆盖，本地写值不可靠
            bool partOfDomain = false;
            string domainName = "";
            try
            {
                using (System.Management.ManagementObjectSearcher q =
                    new System.Management.ManagementObjectSearcher(
                        "SELECT PartOfDomain, Domain FROM Win32_ComputerSystem"))
                {
                    foreach (System.Management.ManagementObject mo in q.Get())
                    {
                        object pod = mo["PartOfDomain"];
                        if (pod is bool) partOfDomain = (bool)pod;
                        object dn = mo["Domain"];
                        if (dn != null) domainName = dn.ToString();
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                // 查不到不算不支持，只是失去该判据 —— 但要留痕
                Log("CheckEnvironment: WMI Win32_ComputerSystem 查询失败（跳过域控判据）: " + ex.Message);
            }
            if (partOfDomain)
            {
                r.Supported = false;
                r.Reason = "机器已加入域（" + (string.IsNullOrEmpty(domainName) ? "域" : domainName) + "），"
                         + "本地 Personalization 策略会被域组策略覆盖，本工具不做静默篡改。"
                         + "请联系域管理员下发 \"Do not display the lock screen\" 策略。";
                return r;
            }

            // ③ 安全登录（Ctrl+Alt+Del）：启用时锁屏界面由安全桌面接管，NoLockScreen 不生效
            bool cadRequired = false;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("DisableCAD", null);
                        if (v is int && (int)v == 0) cadRequired = true;   // DisableCAD=0 → 强制 CAD
                    }
                }
            }
            catch (Exception ex) { Log("CheckEnvironment: 读 DisableCAD 失败: " + ex.Message); }

            try
            {
                // LogonUI 侧：某些加固镜像会在此处加固（非权威判据，仅备注）
                using (RegistryKey k2 = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI", false))
                {
                    if (k2 != null && cadRequired)
                        Log("CheckEnvironment: LogonUI 键存在且 DisableCAD=0，确认按不支持处理");
                }
            }
            catch (Exception ex) { Log("CheckEnvironment: 读 LogonUI 失败: " + ex.Message); }

            if (cadRequired)
            {
                r.Supported = false;
                r.Reason = "系统启用了\"要求用户按 Ctrl+Alt+Del\"（DisableCAD=0）。"
                         + "该模式下锁屏由安全桌面接管，NoLockScreen 策略不会生效，故不写注册表。";
                return r;
            }

            // ④ OS 版本：NoLockScreen 策略需要 Win10 及以上
            //   ★ 不能用 Environment.OSVersion —— 本 exe 没有 win10 manifest，
            //     系统会做版本谎报，实测在这台 Win11 26300 上返回 6.2.9200（Win8）。
            //     改用注册表 CurrentMajorVersionNumber（Win10+ 必有），拿到真实大版本。
            try
            {
                int major = -1, minor = -1;
                using (RegistryKey k4 = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false))
                {
                    if (k4 != null)
                    {
                        object maj = k4.GetValue("CurrentMajorVersionNumber", null);
                        object min = k4.GetValue("CurrentMinorVersionNumber", null);
                        if (maj is int) major = (int)maj;
                        if (min is int) minor = (int)min;
                    }
                }
                string verText;
                if (major > 0) verText = major + "." + Math.Max(0, minor) + " (CurrentMajorVersionNumber)";
                else
                {
                    Version v = Environment.OSVersion.Version;
                    major = v.Major; minor = v.Minor;
                    verText = v + " (Environment.OSVersion, 无 manifest 时可能谎报)";
                }
                r.Notes.Add("OS=" + verText);
                if (major < 10)
                {
                    r.Supported = false;
                    r.Reason = "操作系统大版本 " + major + " 不支持 NoLockScreen 策略（需 Windows 10+）。";
                    return r;
                }
            }
            catch (Exception ex) { Log("CheckEnvironment: 读 OS 版本失败: " + ex.Message); }

            // ⑤ Windows 10/11 家庭版不含该策略 —— 无法可靠探测，写后回读 + 提示人工验证
            try
            {
                using (RegistryKey k3 = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false))
                {
                    if (k3 != null)
                    {
                        object ed = k3.GetValue("EditionID", null);
                        if (ed != null)
                        {
                            string e = ed.ToString();
                            r.Notes.Add("Edition=" + e);
                            if (e.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0
                                || e.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0)
                                r.Notes.Add("警告：疑似家庭版，Personalization 策略可能被忽略，写完后请用 Win+L 实测确认");
                        }
                    }
                }
            }
            catch (Exception ex) { Log("CheckEnvironment: 读 EditionID 失败: " + ex.Message); }

            return r;
        }

        // ───────────────────────── 读原值 ─────────────────────────
        static BackupState ReadCurrent(out bool keyExisted)
        {
            keyExisted = false;
            BackupState st = new BackupState();
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(PolicyKeyPath, false))
            {
                if (k == null) { st.Existed = false; return st; }
                keyExisted = true;
                object v = k.GetValue(ValueName, null);
                if (v == null) { st.Existed = false; return st; }
                st.Existed = true;
                try { st.Value = Convert.ToInt32(v); }
                catch (Exception ex)
                {
                    Log("ReadCurrent: 原值不是整数（" + v + "），按 0 记录: " + ex.Message);
                    st.Value = 0;
                }
            }
            return st;
        }

        // ───────────────────────── Apply ─────────────────────────
        /// <summary>
        /// 应用 NoLockScreen=1。返回退出码：0=成功，2=不支持，3=失败。
        /// </summary>
        public static int Apply()
        {
            Log("=== NoLockScreen.Apply 开始（v" + AppVersion + "）===");

            CheckResult chk = CheckEnvironment();
            foreach (string n in chk.Notes) Log("  环境: " + n);
            if (!chk.Supported)
            {
                Log("Apply: 不支持 —— " + chk.Reason);
                return RC_UNSUPPORTED;
            }

            bool keyExisted;
            BackupState cur;
            try { cur = ReadCurrent(out keyExisted); }
            catch (Exception ex)
            {
                Log("Apply: 读原值失败（拒绝在未知状态下写入）: " + ex.GetType().Name + ": " + ex.Message);
                return RC_FAILED;
            }
            Log("Apply: 原值 existed=" + cur.Existed + " value=" + (cur.Existed ? cur.Value.ToString() : "(无)")
                + " keyExisted=" + keyExisted);

            // ★ 备份：已有备份就不覆盖（重复 Apply 不能把"原值=1"当成原始状态存下来）
            bool haveOldBackup = File.Exists(StateFile);
            try
            {
                Directory.CreateDirectory(StateDir);
                if (haveOldBackup)
                {
                    Log("Apply: 已有备份 " + StateFile + " → 保留不动（避免用现值覆盖真正的原值）");
                }
                else
                {
                    StringBuilder sb = new StringBuilder();
                    sb.Append("{");
                    sb.Append("\"noLockScreen\":{");
                    sb.Append("\"existed\":").Append(cur.Existed ? "true" : "false").Append(",");
                    sb.Append("\"value\":").Append(cur.Value);
                    sb.Append("},");
                    sb.Append("\"appliedAt\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("\",");
                    sb.Append("\"appVersion\":\"").Append(AppVersion).Append("\"");
                    sb.Append("}");
                    File.WriteAllText(StateFile, sb.ToString(), new UTF8Encoding(false));
                    Log("Apply: 已写备份 " + StateFile + " → " + sb.ToString());
                }
            }
            catch (Exception ex)
            {
                // 备份失败绝不允许继续写 —— 否则将来无法还原
                Log("Apply: 备份失败，中止（不写注册表）: " + ex.GetType().Name + ": " + ex.Message);
                return RC_FAILED;
            }

            // 写值
            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(PolicyKeyPath))
                {
                    if (k == null)
                    {
                        Log("Apply: CreateSubKey 返回 null（" + PolicyKeyPath + "），写入失败");
                        return RC_FAILED;
                    }
                    k.SetValue(ValueName, 1, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex)
            {
                Log("Apply: 写 NoLockScreen=1 失败: " + ex.GetType().Name + ": " + ex.Message);
                return RC_FAILED;
            }

            // 回读校验（不信任 SetValue 的"没抛异常"）
            bool ok = false;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(PolicyKeyPath, false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue(ValueName, null);
                        ok = (v != null && Convert.ToInt32(v) == 1);
                        Log("Apply: 回读 NoLockScreen=" + (v == null ? "(null)" : v.ToString()) + " verify=" + ok);
                    }
                }
            }
            catch (Exception ex) { Log("Apply: 回读失败: " + ex.Message); }

            if (!ok)
            {
                Log("Apply: 回读校验不通过 → 判失败");
                return RC_FAILED;
            }

            Log("Apply: 成功。锁屏界面已由策略关闭；还原用 --lockpolicy-restore");
            return RC_OK;
        }

        // ───────────────────────── Restore ─────────────────────────
        /// <summary>
        /// 按备份还原。返回退出码：0=成功，4=无备份，3=失败。
        /// </summary>
        public static int Restore()
        {
            Log("=== NoLockScreen.Restore 开始 ===");

            if (!File.Exists(StateFile))
            {
                Log("Restore: 找不到备份 " + StateFile + " → 不做任何改动（无法判断原值，宁可不动）");
                return RC_NO_BACKUP;
            }

            BackupState st = new BackupState();
            try
            {
                string txt = File.ReadAllText(StateFile, Encoding.UTF8);
                Mini.JVal root = Mini.Json.Parse(txt);
                Mini.JVal nls = root == null ? null : root.GetObj("noLockScreen");
                if (nls == null)
                {
                    Log("Restore: 备份文件里没有 noLockScreen 节点 → 中止。内容=" + txt);
                    return RC_FAILED;
                }
                st.Existed = nls.GetBool("existed", false);
                st.Value = nls.GetInt("value", 0);
                Log("Restore: 备份 existed=" + st.Existed + " value=" + st.Value);
            }
            catch (Exception ex)
            {
                Log("Restore: 解析备份失败: " + ex.GetType().Name + ": " + ex.Message);
                return RC_FAILED;
            }

            try
            {
                if (st.Existed)
                {
                    using (RegistryKey k = Registry.LocalMachine.CreateSubKey(PolicyKeyPath))
                    {
                        if (k == null) { Log("Restore: CreateSubKey 失败"); return RC_FAILED; }
                        k.SetValue(ValueName, st.Value, RegistryValueKind.DWord);
                    }
                    Log("Restore: 已还原 NoLockScreen=" + st.Value);
                }
                else
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(PolicyKeyPath, true))
                    {
                        if (k == null)
                        {
                            Log("Restore: 策略键本来就不存在 → 原值=不存在，无需改动");
                        }
                        else
                        {
                            object v = k.GetValue(ValueName, null);
                            if (v == null) Log("Restore: 值本来就不存在 → 无需改动");
                            else { k.DeleteValue(ValueName, false); Log("Restore: 已删除 NoLockScreen（原值不存在）"); }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Restore: 还原失败: " + ex.GetType().Name + ": " + ex.Message);
                return RC_FAILED;
            }

            // 回读校验
            try
            {
                bool keyExisted;
                BackupState now = ReadCurrent(out keyExisted);
                bool match = (now.Existed == st.Existed) && (!st.Existed || now.Value == st.Value);
                Log("Restore: 回读 existed=" + now.Existed + " value=" + (now.Existed ? now.Value.ToString() : "(无)")
                    + " match=" + match);
                if (!match) { Log("Restore: 回读与备份不一致 → 判失败"); return RC_FAILED; }
            }
            catch (Exception ex) { Log("Restore: 回读失败: " + ex.Message); return RC_FAILED; }

            // 备份文件改名留档（不删，便于人工复盘）
            try
            {
                string done = StateFile + ".restored-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(StateFile, done);
                Log("Restore: 备份已归档为 " + done);
            }
            catch (Exception ex) { Log("Restore: 归档备份失败（不影响还原结果）: " + ex.Message); }

            Log("Restore: 成功。锁屏界面已交还系统。");
            return RC_OK;
        }

        // ───────────────────────── Status ─────────────────────────
        public static int Status()
        {
            Log("=== NoLockScreen.Status ===");
            CheckResult chk = CheckEnvironment();
            Log("支持=" + chk.Supported + (chk.Supported ? "" : " 原因=" + chk.Reason));
            foreach (string n in chk.Notes) Log("  环境: " + n);

            try
            {
                bool keyExisted;
                BackupState cur = ReadCurrent(out keyExisted);
                Log("当前 HKLM\\" + PolicyKeyPath + "\\" + ValueName + " = "
                    + (cur.Existed ? cur.Value.ToString() : "(不存在)")
                    + " / 策略键存在=" + keyExisted);
            }
            catch (Exception ex) { Log("读当前值失败: " + ex.Message); }

            if (File.Exists(StateFile))
            {
                try { Log("备份内容: " + File.ReadAllText(StateFile, Encoding.UTF8)); }
                catch (Exception ex) { Log("读备份失败: " + ex.Message); }
            }
            else Log("备份: 无（" + StateFile + " 不存在）");

            return RC_OK;
        }
    }
}
