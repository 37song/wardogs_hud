using System.Management;

using System;

using System.Collections.Generic;

using System.Diagnostics;

using System.Drawing;

using System.Drawing.Drawing2D;

using System.Drawing.Text;

using System.Globalization;

using System.IO;

using System.Runtime.InteropServices;

using System.Text;

using System.Text.RegularExpressions;

using System.Threading;

using System.Windows.Forms;

using Microsoft.Win32;

namespace WardogsProfitHudApp

{

static class Program

{

[DllImport("user32.dll")]

private static extern bool SetProcessDPIAware();

[STAThread]

static void Main()

{

// 기존에 백그라운드에 켜져 있던 동일 프로세스가 있다면 자동 정리 후 항상 새 창 기동

try

{

Process current = Process.GetCurrentProcess();

foreach (Process p in Process.GetProcessesByName(current.ProcessName))

{

if (p.Id != current.Id)

{

try { p.Kill(); } catch { }

}

}

}

catch { }

AppDomain.CurrentDomain.UnhandledException += (s, e) => {

try { File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "hud_crash.txt"), e.ExceptionObject.ToString()); } catch { }

};

Application.ThreadException += (s, e) => {

try { File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "hud_crash.txt"), e.Exception.ToString()); } catch { }

};

try { SetProcessDPIAware(); } catch { }

Application.EnableVisualStyles();

Application.SetCompatibleTextRenderingDefault(false);

try

{

Application.Run(new MainHudControlForm());

}

catch (Exception ex)

{

File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "hud_crash.txt"), ex.ToString());

}

}

}

// ==================== 스팀 실시간 내 매치 순손익 타임스탬프 직통 리더 ====================

// =========================================================================

// SteamWebProfitReader: Edge 내장 브라우저 자동 연동 (최종 완결판)

// =========================================================================

public class SteamWebProfitReader : IDisposable
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    private System.Net.HttpListener _listener;
    private System.Threading.Thread _listenThread;
    private System.Threading.Thread _watchdogThread;
    private volatile bool _running;
    private volatile bool _hasReceivedAnyData = false;
    private readonly object _lock = new object();
    private string _curVal = "";
    private string _curState = "frontend";
    private string _curFaction = "";
    private DateTime _lastReceived = DateTime.MinValue;
    private DateTime _lastHttpReceived = DateTime.MinValue;
    private static DateTime _lastLaunchTime = DateTime.MinValue;
    private int _primaryPort = 27060;
    private int _relayPort = 0;
    private static System.Diagnostics.Process _edgeProcess = null;

    public static string ProfileDir
    {
        get
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string dir = System.IO.Path.Combine(localApp, "WardogsSteamProfile");
            if (!System.IO.Directory.Exists(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
            }
            return dir;
        }
    }

    public static string StateFilePath
    {
        get { return System.IO.Path.Combine(ProfileDir, "sync_state.txt"); }
    }

    public static void SaveSyncState(string st, string val)
    {
        try
        {
            var utf8NoBom = new System.Text.UTF8Encoding(false);
            System.IO.File.WriteAllText(StateFilePath, (st ?? "") + "|" + (val ?? ""), utf8NoBom);
        }
        catch { }
    }

    private static bool IsZeroCurrency(string val)
    {
        if (string.IsNullOrEmpty(val)) return false;
        string digits = System.Text.RegularExpressions.Regex.Replace(val, @"[^\d]", "");
        if (string.IsNullOrEmpty(digits)) return false;
        for (int i = 0; i < digits.Length; i++)
        {
            if (digits[i] != '0') return false;
        }
        return true;
    }

    private void LoadInitialSyncState()
    {
        try
        {
            string cookiesPath = System.IO.Path.Combine(ProfileDir, @"Default\Network\Cookies");
            bool hasCookies = System.IO.File.Exists(cookiesPath);
            if (System.IO.File.Exists(StateFilePath))
            {
                string raw = System.IO.File.ReadAllText(StateFilePath, System.Text.Encoding.UTF8).Trim();
                string[] parts = raw.Split('|');
                string st = parts.Length > 0 ? parts[0] : "";
                string val = parts.Length > 1 ? parts[1] : "Main Menu";
                if (st == "logged_in" || st == "profit" || st == "loss" || st == "zero")
                {
                    if (st == "logged_in" || val == "메인메뉴" || val == "메인 메뉴" || val == "Main Menu")
                    {
                        _curState = "logged_in";
                        _curVal = "Main Menu";
                    }
                    else if (IsZeroCurrency(val) || st == "zero")
                    {
                        _curState = "zero";
                        _curVal = "$0";
                    }
                    else
                    {
                        _curState = st;
                        _curVal = string.IsNullOrEmpty(val) ? "Main Menu" : val;
                    }
                    _hasReceivedAnyData = true;
                    _lastReceived = DateTime.Now;
                    return;
                }
            }
            if (hasCookies)
            {
                _curState = "logged_in";
                _curVal = "Main Menu";
                _hasReceivedAnyData = true;
                _lastReceived = DateTime.Now;
            }
        }
        catch { }
    }

    public static string ExtensionDir
    {
        get
        {
            string ext = System.IO.Path.Combine(ProfileDir, "AutoSyncExtension");
            if (!System.IO.Directory.Exists(ext))
            {
                System.IO.Directory.CreateDirectory(ext);
            }
            return ext;
        }
    }

    public static string FindEdgeExe()
    {
        string p1 = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        if (System.IO.File.Exists(p1)) return p1;
        string p2 = @"C:\Program Files\Microsoft\Edge\Application\msedge.exe";
        if (System.IO.File.Exists(p2)) return p2;
        return "msedge.exe";
    }

    public static void EnsureDeveloperModeInProfile()
    {
        try
        {
            string defaultDir = System.IO.Path.Combine(ProfileDir, "Default");
            if (!System.IO.Directory.Exists(defaultDir))
            {
                System.IO.Directory.CreateDirectory(defaultDir);
            }
            var utf8NoBom = new System.Text.UTF8Encoding(false);
            string[] prefFiles = new string[]
            {
                System.IO.Path.Combine(defaultDir, "Preferences"),
                System.IO.Path.Combine(defaultDir, "Secure Preferences")
            };
            foreach (string file in prefFiles)
            {
                try
                {
                    if (!System.IO.File.Exists(file))
                    {
                        if (file.EndsWith("Preferences") && !file.EndsWith("Secure Preferences"))
                        {
                            System.IO.File.WriteAllText(file, "{\"extensions\":{\"ui\":{\"developer_mode\":true}}}", utf8NoBom);
                        }
                        continue;
                    }
                    string content = System.IO.File.ReadAllText(file, System.Text.Encoding.UTF8);
                    if (string.IsNullOrEmpty(content)) continue;
                    string updated = content;
                    updated = updated.Replace("\"developer_mode\":false", "\"developer_mode\":true");
                    updated = updated.Replace("\"developer_mode\": false", "\"developer_mode\": true");
                    updated = System.Text.RegularExpressions.Regex.Replace(
                        updated,
                        "\"disable_reasons\"\\s*:\\s*\\[[^\\]]+\\]",
                        "\"disable_reasons\":[],\"state\":1"
                    );
                    updated = System.Text.RegularExpressions.Regex.Replace(
                        updated,
                        "\"state\"\\s*:\\s*0",
                        "\"state\":1"
                    );
                    if (updated != content)
                    {
                        System.IO.File.WriteAllText(file, updated, utf8NoBom);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    public static void EnsureExtensionFiles()
    {
        try
        {
            string ext = ExtensionDir;
            string manifestPath = System.IO.Path.Combine(ext, "manifest.json");
            string bgPath = System.IO.Path.Combine(ext, "background.js");
            string contentPath = System.IO.Path.Combine(ext, "content.js");
            string manifestJson = "{\n" +
                "  \"manifest_version\": 3,\n" +
                "  \"name\": \"WARDOGS Auto Sync\",\n" +
                "  \"version\": \"1.2\",\n" +
                "  \"host_permissions\": [\"http://127.0.0.1/*\", \"http://localhost/*\"],\n" +
                "  \"background\": {\n" +
                "    \"service_worker\": \"background.js\"\n" +
                "  },\n" +
                "  \"content_scripts\": [{\n" +
                "    \"matches\": [\"https://steamcommunity.com/*\", \"https://login.steampowered.com/*\", \"https://*.steampowered.com/*\"],\n" +
                "    \"js\": [\"content.js\"],\n" +
                "    \"run_at\": \"document_idle\",\n" +
                "    \"all_frames\": false\n" +
                "  }]\n" +
                "}";
            string bgJs = "const PORTS = [27060, 49512, 49513];\n" +
                "function sendToHud(val, st) {\n" +
                "  const v = encodeURIComponent(val || '');\n" +
                "  const s = encodeURIComponent(st || '');\n" +
                "  for (let i = 0; i < PORTS.length; i++) {\n" +
                "    fetch('http://127.0.0.1:' + PORTS[i] + '/profit/?val=' + v + '&st=' + s, { mode: 'no-cors' }).catch(function(){});\n" +
                "  }\n" +
                "}\n" +
                "chrome.runtime.onMessage.addListener(function(msg) {\n" +
                "  if (msg && msg.st !== undefined) {\n" +
                "    sendToHud(msg.val, msg.st);\n" +
                "  }\n" +
                "});\n";
            string contentJs = "(function() {\n" +
                "  if (window !== window.top) return;\n" +
                "  const PORTS = [27060, 49512, 49513];\n" +
                "  const S = \"#friendslist-container > div > div.chat_main_flex.displayRow.Panel.Focusable > div.DropTarget.friendsListContainer.fullheight.Panel.Focusable > div > div.friendListHeaderContainer.titleBarContainer > div.currentUserContainer.ingame > div > div.labelHolder.ingame > div._9lhfreYH7b4- > div:nth-child(2)\";\n" +
                "  function sendData(val, st) {\n" +
                "    try {\n" +
                "      if (st === 'profit' && val) { document.title = 'Steam [WD:' + val + ']'; }\n" +
                "      else if (st === 'logged_in') { document.title = 'Steam [WD:Main Menu]'; }\n" +
                "      else if (st === 'login_required') { document.title = 'Steam [WD:LOGIN]'; }\n" +
                "    } catch(e) {}\n" +
                "    try { chrome.runtime.sendMessage({ val: val || '', st: st || '' }); } catch(e) {}\n" +
                "    try {\n" +
                "      const v = encodeURIComponent(val || '');\n" +
                "      const s = encodeURIComponent(st || '');\n" +
                "      for (let i = 0; i < PORTS.length; i++) {\n" +
                "        fetch('http://127.0.0.1:' + PORTS[i] + '/profit/?val=' + v + '&st=' + s, { mode: 'no-cors' }).catch(function(){});\n" +
                "      }\n" +
                "    } catch(e) {}\n" +
                "  }\n" +
                "  function checkStatus() {\n" +
                "    const href = window.location.href || '';\n" +
                "    const hasChatUi = !!(document.querySelector('.currentUserContainer') || document.querySelector('#friendslist-container') || document.querySelector('.friendsListContainer') || document.querySelector('.chat_main_flex'));\n" +
                "    const isLogin = (href.indexOf('/login') >= 0 || href.indexOf('login.steampowered.com') >= 0 || document.querySelector('input[type=\"password\"]') !== null) && !hasChatUi;\n" +
                "    if (isLogin) {\n" +
                "      sendData('', 'login_required');\n" +
                "      return;\n" +
                "    }\n" +
                "    if (window.location.hostname === 'steamcommunity.com' && window.location.pathname.indexOf('/chat') !== 0 && !isLogin) {\n" +
                "      const isLoggedOnCommunity = !!(document.querySelector('#account_pulldown') || document.querySelector('.user_avatar') || document.querySelector('.playerAvatar') || window.location.pathname.indexOf('/profiles/') === 0 || window.location.pathname.indexOf('/id/') === 0);\n" +
                "      if (isLoggedOnCommunity) {\n" +
                "        sendData('Main Menu', 'logged_in');\n" +
                "        window.location.replace('https://steamcommunity.com/chat?l=english');\n" +
                "        return;\n" +
                "      }\n" +
                "    }\n" +
                "    let txt = '';\n" +
                "    let el = document.querySelector(S);\n" +
                "    if (el && el.innerText && /^[+-]?\\s*\\$?[\\d,]+/.test(el.innerText.trim())) { txt = el.innerText.trim(); }\n" +
                "    else {\n" +
                "      const userBox = document.querySelector('.currentUserContainer.ingame .labelHolder') || document.querySelector('.currentUserContainer.ingame');\n" +
                "      if (userBox) {\n" +
                "        const divs = userBox.querySelectorAll('div, span');\n" +
                "        for (let i = 0; i < divs.length; i++) {\n" +
                "          if (divs[i].classList && divs[i].classList.contains('persona')) continue;\n" +
                "          const t = (divs[i].innerText || '').trim();\n" +
                "          if (/^[+-]?\\s*\\$[\\d,]+/.test(t) || /^[+-]\\s*\\$?[\\d,]+$/.test(t)) { txt = t; break; }\n" +
                "        }\n" +
                "      }\n" +
                "    }\n" +
                "    if (txt) {\n" +
                "      sendData(txt, 'profit');\n" +
                "    } else if (hasChatUi) {\n" +
                "      sendData('Main Menu', 'logged_in');\n" +
                "    } else {\n" +
                "      sendData('', 'connecting');\n" +
                "    }\n" +
                "  }\n" +
                "  setInterval(checkStatus, 1000);\n" +
                "  checkStatus();\n" +
                "})();";
            var utf8NoBom = new System.Text.UTF8Encoding(false);
            System.IO.File.WriteAllText(manifestPath, manifestJson, utf8NoBom);
            System.IO.File.WriteAllText(bgPath, bgJs, utf8NoBom);
            System.IO.File.WriteAllText(contentPath, contentJs, utf8NoBom);
        }
        catch { }
    }

    private void CheckEdgeWindowTitleFallback()
    {
        try
        {
            EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
            {
                try
                {
                    int len = GetWindowTextLength(hWnd);
                    if (len <= 0) return true;
                    var sb = new System.Text.StringBuilder(len + 1);
                    GetWindowText(hWnd, sb, sb.Capacity);
                    string title = sb.ToString();
                    if (string.IsNullOrEmpty(title)) return true;

                    int wdIdx = title.IndexOf("[WD:", StringComparison.Ordinal);
                    if (wdIdx >= 0)
                    {
                        int endIdx = title.IndexOf("]", wdIdx);
                        if (endIdx > wdIdx + 4)
                        {
                            string tag = title.Substring(wdIdx + 4, endIdx - (wdIdx + 4)).Trim();
                            lock (_lock)
                            {
                                if (tag == "LOGIN")
                                {
                                    if ((DateTime.Now - _lastHttpReceived).TotalSeconds > 3 || _curState == "login_required")
                                    {
                                        _curState = "login_required";
                                        _curVal = "";
                                        _lastReceived = DateTime.Now;
                                        _hasReceivedAnyData = true;
                                        SaveSyncState("login_required", "");
                                    }
                                }
                                else if (tag == "메인메뉴" || tag == "메인 메뉴" || tag == "MAIN" || tag == "Main Menu")
                                {
                                    _curVal = "Main Menu";
                                    _curState = "logged_in";
                                    _lastReceived = DateTime.Now;
                                    _hasReceivedAnyData = true;
                                    SaveSyncState("logged_in", "Main Menu");
                                }
                                else
                                {
                                    var m = System.Text.RegularExpressions.Regex.Match(tag, @"([+-]?\s*\$?[\d,]+)");
                                    if (m.Success)
                                    {
                                        string clean = m.Groups[1].Value.Replace(" ", "");
                                        if (IsZeroCurrency(clean))
                                        {
                                            _curVal = "$0";
                                            _curState = "zero";
                                        }
                                        else
                                        {
                                            _curVal = clean;
                                            _curState = clean.Contains("-") ? "loss" : "profit";
                                        }
                                        _lastReceived = DateTime.Now;
                                        _hasReceivedAnyData = true;
                                        SaveSyncState(_curState, _curVal);
                                    }
                                }
                            }
                            return false;
                        }
                    }
                    else if (title.Equals("Friends List", StringComparison.Ordinal) || title.StartsWith("Friends List -", StringComparison.Ordinal) || title.Equals("Friends & Chat", StringComparison.Ordinal) || title.StartsWith("Friends & Chat -", StringComparison.Ordinal) || title.Equals("친구 및 채팅", StringComparison.Ordinal) || title.StartsWith("친구 및 채팅 -", StringComparison.Ordinal))
                    {
                        lock (_lock)
                        {
                            if ((DateTime.Now - _lastHttpReceived).TotalSeconds > 4)
                            {
                                if (string.IsNullOrEmpty(_curVal)) _curVal = "Main Menu";
                                if (_curState == "login_required" || _curState == "frontend" || _curState == "connecting")
                                {
                                    _curState = "logged_in";
                                }
                                _lastReceived = DateTime.Now;
                                _hasReceivedAnyData = true;
                                SaveSyncState(_curState, _curVal);
                            }
                        }
                    }
                    else if (title.Equals("Sign In", StringComparison.Ordinal) || title.StartsWith("Sign In -", StringComparison.Ordinal) || title.Equals("Steam Sign In", StringComparison.Ordinal) || title.IndexOf("Sign in to Steam", StringComparison.OrdinalIgnoreCase) >= 0 || title.Equals("Steam에 로그인", StringComparison.Ordinal) || title.StartsWith("Steam에 로그인 -", StringComparison.Ordinal))
                    {
                        lock (_lock)
                        {
                            if ((DateTime.Now - _lastHttpReceived).TotalSeconds > 4)
                            {
                                _curState = "login_required";
                                _curVal = "";
                                _lastReceived = DateTime.Now;
                                _hasReceivedAnyData = true;
                                SaveSyncState("login_required", "");
                            }
                        }
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    public static bool IsEdgeAppRunning()
    {
        try
        {
            if (_edgeProcess != null && !_edgeProcess.HasExited)
            {
                return true;
            }
            using (var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedge.exe'"))
            {
                foreach (System.Management.ManagementObject obj in searcher.Get())
                {
                    object cmdObj = obj["CommandLine"];
                    if (cmdObj != null)
                    {
                        string cmd = cmdObj.ToString();
                        if (cmd.IndexOf("WardogsSteamProfile", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            cmd.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            int pid = Convert.ToInt32(obj["ProcessId"]);
                            try { _edgeProcess = System.Diagnostics.Process.GetProcessById(pid); } catch { }
                            return true;
                        }
                    }
                }
            }
        }
        catch { }
        return false;
    }

    public static void FocusExistingEdgeApp()
    {
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName("msedge");
            foreach (var p in procs)
            {
                try
                {
                    IntPtr hwnd = p.MainWindowHandle;
                    if (hwnd != IntPtr.Zero)
                    {
                        string title = p.MainWindowTitle;
                        if (!string.IsNullOrEmpty(title) && (title.IndexOf("Steam", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("Friends", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("Sign", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("친구", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("로그인", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            ShowWindow(hwnd, 9); // SW_RESTORE
                            SetForegroundWindow(hwnd);
                            return;
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    public static void KillExistingEdgeApp()
    {
        try
        {
            var pidsToKill = new System.Collections.Generic.List<int>();
            using (var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedge.exe'"))
            {
                foreach (System.Management.ManagementObject obj in searcher.Get())
                {
                    object cmdObj = obj["CommandLine"];
                    if (cmdObj != null && cmdObj.ToString().IndexOf("WardogsSteamProfile", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        pidsToKill.Add(Convert.ToInt32(obj["ProcessId"]));
                    }
                }
            }
            foreach (int pid in pidsToKill)
            {
                try
                {
                    var proc = System.Diagnostics.Process.GetProcessById(pid);
                    proc.Kill();
                    proc.WaitForExit(1000);
                }
                catch { }
            }
            _edgeProcess = null;
        }
        catch { }
    }

    public static void LaunchEdgeApp(bool showNormalWindow)
    {
        try
        {
            if (showNormalWindow)
            {
                KillExistingEdgeApp();
                System.Threading.Thread.Sleep(250);
            }
            else
            {
                if (IsEdgeAppRunning())
                {
                    return;
                }
            }
            EnsureDeveloperModeInProfile();
            EnsureExtensionFiles();
            string edge = FindEdgeExe();
            string profile = ProfileDir;
            string ext = ExtensionDir;
            string args = string.Format(
                "--user-data-dir=\"{0}\" --load-extension=\"{1}\" --no-first-run --no-default-browser-check --disable-extensions-file-access-check --disable-background-timer-throttling --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-features=BlockInsecurePrivateNetworkRequests,PrivateNetworkAccessSendPreflights,PrivateNetworkAccessRespectPreflightResults,LocalNetworkAccessCheck,DisableUnsupportedDeveloperExtensions,ExtensionDisableUnsupportedDeveloper --lang=en-US --app=https://steamcommunity.com/chat?l=english",
                profile, ext
            );
            var psi = new System.Diagnostics.ProcessStartInfo(edge, args);
            psi.WindowStyle = showNormalWindow ? System.Diagnostics.ProcessWindowStyle.Normal : System.Diagnostics.ProcessWindowStyle.Minimized;
            _lastLaunchTime = DateTime.Now;
            _edgeProcess = System.Diagnostics.Process.Start(psi);
        }
        catch { }
    }

    public static void ResetSteamLogin()
    {
        try
        {
            KillExistingEdgeApp();
            System.Threading.Thread.Sleep(500);
            try { if (System.IO.File.Exists(StateFilePath)) System.IO.File.Delete(StateFilePath); } catch { }
            string profile = ProfileDir;
            string defaultDir = System.IO.Path.Combine(profile, "Default");
            for (int r = 0; r < 5; r++)
            {
                if (!System.IO.Directory.Exists(defaultDir)) break;
                try
                {
                    System.IO.Directory.Delete(defaultDir, true);
                    break;
                }
                catch
                {
                    KillExistingEdgeApp();
                    System.Threading.Thread.Sleep(300);
                }
            }
            EnsureDeveloperModeInProfile();
            System.Windows.Forms.MessageBox.Show(
                "Steam login info has been reset.\nSign in again in the new window to resume live sync.",
                "Reset Complete",
                System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Information
            );
            LaunchEdgeApp(true);
        }
        catch (Exception ex)
        {
            System.Windows.Forms.MessageBox.Show("Reset Error: " + ex.Message, "Error");
        }
    }

    public bool IsWardogsRunning
    {
        get
        {
            try
            {
                var procs = System.Diagnostics.Process.GetProcessesByName("WardogsClient-Win64-Shipping");
                return procs != null && procs.Length > 0;
            }
            catch { return true; }
        }
    }

    public SteamWebProfitReader(int primaryPort, int relayPort = 0)
    {
        _primaryPort = primaryPort;
        _relayPort = relayPort;
        LoadInitialSyncState();
        StartListener();
        System.Threading.ThreadPool.QueueUserWorkItem((_) =>
        {
            System.Threading.Thread.Sleep(800);
            if (!IsEdgeAppRunning())
            {
                LaunchEdgeApp(false);
            }
        });
        _watchdogThread = new System.Threading.Thread(WatchdogLoop);
        _watchdogThread.IsBackground = true;
        _watchdogThread.Name = "EdgeKeepAliveWatchdog";
        _watchdogThread.Start();
    }

    private void WatchdogLoop()
    {
        while (_running)
        {
            System.Threading.Thread.Sleep(2500);
            if (!_running) break;
            try
            {
                CheckEdgeWindowTitleFallback();
                bool edgeRunning = IsEdgeAppRunning();
                if (!edgeRunning)
                {
                    if ((DateTime.Now - _lastLaunchTime).TotalSeconds >= 4)
                    {
                        LaunchEdgeApp(false);
                    }
                }
                else
                {
                    double sinceLaunch = (DateTime.Now - _lastLaunchTime).TotalSeconds;
                    double sinceRecv = (_lastReceived == DateTime.MinValue) ? sinceLaunch : (DateTime.Now - _lastReceived).TotalSeconds;
                    double sinceHttp = (_lastHttpReceived == DateTime.MinValue) ? sinceLaunch : (DateTime.Now - _lastHttpReceived).TotalSeconds;
                    if (sinceLaunch > 20 && sinceRecv > 20 && sinceHttp > 20)
                    {
                        KillExistingEdgeApp();
                        System.Threading.Thread.Sleep(300);
                        LaunchEdgeApp(false);
                    }
                }
            }
            catch { }
        }
    }

    private void StartListener()
    {
        int[] portsToTry = new int[] { 27060, 49512, 49513 };
        for (int retry = 0; retry < 3; retry++)
        {
            foreach (int p in portsToTry)
            {
                try
                {
                    var l = new System.Net.HttpListener();
                    l.Prefixes.Add(string.Format("http://127.0.0.1:{0}/", p));
                    l.Prefixes.Add(string.Format("http://127.0.0.1:{0}/profit/", p));
                    l.Start();
                    _listener = l;
                    _running = true;
                    _listenThread = new System.Threading.Thread(ListenLoop);
                    _listenThread.IsBackground = true;
                    _listenThread.Name = "SteamWebProfitReader_" + p;
                    _listenThread.Start();
                    return;
                }
                catch { }
            }
            System.Threading.Thread.Sleep(300);
        }
    }

    private void ListenLoop()
    {
        while (_running && _listener != null && _listener.IsListening)
        {
            try
            {
                var context = _listener.GetContext();
                System.Threading.ThreadPool.QueueUserWorkItem(ProcessRequest, context);
            }
            catch
            {
                if (!_running) break;
            }
        }
    }

    private static string ExtractUtf8QueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return "";
        string q = query.StartsWith("?") ? query.Substring(1) : query;
        string[] pairs = q.Split('&');
        string prefix = key + "=";
        for (int i = 0; i < pairs.Length; i++)
        {
            if (pairs[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string encoded = pairs[i].Substring(prefix.Length).Replace("+", "%20");
                try { return System.Uri.UnescapeDataString(encoded); } catch { return ""; }
            }
        }
        return "";
    }

    private void ProcessRequest(object state)
    {
        try
        {
            var context = (System.Net.HttpListenerContext)state;
            var req = context.Request;
            var resp = context.Response;
            resp.Headers.Add("Access-Control-Allow-Origin", "*");
            resp.Headers.Add("Access-Control-Allow-Methods", "GET, OPTIONS");
            resp.Headers.Add("Access-Control-Allow-Headers", "*");
            resp.Headers.Add("Access-Control-Allow-Private-Network", "true");
            if (req.HttpMethod == "OPTIONS")
            {
                resp.StatusCode = 204;
                resp.Close();
                return;
            }
            string rawQuery = req.Url != null ? req.Url.Query : "";
            string rawVal = ExtractUtf8QueryParam(rawQuery, "val");
            string st = ExtractUtf8QueryParam(rawQuery, "st");
            if (string.IsNullOrEmpty(st)) st = "frontend";
            string fac = ExtractUtf8QueryParam(rawQuery, "fac");
            string cleanVal = "";
            if (!string.IsNullOrEmpty(rawVal))
            {
                var match = System.Text.RegularExpressions.Regex.Match(rawVal, @"([+-]?\s*\$?[\d,]+)");
                if (match.Success)
                {
                    cleanVal = match.Groups[1].Value.Replace(" ", "");
                }
            }
            if (string.IsNullOrEmpty(cleanVal) && st == "profit")
            {
                st = "logged_in";
            }
            lock (_lock)
            {
                _lastHttpReceived = DateTime.Now;
                if (st == "login_required")
                {
                    _curState = "login_required";
                    _curVal = "";
                    _lastReceived = DateTime.Now;
                    _hasReceivedAnyData = true;
                    SaveSyncState("login_required", "");
                }
                else if (st == "logged_in" || st == "frontend")
                {
                    _curState = "logged_in";
                    _curVal = "Main Menu";
                    _lastReceived = DateTime.Now;
                    _hasReceivedAnyData = true;
                    SaveSyncState("logged_in", "Main Menu");
                }
                else if (st == "connecting")
                {
                    if (!_hasReceivedAnyData || _curState == "frontend")
                    {
                        _curState = "connecting";
                    }
                    _lastReceived = DateTime.Now;
                }
                else
                {
                    if (!string.IsNullOrEmpty(cleanVal))
                    {
                        if (IsZeroCurrency(cleanVal))
                        {
                            _curVal = "$0";
                            _curState = "zero";
                        }
                        else
                        {
                            _curVal = cleanVal;
                            _curState = cleanVal.Contains("-") ? "loss" : "profit";
                        }
                        _curFaction = fac;
                        _hasReceivedAnyData = true;
                        SaveSyncState(_curState, _curVal);
                    }
                    _lastReceived = DateTime.Now;
                }
            }
            byte[] buf = System.Text.Encoding.UTF8.GetBytes("OK");
            resp.ContentType = "text/plain";
            resp.ContentLength64 = buf.Length;
            resp.OutputStream.Write(buf, 0, buf.Length);
            resp.OutputStream.Close();
        }
        catch { }
    }

    public bool Poll(out string profitLossStr, out string stateStr, out string factionStr, out string gameStateStr, out ulong timestamp)
    {
        lock (_lock)
        {
            timestamp = (ulong)DateTime.UtcNow.Ticks;
            factionStr = _curFaction;
            gameStateStr = "playing";
            if (_curState == "login_required" || !_hasReceivedAnyData || (DateTime.Now - _lastReceived).TotalSeconds > 60)
            {
                profitLossStr = "Steam Login Required";
                stateStr = "login_required";
                return false;
            }
            if (!string.IsNullOrEmpty(_curVal))
            {
                profitLossStr = _curVal;
                stateStr = _curState;
                return true;
            }
            else
            {
                profitLossStr = "Main Menu";
                stateStr = "logged_in";
                return true;
            }
        }
    }

    public void Dispose()
    {
        _running = false;
        try { if (_listener != null && _listener.IsListening) _listener.Stop(); } catch { }
        try { if (_listener != null) _listener.Close(); } catch { }
        try { if (_listenThread != null) _listenThread.Abort(); } catch { }
        try { if (_watchdogThread != null) _watchdogThread.Abort(); } catch { }
        try { KillExistingEdgeApp(); } catch { }
    }
}





public class MainHudControlForm : Form

{

[DllImport("user32.dll")]

private static extern short GetAsyncKeyState(int vKey);

[DllImport("user32.dll")]

private static extern bool ReleaseCapture();

[DllImport("user32.dll")]

private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

private const int WM_NCLBUTTONDOWN = 0x00A1;

private const int HTCAPTION = 0x0002;

[DllImport("dwmapi.dll")]

private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

private const int VK_F7 = 0x76;

private const int VK_F8 = 0x77;

private volatile int hotkeyHudToggleVk = VK_F7;

private volatile int hotkeyHudLockVk = VK_F8;

private volatile int rebindSlot = 0;

private volatile bool rebindDuplicateWarning = false;

private long rebindRequestedAtMs = 0;

private const string RegistryKeyPath = @"Software\WardogsProfitHud";

private SteamWebProfitReader steamReader;

private ProfitHudOverlayForm hudOverlay;

private System.Windows.Forms.Timer pollTimer;

private Thread hotkeyThread;

private volatile bool isRunning = true;

private bool isHudVisible = true;

private bool isClickThrough = false;

private bool showHudBox = true;

private int hudFontSize = 16;

private int hudOpacityPercent = 90;

private Point hudPosition = new Point(30, 30);

private bool hasLastAmount = false;

private long lastAmountValue = 0;

private long lastDeltaValue = 0;

private DateTime lastDeltaTime = DateTime.MinValue;

private class MatchProfitRecord
{
    public int MatchNo;
    public long Amount;
    public string TimeText;
}

private readonly List<MatchProfitRecord> todayMatches = new List<MatchProfitRecord>();

private DateTime lastHistoryActivityTime = DateTime.MinValue;

private bool inActiveMatch = false;

private long activeMatchProfit = 0;

private int activeMatchTicks = 0;

private bool mainMenuWaiting = false;

private DateTime mainMenuFirstSeenUtc = DateTime.MinValue;

private Button btnTodayHistory;

private Form historyPopupForm;

private bool historyPopupTopMost = false;

private sealed class BorderlessPopupForm : Form
{
    public BorderlessPopupForm()
    {
        this.DoubleBuffered = true;
    }
}

private ListBox lstHistory;

private Label lblHistorySummary;

private long historyBestProfit = 0;

private long historyWorstLoss = 0;

private bool hasHistoryBest = false;

private bool hasHistoryWorst = false;

private GroupBox grpControls;

private Button btnToggleHud;

private Button btnToggleLock;

private NumericUpDown numFontSize, numOpacity;

private CheckBox chkShowBox;

private const int TitleBarHeight = 32;

private Panel pnlTitleBar;

private TitleActionButton btnTitlePin;

private TitleActionButton btnTitleMin;

private TitleActionButton btnTitleClose;

private Bitmap titleBarIconBmp;

private ToolTip hudToolTip = new ToolTip();

private sealed class TitleActionButton : Control
{
    public bool IsHovered { get; private set; }
    public bool IsPressed { get; private set; }

    public TitleActionButton()
    {
        this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.SetStyle(ControlStyles.Selectable, false);
        this.Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        IsHovered = true;
        this.Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        IsHovered = false;
        IsPressed = false;
        this.Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            IsPressed = true;
            this.Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (IsPressed)
        {
            IsPressed = false;
            this.Invalidate();
        }
    }
}

private Label lblLiveValuePreview;

private bool suppressEvents = false;

public MainHudControlForm()

{

this.Text = "WARDOGS Profit HUD";

try

{

Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

if (exeIcon != null) this.Icon = exeIcon;

}

catch { }

this.FormBorderStyle = FormBorderStyle.None;

this.MaximizeBox = false;

this.DoubleBuffered = true;

this.ClientSize = new Size(340, 294);

this.StartPosition = FormStartPosition.CenterScreen;

this.BackColor = Color.FromArgb(12, 12, 14);

this.ForeColor = Color.FromArgb(168, 174, 184);

this.Font = new Font("Segoe UI", 9f, FontStyle.Regular);

hudOverlay = new ProfitHudOverlayForm();

hudOverlay.PositionChangedByDrag += (newPos) =>

{

hudPosition = newPos;

SaveSettings();

};

hudOverlay.FontSizeChangedByWheel += (delta) =>

{

if (numFontSize != null)

{

int next = (int)numFontSize.Value + delta;

numFontSize.Value = Math.Max(numFontSize.Minimum, Math.Min(numFontSize.Maximum, next));

}

};

BuildUI();

LoadSettings();

ApplySettingsToHud();

steamReader = new SteamWebProfitReader(49513, 0);

pollTimer = new System.Windows.Forms.Timer();

pollTimer.Interval = 200;

pollTimer.Tick += PollTimer_Tick;

pollTimer.Start();

hotkeyThread = new Thread(HotkeyLoop) { IsBackground = true };

hotkeyThread.Start();

LoadTodayHistory();

PollTimer_Tick(null, EventArgs.Empty);

}

protected override void OnShown(EventArgs e)

{

base.OnShown(e);

this.BringToFront();

this.Activate();

}

protected override CreateParams CreateParams
{
    get
    {
        CreateParams cp = base.CreateParams;
        cp.Style |= 0x00020000; // WS_MINIMIZEBOX
        cp.Style |= 0x00080000; // WS_SYSMENU
        return cp;
    }
}

protected override void OnPaint(PaintEventArgs e)
{
    base.OnPaint(e);
    using (Pen borderPen = new Pen(Color.FromArgb(46, 48, 56), 1f))
    {
        e.Graphics.DrawRectangle(borderPen, 0, 0, this.ClientSize.Width - 1, this.ClientSize.Height - 1);
    }
}

protected override void OnHandleCreated(EventArgs e)

{

base.OnHandleCreated(e);

try

{

int useDark = 1;

if (DwmSetWindowAttribute(this.Handle, 20, ref useDark, sizeof(int)) != 0)

{

DwmSetWindowAttribute(this.Handle, 19, ref useDark, sizeof(int));

}

int cornerPref = 2;
DwmSetWindowAttribute(this.Handle, 33, ref cornerPref, sizeof(int));
int borderCol = 0x0038302E;
DwmSetWindowAttribute(this.Handle, 34, ref borderCol, sizeof(int));

}

catch { }

}

private void BuildCustomTitleBar(string titleText)
{
    foreach (Control ctrl in this.Controls)
    {
        ctrl.Top += TitleBarHeight;
    }
    this.ClientSize = new Size(this.ClientSize.Width, this.ClientSize.Height + TitleBarHeight);

    try
    {
        if (this.Icon != null)
        {
            titleBarIconBmp = this.Icon.ToBitmap();
        }
    }
    catch { }

    int barW = this.ClientSize.Width - 2;
    int barH = TitleBarHeight - 1;
    pnlTitleBar = new Panel()
    {
        Location = new Point(1, 1),
        Size = new Size(barW, barH),
        BackColor = Color.FromArgb(18, 19, 23)
    };

    int btnW = 38;
    int btnH = barH - 1;

    btnTitleClose = new TitleActionButton()
    {
        Size = new Size(btnW, btnH),
        Location = new Point(barW - btnW, 0),
        BackColor = pnlTitleBar.BackColor
    };
    btnTitleMin = new TitleActionButton()
    {
        Size = new Size(btnW, btnH),
        Location = new Point(barW - btnW * 2, 0),
        BackColor = pnlTitleBar.BackColor
    };
    btnTitlePin = new TitleActionButton()
    {
        Size = new Size(btnW, btnH),
        Location = new Point(barW - btnW * 3, 0),
        BackColor = pnlTitleBar.BackColor
    };

    pnlTitleBar.Paint += (s, pe) =>
    {
        Graphics g = pe.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        if (titleBarIconBmp != null)
        {
            g.DrawImage(titleBarIconBmp, new Rectangle(9, (barH - 16) / 2, 16, 16));
        }

        int textLeft = (titleBarIconBmp != null) ? 31 : 10;
        int textRight = btnTitlePin.Left - 6;
        if (textRight > textLeft)
        {
            Rectangle textRect = new Rectangle(textLeft, 0, textRight - textLeft, barH - 1);
            using (Font titleFont = new Font("Segoe UI", 9f, FontStyle.Regular))
            {
                TextRenderer.DrawText(
                    g,
                    titleText,
                    titleFont,
                    textRect,
                    Color.FromArgb(224, 228, 234),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        using (Pen sepPen = new Pen(Color.FromArgb(34, 36, 42), 1f))
        {
            g.DrawLine(sepPen, 0, barH - 1, barW, barH - 1);
        }
    };

    pnlTitleBar.MouseDown += (s, me) =>
    {
        if (me.Button == MouseButtons.Left)
        {
            ReleaseCapture();
            SendMessage(this.Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
    };

    btnTitlePin.Paint += (s, pe) =>
    {
        Graphics g = pe.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool pinned = this.TopMost;

        Color bg = pnlTitleBar.BackColor;
        if (pinned)
        {
            bg = btnTitlePin.IsPressed
                ? Color.FromArgb(20, 44, 66)
                : (btnTitlePin.IsHovered ? Color.FromArgb(32, 66, 96) : Color.FromArgb(24, 50, 74));
        }
        else if (btnTitlePin.IsPressed)
        {
            bg = Color.FromArgb(48, 52, 62);
        }
        else if (btnTitlePin.IsHovered)
        {
            bg = Color.FromArgb(36, 40, 48);
        }
        g.Clear(bg);

        GraphicsState st = g.Save();
        g.TranslateTransform(btnTitlePin.Width / 2f, btnTitlePin.Height / 2f);
        if (!pinned)
        {
            g.RotateTransform(35f);
        }

        PointF[] pinBody = new PointF[]
        {
            new PointF(-2.1f, -5.2f),
            new PointF(2.1f, -5.2f),
            new PointF(2.8f, 0.4f),
            new PointF(4.6f, 1.4f),
            new PointF(-4.6f, 1.4f),
            new PointF(-2.8f, 0.4f)
        };

        if (pinned)
        {
            Color pinCol = Color.FromArgb(105, 208, 255);
            using (SolidBrush br = new SolidBrush(pinCol))
            {
                g.FillPolygon(br, pinBody);
            }
            using (Pen capPen = new Pen(pinCol, 1.6f))
            {
                capPen.StartCap = LineCap.Round;
                capPen.EndCap = LineCap.Round;
                g.DrawLine(capPen, -3.2f, -5.2f, 3.2f, -5.2f);
            }
            using (Pen needlePen = new Pen(pinCol, 1.5f))
            {
                needlePen.StartCap = LineCap.Round;
                needlePen.EndCap = LineCap.Round;
                g.DrawLine(needlePen, 0f, 1.2f, 0f, 6.1f);
            }
        }
        else
        {
            Color pinCol = btnTitlePin.IsHovered ? Color.FromArgb(228, 232, 240) : Color.FromArgb(164, 172, 184);
            using (Pen p = new Pen(pinCol, 1.25f))
            {
                p.LineJoin = LineJoin.Round;
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawPolygon(p, pinBody);
                g.DrawLine(p, -3.2f, -5.2f, 3.2f, -5.2f);
                g.DrawLine(p, 0f, 1.4f, 0f, 6.0f);
            }
        }
        g.Restore(st);
    };

    btnTitleMin.Paint += (s, pe) =>
    {
        Graphics g = pe.Graphics;
        Color bg = btnTitleMin.IsPressed
            ? Color.FromArgb(48, 52, 62)
            : (btnTitleMin.IsHovered ? Color.FromArgb(36, 40, 48) : pnlTitleBar.BackColor);
        g.Clear(bg);
        Color fg = (btnTitleMin.IsHovered || btnTitleMin.IsPressed) ? Color.White : Color.FromArgb(200, 206, 214);
        using (Pen p = new Pen(fg, 1.2f))
        {
            float cy = (float)Math.Floor(btnTitleMin.Height / 2.0);
            float cx = btnTitleMin.Width / 2f;
            g.DrawLine(p, cx - 5f, cy, cx + 5f, cy);
        }
    };

    btnTitleClose.Paint += (s, pe) =>
    {
        Graphics g = pe.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color bg = btnTitleClose.IsPressed
            ? Color.FromArgb(165, 35, 25)
            : (btnTitleClose.IsHovered ? Color.FromArgb(196, 43, 28) : pnlTitleBar.BackColor);
        g.Clear(bg);
        Color fg = (btnTitleClose.IsHovered || btnTitleClose.IsPressed) ? Color.White : Color.FromArgb(200, 206, 214);
        using (Pen p = new Pen(fg, 1.35f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            float cx = btnTitleClose.Width / 2f;
            float cy = btnTitleClose.Height / 2f;
            g.DrawLine(p, cx - 4.2f, cy - 4.2f, cx + 4.2f, cy + 4.2f);
            g.DrawLine(p, cx + 4.2f, cy - 4.2f, cx - 4.2f, cy + 4.2f);
        }
    };

    btnTitlePin.Click += (s, e) =>
    {
        this.TopMost = !this.TopMost;
        UpdateTitlePinUI();
        SaveSettings();
    };
    btnTitleMin.Click += (s, e) => { this.WindowState = FormWindowState.Minimized; };
    btnTitleClose.Click += (s, e) => { this.Close(); };

    hudToolTip.SetToolTip(btnTitleMin, "Minimize");
    hudToolTip.SetToolTip(btnTitleClose, "Close");

    pnlTitleBar.Controls.Add(btnTitlePin);
    pnlTitleBar.Controls.Add(btnTitleMin);
    pnlTitleBar.Controls.Add(btnTitleClose);
    this.Controls.Add(pnlTitleBar);
    pnlTitleBar.BringToFront();

    this.FormClosed += (s, e) =>
    {
        if (titleBarIconBmp != null)
        {
            titleBarIconBmp.Dispose();
            titleBarIconBmp = null;
        }
    };
}

private void UpdateTitlePinUI()
{
    if (btnTitlePin != null && !btnTitlePin.IsDisposed)
    {
        btnTitlePin.Invalidate();
        if (hudToolTip != null)
        {
            hudToolTip.SetToolTip(btnTitlePin, this.TopMost ? "Unpin Window (Currently Always on Top)" : "Always on Top (Pin)");
        }
    }
}

private void BuildUI()

{

// 상단: 수익 숫자 나오던 네모 박스 복원

Panel pnlPreview = new Panel()

{

Location = new Point(14, 12),

Size = new Size(312, 52),

BackColor = Color.FromArgb(18, 18, 22),

BorderStyle = BorderStyle.FixedSingle

};

lblLiveValuePreview = new Label()

{

Dock = DockStyle.Fill,

TextAlign = ContentAlignment.MiddleCenter,

Font = new Font("Segoe UI", 13.5f, FontStyle.Bold),

Text = "Connecting to Steam...",

ForeColor = Color.FromArgb(200, 206, 216)

};

Label lblPreviewCredit = new Label()

{

Location = new Point(246, 30),

Size = new Size(60, 18),

TextAlign = ContentAlignment.BottomRight,

Font = new Font("Segoe UI", 9f, FontStyle.Bold),

Text = "by HIST",

ForeColor = Color.FromArgb(95, 102, 114),

BackColor = Color.FromArgb(18, 18, 22)

};

pnlPreview.Controls.Add(lblLiveValuePreview);

pnlPreview.Controls.Add(lblPreviewCredit);

lblPreviewCredit.BringToFront();

// 하단: HUD 오버레이 설정

grpControls = new GroupBox()

{

Text = "HUD Settings (F7: Show / F8: Lock)",

Font = new Font("Segoe UI", 9f, FontStyle.Bold),

Location = new Point(14, 72),

Size = new Size(312, 172),

ForeColor = Color.FromArgb(158, 164, 174)

};

btnToggleHud = new Button()

{

Text = "HUD ON (F7)",

Location = new Point(12, 24),

Size = new Size(140, 36),

Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),

FlatStyle = FlatStyle.Flat,

TextAlign = ContentAlignment.MiddleCenter,

BackColor = Color.FromArgb(24, 64, 38),

ForeColor = Color.FromArgb(168, 225, 184)

};

btnToggleHud.FlatAppearance.BorderColor = Color.FromArgb(48, 120, 72);

btnToggleHud.Click += (s, e) => ToggleHudVisible();
btnToggleHud.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) StartRebindHotkey(1); };

btnToggleLock = new Button()

{

Text = "Unlocked (F8)",

Location = new Point(160, 24),

Size = new Size(140, 36),

Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),

FlatStyle = FlatStyle.Flat,

TextAlign = ContentAlignment.MiddleCenter,

BackColor = Color.FromArgb(22, 22, 26),

ForeColor = Color.FromArgb(172, 178, 188)

};

btnToggleLock.FlatAppearance.BorderColor = Color.FromArgb(46, 48, 54);

btnToggleLock.Click += (s, e) => ToggleClickThrough();
btnToggleLock.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) StartRebindHotkey(2); };

Label lblFont = new Label() { Text = "Font Size:", Location = new Point(14, 72), AutoSize = true, Font = new Font("Segoe UI", 9f), ForeColor = Color.FromArgb(155, 160, 170) };

numFontSize = CreateNum(80, 69, 8, 60, 16, 1);

numFontSize.ValueChanged += (s, e) => { if (!suppressEvents) { hudFontSize = (int)numFontSize.Value; ApplySettingsToHud(); SaveSettings(); } };

numFontSize.MouseWheel += (s, e) => {

((HandledMouseEventArgs)e).Handled = true;

int delta = e.Delta > 0 ? 1 : -1;

int next = (int)numFontSize.Value + delta;

numFontSize.Value = Math.Max(numFontSize.Minimum, Math.Min(numFontSize.Maximum, next));

};

Label lblOpacity = new Label() { Text = "Opacity (%):", Location = new Point(154, 72), AutoSize = true, Font = new Font("Segoe UI", 9f), ForeColor = Color.FromArgb(155, 160, 170) };

numOpacity = CreateNum(238, 69, 15, 100, 90, 5);

numOpacity.ValueChanged += (s, e) => { if (!suppressEvents) { hudOpacityPercent = (int)numOpacity.Value; ApplySettingsToHud(); SaveSettings(); } };

numOpacity.MouseWheel += (s, e) => {

((HandledMouseEventArgs)e).Handled = true;

int delta = e.Delta > 0 ? 5 : -5;

int next = (int)numOpacity.Value + delta;

numOpacity.Value = Math.Max(numOpacity.Minimum, Math.Min(numOpacity.Maximum, next));

};

chkShowBox = new CheckBox()

{

Text = "Dark Background",

Location = new Point(14, 104),

AutoSize = true,

Font = new Font("Segoe UI", 9f),

ForeColor = Color.FromArgb(162, 168, 178),

Checked = true

};

chkShowBox.CheckedChanged += (s, e) => { if (!suppressEvents) { showHudBox = chkShowBox.Checked; ApplySettingsToHud(); SaveSettings(); } };

Label lblRebindHint = new Label()

{

Text = "* Right-Click: Rebind",

Location = new Point(164, 105),

AutoSize = true,

Font = new Font("Segoe UI", 9f),

ForeColor = Color.FromArgb(250, 210, 95)

};

btnTodayHistory = new Button()

{

Text = "Match History (0 games | $0)",

Location = new Point(12, 134),

Size = new Size(288, 28),

Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),

FlatStyle = FlatStyle.Flat,

BackColor = Color.FromArgb(22, 24, 30),

ForeColor = Color.FromArgb(175, 195, 220),

Cursor = Cursors.Hand

};

btnTodayHistory.FlatAppearance.BorderColor = Color.FromArgb(52, 58, 70);

btnTodayHistory.FlatAppearance.BorderSize = 1;

btnTodayHistory.Click += (s, e) => ShowTodayHistoryPopup();

grpControls.Controls.AddRange(new Control[]

{

btnToggleHud, btnToggleLock,

lblFont, numFontSize, lblOpacity, numOpacity,

chkShowBox, lblRebindHint, btnTodayHistory

});

this.Controls.Add(pnlPreview);

this.Controls.Add(grpControls);

        Button btnSteamLogin = new Button();

        btnSteamLogin.Text = "Steam Login (Right-Click: Switch / Reset)";

        btnSteamLogin.Font = new Font("Segoe UI", 9f, FontStyle.Bold);

        btnSteamLogin.BackColor = Color.FromArgb(31, 110, 165);

        btnSteamLogin.ForeColor = Color.White;

        btnSteamLogin.FlatStyle = FlatStyle.Flat;

        btnSteamLogin.FlatAppearance.BorderSize = 0;

        btnSteamLogin.Size = new Size(312, 32);

        btnSteamLogin.Location = new Point(14, 250);

        btnSteamLogin.Cursor = Cursors.Hand;

        btnSteamLogin.MouseDown += (s, me) => {

            if (me.Button == MouseButtons.Right) {

                if (MessageBox.Show("Switch to a different Steam account?\n(Current login session will be reset)", "Switch Account", MessageBoxButtons.YesNo) == DialogResult.Yes) {

                    SteamWebProfitReader.ResetSteamLogin();

                }

            } else {

                SteamWebProfitReader.LaunchEdgeApp(true);

            }

        };

        this.Controls.Add(btnSteamLogin);

        btnSteamLogin.BringToFront();

this.TopMost = false;

BuildCustomTitleBar(this.Text);

}

private NumericUpDown CreateNum(int x, int y, int min, int max, int val, int increment)

{

NumericUpDown num = new NumericUpDown()

{

Location = new Point(x, y),

Size = new Size(54, 23),

Font = new Font("Segoe UI", 9f),

Minimum = min,

Maximum = max,

Value = val,

Increment = increment,

DecimalPlaces = 0,

BackColor = Color.FromArgb(20, 20, 24),

ForeColor = Color.FromArgb(185, 192, 202),

BorderStyle = BorderStyle.FixedSingle,

TextAlign = HorizontalAlignment.Center

};

return num;

}

private void ToggleHudVisible()

{

isHudVisible = !isHudVisible;

ApplySettingsToHud();

SaveSettings();

}

private void ToggleClickThrough()

{

isClickThrough = !isClickThrough;

ApplySettingsToHud();

SaveSettings();

}

private static string FormatVkName(int vk)
{
    switch (vk)
    {
        case 0xBE: return ".";
        case 0xBC: return ",";
        case 0xBF: return "/";
        case 0xBA: return ";";
        case 0xDE: return "'";
        case 0xDB: return "[";
        case 0xDD: return "]";
        case 0xDC: return "\\";
        case 0xBD: return "-";
        case 0xBB: return "=";
        case 0xC0: return "`";
        case 0x20: return "Spc";
        case 0x09: return "Tab";
        case 0x0D: return "Ent";
        case 0x08: return "BS";
        case 0x14: return "Caps";
        case 0xA0: return "LShf";
        case 0xA1: return "RShf";
        case 0xA2: return "LCtl";
        case 0xA3: return "RCtl";
        case 0xA4: return "LAlt";
        case 0xA5: return "RAlt";
        case 0x2D: return "Ins";
        case 0x2E: return "Del";
        case 0x24: return "Home";
        case 0x23: return "End";
        case 0x21: return "PgUp";
        case 0x22: return "PgDn";
        case 0x25: return "←";
        case 0x26: return "↑";
        case 0x27: return "→";
        case 0x28: return "↓";
    }
    if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
    if (vk >= 0x60 && vk <= 0x69) return "N" + (vk - 0x60).ToString();
    string name = ((Keys)vk).ToString();
    return name.Length > 5 ? name.Substring(0, 5) : name;
}

private void StartRebindHotkey(int slot)
{
    rebindDuplicateWarning = false;
    if (rebindSlot == slot)
    {
        rebindSlot = 0;
    }
    else
    {
        rebindRequestedAtMs = Environment.TickCount;
        rebindSlot = slot;
    }
    ApplySettingsToHud();
}

private void ApplySettingsToHud()

{

if (grpControls != null)
{
    grpControls.Text = "HUD Settings (" + FormatVkName(hotkeyHudToggleVk) + ": Show / " + FormatVkName(hotkeyHudLockVk) + ": Lock)";
}

if (rebindSlot == 1)
{
    btnToggleHud.Text = rebindDuplicateWarning ? "Duplicate Key!" : "Press a key...";
    btnToggleHud.BackColor = Color.FromArgb(68, 52, 20);
    btnToggleHud.ForeColor = Color.FromArgb(245, 205, 110);
    btnToggleHud.FlatAppearance.BorderColor = Color.FromArgb(190, 140, 45);
}
else if (isHudVisible)

{

btnToggleHud.Text = "HUD ON (" + FormatVkName(hotkeyHudToggleVk) + ")";

btnToggleHud.BackColor = Color.FromArgb(24, 64, 38);

btnToggleHud.ForeColor = Color.FromArgb(168, 225, 184);

btnToggleHud.FlatAppearance.BorderColor = Color.FromArgb(48, 120, 72);

}

else

{

btnToggleHud.Text = "HUD OFF (" + FormatVkName(hotkeyHudToggleVk) + ")";

btnToggleHud.BackColor = Color.FromArgb(22, 22, 26);

btnToggleHud.ForeColor = Color.FromArgb(148, 154, 164);

btnToggleHud.FlatAppearance.BorderColor = Color.FromArgb(46, 48, 54);

}

if (rebindSlot == 2)
{
    btnToggleLock.Text = rebindDuplicateWarning ? "Duplicate Key!" : "Press a key...";
    btnToggleLock.BackColor = Color.FromArgb(68, 52, 20);
    btnToggleLock.ForeColor = Color.FromArgb(245, 205, 110);
    btnToggleLock.FlatAppearance.BorderColor = Color.FromArgb(190, 140, 45);
}
else if (isClickThrough)

{

btnToggleLock.Text = "Locked (" + FormatVkName(hotkeyHudLockVk) + ")";

btnToggleLock.BackColor = Color.FromArgb(62, 42, 18);

btnToggleLock.ForeColor = Color.FromArgb(245, 200, 125);

btnToggleLock.FlatAppearance.BorderColor = Color.FromArgb(130, 90, 36);

}

else

{

btnToggleLock.Text = "Unlocked (" + FormatVkName(hotkeyHudLockVk) + ")";

btnToggleLock.BackColor = Color.FromArgb(22, 22, 26);

btnToggleLock.ForeColor = Color.FromArgb(172, 178, 188);

btnToggleLock.FlatAppearance.BorderColor = Color.FromArgb(46, 48, 54);

}

hudOverlay.ConfigureHud(hudPosition, hudFontSize, hudOpacityPercent, showHudBox, isClickThrough, isHudVisible);

}

private void HotkeyLoop()

{

bool f7Prev = false;

bool f8Prev = false;

bool[] keyWaitPrev = new bool[256];

bool keyWaitInitialized = false;

while (isRunning)

{

if (rebindSlot != 0)
{
    if (!keyWaitInitialized)
    {
        for (int vk = 8; vk <= 0xFE; vk++)
            keyWaitPrev[vk] = (GetAsyncKeyState(vk) & 0x8000) != 0;
        keyWaitInitialized = true;
    }
    else if (Environment.TickCount - rebindRequestedAtMs > 150)
    {
        for (int vk = 8; vk <= 0xFE; vk++)
        {
            if (vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0xE5) continue;
            bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (down && !keyWaitPrev[vk])
            {
                if (vk == 0x1B)
                {
                    rebindSlot = 0;
                    rebindDuplicateWarning = false;
                    keyWaitInitialized = false;
                    if (!IsDisposed && IsHandleCreated)
                    {
                        this.BeginInvoke((Action)(() => ApplySettingsToHud()));
                    }
                }
                else if ((rebindSlot == 1 && hotkeyHudLockVk == vk) || (rebindSlot == 2 && hotkeyHudToggleVk == vk))
                {
                    rebindDuplicateWarning = true;
                    if (!IsDisposed && IsHandleCreated)
                    {
                        this.BeginInvoke((Action)(() => ApplySettingsToHud()));
                    }
                }
                else
                {
                    if (rebindSlot == 1) { hotkeyHudToggleVk = vk; f7Prev = true; }
                    else if (rebindSlot == 2) { hotkeyHudLockVk = vk; f8Prev = true; }
                    rebindSlot = 0;
                    rebindDuplicateWarning = false;
                    keyWaitInitialized = false;
                    if (!IsDisposed && IsHandleCreated)
                    {
                        this.BeginInvoke((Action)(() =>
                        {
                            ApplySettingsToHud();
                            SaveSettings();
                        }));
                    }
                }
                keyWaitPrev[vk] = down;
                break;
            }
            keyWaitPrev[vk] = down;
        }
    }
    Thread.Sleep(25);
    continue;
}
else
{
    keyWaitInitialized = false;
}

bool f7Down = (GetAsyncKeyState(hotkeyHudToggleVk) & 0x8000) != 0;

bool f8Down = (GetAsyncKeyState(hotkeyHudLockVk) & 0x8000) != 0;

if (f7Down && !f7Prev)

{

if (!IsDisposed && IsHandleCreated)

this.BeginInvoke((Action)ToggleHudVisible);

}

if (f8Down && !f8Prev)

{

if (!IsDisposed && IsHandleCreated)

this.BeginInvoke((Action)ToggleClickThrough);

}

f7Prev = f7Down;

f8Prev = f8Down;

Thread.Sleep(25);

}

}

private void PollTimer_Tick(object sender, EventArgs e)

{

EnsureSessionNotExpired();

string profitLoss;

string state;

string faction;

string gameState;

ulong ts;

bool found = steamReader.Poll(out profitLoss, out state, out faction, out gameState, out ts);

string displayText;

int sign = 0;

if (found && !string.IsNullOrEmpty(profitLoss) && profitLoss != "스팀 로그인 필요" && profitLoss != "Steam Login Required")

{

    if (profitLoss == "메인메뉴" || profitLoss == "메인 메뉴" || profitLoss == "Main Menu" || state == "logged_in" || state == "frontend")

    {

        if (inActiveMatch)

        {

            if (!mainMenuWaiting)

            {

                mainMenuWaiting = true;

                mainMenuFirstSeenUtc = DateTime.UtcNow;

            }

            else if ((DateTime.UtcNow - mainMenuFirstSeenUtc).TotalSeconds >= 6.0)

            {

                if (activeMatchProfit != 0)

                {

                    MatchProfitRecord rec = new MatchProfitRecord();

                    rec.MatchNo = todayMatches.Count + 1;

                    rec.Amount = activeMatchProfit;

                    rec.TimeText = DateTime.Now.ToString("HH:mm");

                    todayMatches.Add(rec);

                    lastHistoryActivityTime = DateTime.Now;

                    SaveTodayHistory();

                    RefreshHistoryPopup();

                }

                inActiveMatch = false;

                activeMatchProfit = 0;

                activeMatchTicks = 0;

                mainMenuWaiting = false;

            }

        }

        sign = 0;

        displayText = "Main Menu";

        hasLastAmount = false;

        lastDeltaValue = 0;

        if (hudOverlay != null && !hudOverlay.IsDisposed) hudOverlay.ClearDeltaEffect();

    }

    else if (profitLoss == "$0" || profitLoss == "+$0" || profitLoss == "-$0" || state == "zero")

    {

        mainMenuWaiting = false;

        sign = 0;

        displayText = "$0";

        inActiveMatch = true;

        activeMatchTicks++;

        activeMatchProfit = 0;

    }

    else if (state == "loss" || profitLoss.Contains("-"))

    {

        mainMenuWaiting = false;

        sign = -1;

        displayText = profitLoss;

        inActiveMatch = true;

        activeMatchTicks++;

    }

    else if (state == "profit" || profitLoss.Contains("+") || !profitLoss.Contains("-"))

    {

        mainMenuWaiting = false;

        sign = 1;

        string formatted = profitLoss.StartsWith("+") ? profitLoss : ("+" + profitLoss);

        displayText = formatted;

        inActiveMatch = true;

        activeMatchTicks++;

    }

    else

    {

        sign = 0;

        displayText = profitLoss;

    }

}

else

{

    displayText = "Steam Login Required";

    sign = 0;

}

string deltaText = "";

long newDeltaTriggered = 0;

long parsedAmount;

if (TryExtractSignedAmount(profitLoss, sign, out parsedAmount))

{

    if (inActiveMatch)

    {

        activeMatchProfit = parsedAmount;

        lastHistoryActivityTime = DateTime.Now;

    }

    if (hasLastAmount && inActiveMatch && parsedAmount != lastAmountValue)

    {

        lastDeltaValue = parsedAmount - lastAmountValue;

        lastDeltaTime = DateTime.UtcNow;

        newDeltaTriggered = lastDeltaValue;

    }

    lastAmountValue = parsedAmount;

    hasLastAmount = true;

}

if ((DateTime.UtcNow - lastDeltaTime).TotalSeconds <= 8.0 && lastDeltaValue != 0)

{

    deltaText = lastDeltaValue > 0

        ? string.Format("(+${0:N0})", lastDeltaValue)

        : string.Format("(-${0:N0})", Math.Abs(lastDeltaValue));

}

long completedSum = 0;

for (int i = 0; i < todayMatches.Count; i++)

{

    completedSum += todayMatches[i].Amount;

}

long liveTodayTotal = completedSum + (inActiveMatch ? activeMatchProfit : 0);

int liveMatchCount = todayMatches.Count + ((inActiveMatch && activeMatchProfit != 0) ? 1 : 0);

string todayTotalStr = FormatSignedDollar(liveTodayTotal);

string todayLine = string.Format("{0} ({1} {2})", todayTotalStr, liveMatchCount, liveMatchCount == 1 ? "game" : "games");

int todaySign = liveTodayTotal > 0 ? 1 : (liveTodayTotal < 0 ? -1 : 0);

if (btnTodayHistory != null)

{

    string btnText = string.Format("Match History ({0} {1} | {2})", liveMatchCount, liveMatchCount == 1 ? "game" : "games", todayTotalStr);

    if (btnTodayHistory.Text != btnText)

    {

        btnTodayHistory.Text = btnText;

    }

}

if (historyPopupForm != null && !historyPopupForm.IsDisposed)

{

    string titleText = FormatHistoryTitle(liveTodayTotal, liveMatchCount);

    if (historyPopupForm.Text != titleText)

    {

        historyPopupForm.Text = titleText;

    }

}

UpdateHudDisplay(displayText, "", sign, todayLine, todaySign);

if (newDeltaTriggered != 0 && hudOverlay != null && !hudOverlay.IsDisposed)

{

    hudOverlay.TriggerDeltaEffect(newDeltaTriggered);

}

}

private static bool TryExtractSignedAmount(string text, int sign, out long amount)

{

amount = 0;

if (string.IsNullOrEmpty(text)) return false;

Match m = Regex.Match(text, @"([\+\-])?\s*\$?\s*([\d,]+)");

if (!m.Success) return false;

string numStr = m.Groups[2].Value.Replace(",", "");

long parsed;

if (!long.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))

return false;

if (m.Groups[1].Value == "-" || sign < 0)

amount = -parsed;

else

amount = parsed;

return true;

}

private void UpdateHudDisplay(string mainText, string deltaText, int sign, string todayLine, int todaySign)

{

if (lblLiveValuePreview != null)

{

float prevFontSize = (mainText != null && mainText.Length >= 16) ? 12.5f : 15f;

if (Math.Abs(lblLiveValuePreview.Font.Size - prevFontSize) > 0.1f)

{

    lblLiveValuePreview.Font = new Font("Segoe UI", prevFontSize, FontStyle.Bold);

}

lblLiveValuePreview.Text = mainText;

bool isPreviewFlashing = (DateTime.UtcNow - lastDeltaTime).TotalSeconds <= 0.55 && lastDeltaValue != 0;

if (isPreviewFlashing) lblLiveValuePreview.ForeColor = lastDeltaValue > 0 ? Color.FromArgb(170, 255, 205) : Color.FromArgb(255, 175, 175);

else if (sign > 0) lblLiveValuePreview.ForeColor = Color.FromArgb(46, 230, 118);

else if (sign < 0) lblLiveValuePreview.ForeColor = Color.FromArgb(255, 85, 85);

else lblLiveValuePreview.ForeColor = Color.FromArgb(205, 212, 222);

}

hudOverlay.UpdateContent(mainText, deltaText, sign, todayLine, todaySign);

}

private static string FormatSignedDollar(long amount)

{

    if (amount > 0) return string.Format("+${0:N0}", amount);

    if (amount < 0) return string.Format("-${0:N0}", Math.Abs(amount));

    return "$0";

}

private string GetTodayHistoryFilePath()

{

    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WardogsProfitHud");

    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

    return Path.Combine(dir, "today_history.txt");

}

private void EnsureSessionNotExpired()

{

    if (!inActiveMatch && todayMatches.Count > 0 && lastHistoryActivityTime != DateTime.MinValue)

    {

        if ((DateTime.Now - lastHistoryActivityTime).TotalHours >= 6.0)

        {

            todayMatches.Clear();

            lastHistoryActivityTime = DateTime.MinValue;

            SaveTodayHistory();

            RefreshHistoryPopup();

        }

    }

}

private void LoadTodayHistory()

{

    todayMatches.Clear();

    lastHistoryActivityTime = DateTime.MinValue;

    try

    {

        string path = GetTodayHistoryFilePath();

        if (!File.Exists(path)) return;

        string[] lines = File.ReadAllLines(path, Encoding.UTF8);

        if (lines.Length == 0) return;

        string header = lines[0].Trim();

        DateTime savedTime;

        if (DateTime.TryParseExact(header, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out savedTime))

        {

            if ((DateTime.Now - savedTime).TotalHours >= 6.0) return;

            lastHistoryActivityTime = savedTime;

        }

        else if (DateTime.TryParseExact(header, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out savedTime))

        {

            if (savedTime.Date != DateTime.Now.Date) return;

            lastHistoryActivityTime = DateTime.Now;

        }

        else

        {

            return;

        }

        for (int i = 1; i < lines.Length; i++)

        {

            string line = lines[i].Trim();

            if (string.IsNullOrEmpty(line)) continue;

            string[] parts = line.Split('|');

            if (parts.Length >= 3)

            {

                int no;

                long amt;

                if (int.TryParse(parts[0], out no) && long.TryParse(parts[1], out amt) && amt != 0)

                {

                    MatchProfitRecord rec = new MatchProfitRecord();

                    rec.MatchNo = todayMatches.Count + 1;

                    rec.Amount = amt;

                    rec.TimeText = parts[2];

                    todayMatches.Add(rec);

                }

            }

        }

    }

    catch { }

}

private void SaveTodayHistory()

{

    try

    {

        string path = GetTodayHistoryFilePath();

        List<string> lines = new List<string>();

        DateTime stamp = lastHistoryActivityTime == DateTime.MinValue ? DateTime.Now : lastHistoryActivityTime;

        lines.Add(stamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

        for (int i = 0; i < todayMatches.Count; i++)

        {

            MatchProfitRecord r = todayMatches[i];

            lines.Add(string.Format("{0}|{1}|{2}", r.MatchNo, r.Amount, r.TimeText));

        }

        File.WriteAllLines(path, lines.ToArray(), Encoding.UTF8);

    }

    catch { }

}

private void PositionHistoryPopupNextToParent()

{

    if (historyPopupForm == null || historyPopupForm.IsDisposed) return;

    Rectangle workArea = Screen.FromControl(this).WorkingArea;

    int x = this.Right + 4;

    if (x + historyPopupForm.Width > workArea.Right)

    {

        int leftCandidate = this.Left - historyPopupForm.Width - 4;

        x = (leftCandidate >= workArea.Left) ? leftCandidate : (workArea.Right - historyPopupForm.Width);

    }

    int y = Math.Max(workArea.Top, Math.Min(this.Top, workArea.Bottom - historyPopupForm.Height));

    historyPopupForm.Location = new Point(x, y);

}

private static string FormatHistoryTitle(long amount, int count)

{

    string gWord = (count == 1) ? "game" : "games";

    if (amount > 0) return string.Format("Total + ${0:N0} ({1} {2})", amount, count, gWord);

    if (amount < 0) return string.Format("Total - ${0:N0} ({1} {2})", Math.Abs(amount), count, gWord);

    return string.Format("Total $0 ({0} {1})", count, gWord);

}

private string GetLiveHistoryTitle()

{

    long completedSum = 0;

    for (int i = 0; i < todayMatches.Count; i++)

    {

        completedSum += todayMatches[i].Amount;

    }

    long liveTodayTotal = completedSum + (inActiveMatch ? activeMatchProfit : 0);

    int liveMatchCount = todayMatches.Count + ((inActiveMatch && activeMatchProfit != 0) ? 1 : 0);

    return FormatHistoryTitle(liveTodayTotal, liveMatchCount);

}

private void ShowTodayHistoryPopup()

{

    if (historyPopupForm != null && !historyPopupForm.IsDisposed)

    {

        RefreshHistoryPopup();

        historyPopupForm.Text = GetLiveHistoryTitle();

        PositionHistoryPopupNextToParent();

        historyPopupForm.BringToFront();

        historyPopupForm.Activate();

        return;

    }

    historyPopupForm = new BorderlessPopupForm();

    historyPopupForm.Text = GetLiveHistoryTitle();

    historyPopupForm.FormBorderStyle = FormBorderStyle.None;

    historyPopupForm.ShowInTaskbar = false;

    historyPopupForm.ClientSize = new Size(304, 416);

    historyPopupForm.StartPosition = FormStartPosition.Manual;

    PositionHistoryPopupNextToParent();

    historyPopupForm.MaximizeBox = false;

    historyPopupForm.MinimizeBox = false;

    historyPopupForm.BackColor = Color.FromArgb(14, 16, 20);

    historyPopupForm.ForeColor = Color.FromArgb(215, 222, 232);

    historyPopupForm.TopMost = historyPopupTopMost;

    historyPopupForm.HandleCreated += (s, e) =>

    {

        try

        {

            int useDark = 1;

            if (DwmSetWindowAttribute(historyPopupForm.Handle, 20, ref useDark, sizeof(int)) != 0)

            {

                DwmSetWindowAttribute(historyPopupForm.Handle, 19, ref useDark, sizeof(int));

            }

            int cornerPref = 2;

            DwmSetWindowAttribute(historyPopupForm.Handle, 33, ref cornerPref, sizeof(int));

            int borderCol = 0x0038302E;

            DwmSetWindowAttribute(historyPopupForm.Handle, 34, ref borderCol, sizeof(int));

        }

        catch { }

    };

    historyPopupForm.Paint += (s, pe) =>

    {

        using (Pen bp = new Pen(Color.FromArgb(46, 48, 56), 1f))

        {

            pe.Graphics.DrawRectangle(bp, 0, 0, historyPopupForm.ClientSize.Width - 1, historyPopupForm.ClientSize.Height - 1);

        }

    };

    int histBarW = historyPopupForm.ClientSize.Width - 2;

    int histBarH = TitleBarHeight - 1;

    Panel pnlHistTitleBar = new Panel()

    {

        Location = new Point(1, 1),

        Size = new Size(histBarW, histBarH),

        BackColor = Color.FromArgb(18, 19, 23)

    };

    int histBtnW = 38;

    int histBtnH = histBarH - 1;

    TitleActionButton btnHistClose = new TitleActionButton()

    {

        Size = new Size(histBtnW, histBtnH),

        Location = new Point(histBarW - histBtnW, 0),

        BackColor = pnlHistTitleBar.BackColor

    };

    TitleActionButton btnHistPin = new TitleActionButton()

    {

        Size = new Size(histBtnW, histBtnH),

        Location = new Point(histBarW - histBtnW * 2, 0),

        BackColor = pnlHistTitleBar.BackColor

    };

    pnlHistTitleBar.Paint += (s, pe) =>

    {

        Graphics g = pe.Graphics;

        int textRight = btnHistPin.Left - 6;

        if (textRight > 10)

        {

            Rectangle textRect = new Rectangle(10, 0, textRight - 10, histBarH - 1);

            using (Font titleFont = new Font("Segoe UI", 9f, FontStyle.Regular))

            {

                TextRenderer.DrawText(

                    g,

                    historyPopupForm.Text,

                    titleFont,

                    textRect,

                    Color.FromArgb(224, 228, 234),

                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            }

        }

        using (Pen sepPen = new Pen(Color.FromArgb(34, 36, 42), 1f))

        {

            g.DrawLine(sepPen, 0, histBarH - 1, histBarW, histBarH - 1);

        }

    };

    pnlHistTitleBar.MouseDown += (s, me) =>

    {

        if (me.Button == MouseButtons.Left)

        {

            ReleaseCapture();

            SendMessage(historyPopupForm.Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);

        }

    };

    historyPopupForm.TextChanged += (s, e) =>

    {

        if (!pnlHistTitleBar.IsDisposed) pnlHistTitleBar.Invalidate();

    };

    btnHistPin.Paint += (s, pe) =>

    {

        Graphics g = pe.Graphics;

        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool pinned = historyPopupForm.TopMost;

        Color bg = pnlHistTitleBar.BackColor;

        if (pinned)

        {

            bg = btnHistPin.IsPressed

                ? Color.FromArgb(20, 44, 66)

                : (btnHistPin.IsHovered ? Color.FromArgb(32, 66, 96) : Color.FromArgb(24, 50, 74));

        }

        else if (btnHistPin.IsPressed) bg = Color.FromArgb(48, 52, 62);

        else if (btnHistPin.IsHovered) bg = Color.FromArgb(36, 40, 48);

        g.Clear(bg);

        GraphicsState st = g.Save();

        g.TranslateTransform(btnHistPin.Width / 2f, btnHistPin.Height / 2f);

        if (!pinned) g.RotateTransform(35f);

        PointF[] pinBody = new PointF[]

        {

            new PointF(-2.1f, -5.2f),

            new PointF(2.1f, -5.2f),

            new PointF(2.8f, 0.4f),

            new PointF(4.6f, 1.4f),

            new PointF(-4.6f, 1.4f),

            new PointF(-2.8f, 0.4f)

        };

        if (pinned)

        {

            Color pinCol = Color.FromArgb(105, 208, 255);

            using (SolidBrush br = new SolidBrush(pinCol)) g.FillPolygon(br, pinBody);

            using (Pen capPen = new Pen(pinCol, 1.6f))

            {

                capPen.StartCap = LineCap.Round;

                capPen.EndCap = LineCap.Round;

                g.DrawLine(capPen, -3.2f, -5.2f, 3.2f, -5.2f);

            }

            using (Pen needlePen = new Pen(pinCol, 1.5f))

            {

                needlePen.StartCap = LineCap.Round;

                needlePen.EndCap = LineCap.Round;

                g.DrawLine(needlePen, 0f, 1.2f, 0f, 6.1f);

            }

        }

        else

        {

            Color pinCol = btnHistPin.IsHovered ? Color.FromArgb(228, 232, 240) : Color.FromArgb(164, 172, 184);

            using (Pen p = new Pen(pinCol, 1.25f))

            {

                p.LineJoin = LineJoin.Round;

                p.StartCap = LineCap.Round;

                p.EndCap = LineCap.Round;

                g.DrawPolygon(p, pinBody);

                g.DrawLine(p, -3.2f, -5.2f, 3.2f, -5.2f);

                g.DrawLine(p, 0f, 1.4f, 0f, 6.0f);

            }

        }

        g.Restore(st);

    };

    btnHistClose.Paint += (s, pe) =>

    {

        Graphics g = pe.Graphics;

        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color bg = btnHistClose.IsPressed

            ? Color.FromArgb(165, 35, 25)

            : (btnHistClose.IsHovered ? Color.FromArgb(196, 43, 28) : pnlHistTitleBar.BackColor);

        g.Clear(bg);

        Color fg = (btnHistClose.IsHovered || btnHistClose.IsPressed) ? Color.White : Color.FromArgb(200, 206, 214);

        using (Pen p = new Pen(fg, 1.35f))

        {

            p.StartCap = LineCap.Round;

            p.EndCap = LineCap.Round;

            float cx = btnHistClose.Width / 2f;

            float cy = btnHistClose.Height / 2f;

            g.DrawLine(p, cx - 4.2f, cy - 4.2f, cx + 4.2f, cy + 4.2f);

            g.DrawLine(p, cx + 4.2f, cy - 4.2f, cx - 4.2f, cy + 4.2f);

        }

    };

    btnHistPin.Click += (s, e) =>

    {

        historyPopupTopMost = !historyPopupTopMost;

        historyPopupForm.TopMost = historyPopupTopMost;

        btnHistPin.Invalidate();

        if (hudToolTip != null)

        {

            hudToolTip.SetToolTip(btnHistPin, historyPopupTopMost ? "Unpin Window (Currently Always on Top)" : "Always on Top (Pin)");

        }

        SaveSettings();

    };

    btnHistClose.Click += (s, e) => historyPopupForm.Close();

    if (hudToolTip != null)

    {

        hudToolTip.SetToolTip(btnHistPin, historyPopupTopMost ? "Unpin Window (Currently Always on Top)" : "Always on Top (Pin)");

        hudToolTip.SetToolTip(btnHistClose, "Close");

    }

    pnlHistTitleBar.Controls.Add(btnHistPin);

    pnlHistTitleBar.Controls.Add(btnHistClose);

    lblHistorySummary = new Label();

    lblHistorySummary.Location = new Point(12, 42);

    lblHistorySummary.Size = new Size(280, 24);

    lblHistorySummary.TextAlign = ContentAlignment.MiddleCenter;

    lblHistorySummary.Font = new Font("Segoe UI", 9f, FontStyle.Bold);

    lblHistorySummary.ForeColor = Color.FromArgb(245, 210, 110);

    lstHistory = new ListBox();

    lstHistory.Location = new Point(12, 74);

    lstHistory.Size = new Size(280, 290);

    lstHistory.BackColor = Color.FromArgb(20, 22, 28);

    lstHistory.ForeColor = Color.FromArgb(220, 225, 235);

    lstHistory.BorderStyle = BorderStyle.FixedSingle;

    lstHistory.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);

    lstHistory.ItemHeight = 24;

    lstHistory.DrawMode = DrawMode.OwnerDrawFixed;

    lstHistory.DrawItem += (s, e) =>

    {

        e.DrawBackground();

        if (e.Index < 0 || e.Index >= lstHistory.Items.Count) return;

        string itemText = lstHistory.Items[e.Index].ToString();

        bool isBest = false;

        bool isWorst = false;

        if (e.Index >= 0 && e.Index < todayMatches.Count)

        {

            long amt = todayMatches[e.Index].Amount;

            if (hasHistoryBest && amt == historyBestProfit) isBest = true;

            else if (hasHistoryWorst && amt == historyWorstLoss) isWorst = true;

        }

        bool isSelected = (e.State & DrawItemState.Selected) != 0;

        Color rowBg;

        if (isBest) rowBg = isSelected ? Color.FromArgb(56, 48, 22) : Color.FromArgb(34, 29, 15);

        else if (isWorst) rowBg = isSelected ? Color.FromArgb(56, 26, 30) : Color.FromArgb(36, 18, 22);

        else rowBg = isSelected ? Color.FromArgb(36, 42, 54) : Color.FromArgb(20, 22, 28);

        Color textColor = Color.FromArgb(205, 212, 222);

        if (itemText.Contains("+$")) textColor = isBest ? Color.FromArgb(100, 248, 155) : Color.FromArgb(75, 230, 135);

        else if (itemText.Contains("-$")) textColor = isWorst ? Color.FromArgb(255, 118, 118) : Color.FromArgb(255, 105, 105);

        using (SolidBrush bgBrush = new SolidBrush(rowBg))

        {

            e.Graphics.FillRectangle(bgBrush, e.Bounds);

        }

        if (isBest || isWorst)

        {

            using (SolidBrush stripeBrush = new SolidBrush(isBest ? Color.FromArgb(255, 208, 64) : Color.FromArgb(238, 86, 86)))

            {

                e.Graphics.FillRectangle(stripeBrush, e.Bounds.X, e.Bounds.Y, 3, e.Bounds.Height);

            }

        }

        using (SolidBrush fgBrush = new SolidBrush(textColor))

        {

            e.Graphics.DrawString(itemText, lstHistory.Font, fgBrush, e.Bounds.X + 8, e.Bounds.Y + 3);

        }

        if (isBest || isWorst)

        {

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            float iconCenterX = e.Bounds.Right - 15f;

            if (isBest)

            {

                float ix = iconCenterX - 7f;

                float iy = e.Bounds.Y + (e.Bounds.Height - 10f) / 2f;

                PointF[] crownPts = new PointF[]

                {

                    new PointF(ix + 1.0f, iy + 8.6f),

                    new PointF(ix + 0.5f, iy + 2.4f),

                    new PointF(ix + 4.0f, iy + 5.4f),

                    new PointF(ix + 7.0f, iy + 1.1f),

                    new PointF(ix + 10.0f, iy + 5.4f),

                    new PointF(ix + 13.5f, iy + 2.4f),

                    new PointF(ix + 13.0f, iy + 8.6f)

                };

                using (SolidBrush crownBr = new SolidBrush(Color.FromArgb(255, 212, 68)))

                using (Pen crownPen = new Pen(Color.FromArgb(215, 155, 24), 0.9f))

                {

                    e.Graphics.FillPolygon(crownBr, crownPts);

                    e.Graphics.DrawPolygon(crownPen, crownPts);

                    e.Graphics.FillEllipse(crownBr, ix - 0.5f, iy + 1.2f, 2.2f, 2.2f);

                    e.Graphics.FillEllipse(crownBr, ix + 5.9f, iy - 0.1f, 2.2f, 2.2f);

                    e.Graphics.FillEllipse(crownBr, ix + 12.3f, iy + 1.2f, 2.2f, 2.2f);

                }

            }

            else

            {

                float ix = iconCenterX - 6f;

                float iy = e.Bounds.Y + (e.Bounds.Height - 12f) / 2f;

                using (SolidBrush boneBr = new SolidBrush(Color.FromArgb(228, 224, 232)))

                using (SolidBrush darkBr = new SolidBrush(rowBg))

                {

                    e.Graphics.FillEllipse(boneBr, ix + 1.0f, iy + 0.5f, 10.0f, 8.2f);

                    e.Graphics.FillRectangle(boneBr, ix + 3.2f, iy + 7.2f, 5.6f, 3.6f);

                    e.Graphics.FillEllipse(darkBr, ix + 2.7f, iy + 3.3f, 2.5f, 2.6f);

                    e.Graphics.FillEllipse(darkBr, ix + 6.8f, iy + 3.3f, 2.5f, 2.6f);

                    PointF[] nose = new PointF[] { new PointF(ix + 6.0f, iy + 6.1f), new PointF(ix + 5.2f, iy + 7.4f), new PointF(ix + 6.8f, iy + 7.4f) };

                    e.Graphics.FillPolygon(darkBr, nose);

                    e.Graphics.FillRectangle(darkBr, ix + 4.8f, iy + 8.6f, 0.9f, 2.2f);

                    e.Graphics.FillRectangle(darkBr, ix + 6.3f, iy + 8.6f, 0.9f, 2.2f);

                }

            }

        }

    };

    Button btnResetHistory = new Button();

    btnResetHistory.Text = "Reset";

    btnResetHistory.Location = new Point(12, 374);

    btnResetHistory.Size = new Size(134, 30);

    btnResetHistory.FlatStyle = FlatStyle.Flat;

    btnResetHistory.BackColor = Color.FromArgb(48, 24, 28);

    btnResetHistory.ForeColor = Color.FromArgb(235, 145, 145);

    btnResetHistory.FlatAppearance.BorderColor = Color.FromArgb(110, 46, 54);

    btnResetHistory.Cursor = Cursors.Hand;

    btnResetHistory.Click += (s, e) =>

    {

        if (MessageBox.Show(historyPopupForm, "Reset all recorded match history?", "Reset History", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)

        {

            todayMatches.Clear();

            lastHistoryActivityTime = DateTime.MinValue;

            SaveTodayHistory();

            RefreshHistoryPopup();

            PollTimer_Tick(null, EventArgs.Empty);

        }

    };

    Button btnCloseHistory = new Button();

    btnCloseHistory.Text = "Close";

    btnCloseHistory.Location = new Point(158, 374);

    btnCloseHistory.Size = new Size(134, 30);

    btnCloseHistory.FlatStyle = FlatStyle.Flat;

    btnCloseHistory.BackColor = Color.FromArgb(28, 32, 40);

    btnCloseHistory.ForeColor = Color.FromArgb(200, 208, 220);

    btnCloseHistory.FlatAppearance.BorderColor = Color.FromArgb(62, 68, 80);

    btnCloseHistory.Cursor = Cursors.Hand;

    btnCloseHistory.Click += (s, e) => historyPopupForm.Close();

    historyPopupForm.Controls.AddRange(new Control[] { pnlHistTitleBar, lblHistorySummary, lstHistory, btnResetHistory, btnCloseHistory });

    RefreshHistoryPopup();

    historyPopupForm.Show();

    historyPopupForm.BringToFront();

    historyPopupForm.Activate();

}

private void RefreshHistoryPopup()

{

    if (historyPopupForm == null || historyPopupForm.IsDisposed || lstHistory == null || lblHistorySummary == null) return;

    historyPopupForm.Text = GetLiveHistoryTitle();

    lstHistory.Items.Clear();

    long total = 0;

    long maxAmt = long.MinValue;

    long minAmt = long.MaxValue;

    for (int i = 0; i < todayMatches.Count; i++)

    {

        MatchProfitRecord r = todayMatches[i];

        total += r.Amount;

        if (r.Amount > maxAmt) maxAmt = r.Amount;

        if (r.Amount < minAmt) minAmt = r.Amount;

        lstHistory.Items.Add(string.Format("#{0}    ({1})    {2}", r.MatchNo, r.TimeText, FormatSignedDollar(r.Amount)));

    }

    hasHistoryBest = false;

    hasHistoryWorst = false;

    historyBestProfit = 0;

    historyWorstLoss = 0;

    if (todayMatches.Count == 1)

    {

        if (maxAmt > 0) { hasHistoryBest = true; historyBestProfit = maxAmt; }

        else if (minAmt < 0) { hasHistoryWorst = true; historyWorstLoss = minAmt; }

    }

    else if (todayMatches.Count >= 2)

    {

        if (maxAmt > minAmt)

        {

            hasHistoryBest = true;

            historyBestProfit = maxAmt;

            hasHistoryWorst = true;

            historyWorstLoss = minAmt;

        }

        else if (maxAmt > 0)

        {

            hasHistoryBest = true;

            historyBestProfit = maxAmt;

        }

        else if (minAmt < 0)

        {

            hasHistoryWorst = true;

            historyWorstLoss = minAmt;

        }

    }

    if (todayMatches.Count == 0)

    {

        lstHistory.Items.Add("No completed matches recorded yet.");

        lblHistorySummary.Text = "0 Games  |  Total $0  |  Avg $0";

    }

    else

    {

        long avg = total / todayMatches.Count;

        lblHistorySummary.Text = string.Format("{0} {1}  |  Total {2}  |  Avg {3}", todayMatches.Count, todayMatches.Count == 1 ? "Game" : "Games", FormatSignedDollar(total), FormatSignedDollar(avg));

    }

}

private void LoadSettings()

{

suppressEvents = true;

try

{

using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath))

{

if (key != null)

{

hudPosition.X = unchecked((int)Convert.ToInt64(key.GetValue("X", 30)));

hudPosition.Y = unchecked((int)Convert.ToInt64(key.GetValue("Y", 30)));

hudFontSize = Math.Max(8, Math.Min(60, Convert.ToInt32(key.GetValue("FontSize", 16))));

hudOpacityPercent = Math.Max(15, Math.Min(100, Convert.ToInt32(key.GetValue("Opacity", 90))));

showHudBox = Convert.ToInt32(key.GetValue("ShowBox", 1)) != 0;

isClickThrough = Convert.ToInt32(key.GetValue("ClickThrough", 0)) != 0;

isHudVisible = Convert.ToInt32(key.GetValue("HudVisible", 1)) != 0;

int savedHk;
savedHk = Convert.ToInt32(key.GetValue("HotkeyHudToggleVk", VK_F7));
if (savedHk >= 0x08 && savedHk <= 0xFE) hotkeyHudToggleVk = savedHk;
savedHk = Convert.ToInt32(key.GetValue("HotkeyHudLockVk", VK_F8));
if (savedHk >= 0x08 && savedHk <= 0xFE) hotkeyHudLockVk = savedHk;

numFontSize.Value = hudFontSize;

numOpacity.Value = hudOpacityPercent;

chkShowBox.Checked = showHudBox;

this.TopMost = Convert.ToInt32(key.GetValue("HudAppPinTopMost", 0)) != 0;

historyPopupTopMost = Convert.ToInt32(key.GetValue("HistoryPopupTopMost", 0)) != 0;

}

}

}

catch { }

suppressEvents = false;

UpdateTitlePinUI();

}

private void SaveSettings()

{

if (suppressEvents) return;

try

{

using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath))

{

if (key != null)

{

key.SetValue("X", hudPosition.X, RegistryValueKind.DWord);

key.SetValue("Y", hudPosition.Y, RegistryValueKind.DWord);

key.SetValue("FontSize", hudFontSize, RegistryValueKind.DWord);

key.SetValue("Opacity", hudOpacityPercent, RegistryValueKind.DWord);

key.SetValue("ShowBox", showHudBox ? 1 : 0, RegistryValueKind.DWord);

key.SetValue("ClickThrough", isClickThrough ? 1 : 0, RegistryValueKind.DWord);

key.SetValue("HudVisible", isHudVisible ? 1 : 0, RegistryValueKind.DWord);
key.SetValue("HotkeyHudToggleVk", hotkeyHudToggleVk, RegistryValueKind.DWord);
key.SetValue("HotkeyHudLockVk", hotkeyHudLockVk, RegistryValueKind.DWord);
key.SetValue("HudAppPinTopMost", this.TopMost ? 1 : 0, RegistryValueKind.DWord);
key.SetValue("HistoryPopupTopMost", historyPopupTopMost ? 1 : 0, RegistryValueKind.DWord);

}

}

}

catch { }

}

protected override void OnFormClosing(FormClosingEventArgs e)

{

isRunning = false;

if (pollTimer != null) pollTimer.Stop();

if (steamReader != null) steamReader.Dispose();

if (hudOverlay != null && !hudOverlay.IsDisposed) hudOverlay.Close();

if (historyPopupForm != null && !historyPopupForm.IsDisposed) historyPopupForm.Close();

base.OnFormClosing(e);

}

}

// ==================== 인게임 미니 HUD 오버레이 폼 ====================

public class ProfitHudOverlayForm : Form

{

private const int WS_EX_TRANSPARENT = 0x00000020;

private const int WS_EX_LAYERED = 0x00080000;

private const int WS_EX_TOOLWINDOW = 0x00000080;

private const int WS_EX_NOACTIVATE = 0x08000000;

private const int GWL_EXSTYLE = -20;

private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

private const uint SWP_NOMOVE = 0x0002;

private const uint SWP_NOSIZE = 0x0001;

private const uint SWP_NOACTIVATE = 0x08000000 | 0x0010;

private const uint LWA_COLORKEY = 0x00000001;

private const uint LWA_ALPHA = 0x00000002;

[DllImport("user32.dll")]

private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

[DllImport("user32.dll")]

private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

[DllImport("user32.dll")]

private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

[DllImport("user32.dll")]

private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

public event Action<Point> PositionChangedByDrag;

public event Action<int> FontSizeChangedByWheel;

private string mainText = "Steam Login Required";

private string deltaText = "";

private int sign = 0;

private string todayLineText = "$0 (0 games)";

private int todayLineSign = 0;

private int fontSize = 16;

private int opacityPercent = 90;

private bool showBox = true;

private bool clickThrough = false;

private bool isDragging = false;

private Point dragStartMouse;

private Point dragStartForm;

private static readonly Color KeyColor = Color.FromArgb(1, 2, 3);

private const uint KeyColorCr = 0x00030201;

private System.Windows.Forms.Timer animTimer;

private System.Diagnostics.Stopwatch animWatch = new System.Diagnostics.Stopwatch();

private long animDeltaValue = 0;

private string animDeltaText = "";

private bool isAnimActive = false;

private bool hasPaintedHoldFrame = false;

private const double SweepDurationSec = 0.38;

private const double FlashDurationSec = 0.48;

private const double FadeStartSec = 9.50;

private const double PopupDurationSec = 10.00;

public ProfitHudOverlayForm()

{

this.Text = "WARDOGS Profit HUD";

try

{

Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

if (exeIcon != null) this.Icon = exeIcon;

}

catch { }

this.FormBorderStyle = FormBorderStyle.None;

this.ShowInTaskbar = false;

this.StartPosition = FormStartPosition.Manual;

this.BackColor = Color.FromArgb(14, 16, 20);

this.DoubleBuffered = true;

this.TopMost = true;

this.Size = new Size(280, 48);

this.MouseDown += OnHudMouseDown;

this.MouseMove += OnHudMouseMove;

this.MouseUp += OnHudMouseUp;

this.MouseWheel += OnHudMouseWheel;

animTimer = new System.Windows.Forms.Timer();

animTimer.Interval = 15;

animTimer.Tick += OnAnimTick;

this.FormClosed += (s, e) =>

{

    if (animTimer != null)

    {

        animTimer.Stop();

        animTimer.Dispose();

        animTimer = null;

    }

};

}

public void TriggerDeltaEffect(long delta)

{

    if (delta == 0) return;

    animDeltaValue = delta;

    animDeltaText = delta > 0

        ? string.Format("+${0:N0} ↑", delta)

        : string.Format("-${0:N0} ↓", Math.Abs(delta));

    animWatch.Reset();

    animWatch.Start();

    isAnimActive = true;

    hasPaintedHoldFrame = false;

    RecalculateSizeAndRepaint();

    if (animTimer != null)

    {

        animTimer.Interval = 15;

        if (!animTimer.Enabled) animTimer.Start();

    }

}

public void ClearDeltaEffect()

{

    if (!isAnimActive && string.IsNullOrEmpty(animDeltaText)) return;

    isAnimActive = false;

    hasPaintedHoldFrame = false;

    animDeltaValue = 0;

    animDeltaText = "";

    animWatch.Stop();

    if (animTimer != null && animTimer.Enabled)

    {

        animTimer.Stop();

    }

    RecalculateSizeAndRepaint();

}

private void OnAnimTick(object sender, EventArgs e)

{

    double elapsed = animWatch.Elapsed.TotalSeconds;

    if (elapsed >= PopupDurationSec)

    {

        isAnimActive = false;

        hasPaintedHoldFrame = false;

        animDeltaValue = 0;

        animDeltaText = "";

        animWatch.Stop();

        if (animTimer != null) animTimer.Stop();

        RecalculateSizeAndRepaint();

        return;

    }

    bool inMotionPhase = (elapsed <= FlashDurationSec + 0.04) || (elapsed >= FadeStartSec - 0.04);

    int targetInterval = inMotionPhase ? 15 : 120;

    if (animTimer != null && animTimer.Interval != targetInterval)

    {

        animTimer.Interval = targetInterval;

    }

    if (inMotionPhase || !hasPaintedHoldFrame)

    {

        if (!inMotionPhase) hasPaintedHoldFrame = true;

        this.Invalidate();

    }

}

private static Color BlendColor(Color from, Color to, float ratio)

{

    if (ratio <= 0f) return from;

    if (ratio >= 1f) return to;

    int r = (int)Math.Round(from.R + (to.R - from.R) * ratio);

    int g = (int)Math.Round(from.G + (to.G - from.G) * ratio);

    int b = (int)Math.Round(from.B + (to.B - from.B) * ratio);

    return Color.FromArgb(Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));

}

protected override CreateParams CreateParams

{

get

{

CreateParams cp = base.CreateParams;

cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;

if (clickThrough) cp.ExStyle |= WS_EX_TRANSPARENT;

return cp;

}

}

protected override bool ShowWithoutActivation

{

get { return true; }

}

public void ConfigureHud(Point pos, int fSize, int opacity, bool box, bool isClickThrough, bool visible)

{

this.Location = pos;

this.fontSize = fSize;

this.opacityPercent = opacity;

this.showBox = box;

this.clickThrough = isClickThrough;

this.Cursor = isClickThrough ? Cursors.Default : Cursors.SizeAll;

if (visible && !this.Visible)

{

this.Show();

}

else if (!visible && this.Visible)

{

this.Hide();

}

ApplyWindowStyles();

RecalculateSizeAndRepaint();

}

public void UpdateContent(string text, string delta, int s, string todayText, int todayS)

{

if (mainText == text && deltaText == delta && sign == s && todayLineText == todayText && todayLineSign == todayS) return;

mainText = text;

deltaText = delta;

sign = s;

todayLineText = todayText ?? "";

todayLineSign = todayS;

RecalculateSizeAndRepaint();

}

private void ApplyWindowStyles()

{

if (!this.IsHandleCreated) return;

int exStyle = GetWindowLong(this.Handle, GWL_EXSTYLE);

exStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;

if (clickThrough)

exStyle |= WS_EX_TRANSPARENT;

else

exStyle &= ~WS_EX_TRANSPARENT;

SetWindowLong(this.Handle, GWL_EXSTYLE, exStyle);

byte alpha = (byte)Math.Max(30, Math.Min(255, (int)Math.Round(255.0 * opacityPercent / 100.0)));

if (showBox)

{

this.BackColor = Color.FromArgb(14, 16, 20);

SetLayeredWindowAttributes(this.Handle, 0, alpha, LWA_ALPHA);

}

else

{

this.BackColor = KeyColor;

SetLayeredWindowAttributes(this.Handle, KeyColorCr, alpha, LWA_COLORKEY | LWA_ALPHA);

}

SetWindowPos(this.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

}

private void RecalculateSizeAndRepaint()

{

if (!this.IsHandleCreated) return;

using (Graphics g = this.CreateGraphics())

using (Font mainFont = new Font("Segoe UI", fontSize, FontStyle.Bold))

using (Font subFont = new Font("Segoe UI", Math.Max(9f, fontSize * 0.68f), FontStyle.Bold))

using (Font todayFont = new Font("Segoe UI", Math.Max(8.5f, fontSize * 0.62f), FontStyle.Regular))

{

string prefix = "";

string effectiveDelta = !string.IsNullOrEmpty(animDeltaText) ? animDeltaText : deltaText;

SizeF mainSz = g.MeasureString(prefix + mainText, mainFont);

SizeF subSz = string.IsNullOrEmpty(effectiveDelta) ? SizeF.Empty : g.MeasureString(effectiveDelta, subFont);

SizeF todaySz = string.IsNullOrEmpty(todayLineText) ? SizeF.Empty : g.MeasureString(todayLineText, todayFont);

int deltaPadW = string.IsNullOrEmpty(effectiveDelta) ? 24 : (int)Math.Ceiling(subSz.Width + 32f);

int line1W = (int)Math.Ceiling(mainSz.Width) + deltaPadW;

int line2W = string.IsNullOrEmpty(todayLineText) ? 0 : (int)Math.Ceiling(todaySz.Width + 24);

int w = Math.Max(48, Math.Max(line1W, line2W));

int line1H = (int)Math.Ceiling(Math.Max(mainSz.Height, subSz.Height));

int h = string.IsNullOrEmpty(todayLineText)
    ? Math.Max(28, line1H + 10)
    : Math.Max(36, line1H + (int)Math.Ceiling(todaySz.Height) + 12);

if (this.Width != w || this.Height != h)

{

this.Size = new Size(w, h);

}

}

this.Invalidate();

}

protected override void OnPaint(PaintEventArgs e)

{

base.OnPaint(e);

Graphics g = e.Graphics;

Color mainColor;

Color accentBorder;

string prefix;

if (sign > 0)

{

mainColor = Color.FromArgb(46, 235, 122);

accentBorder = Color.FromArgb(40, 160, 88);

prefix = "";

}

else if (sign < 0)

{

mainColor = Color.FromArgb(255, 88, 88);

accentBorder = Color.FromArgb(180, 56, 56);

prefix = "";

}

else

{

mainColor = Color.FromArgb(220, 226, 236);

accentBorder = Color.FromArgb(65, 72, 84);

prefix = "";

}

double animElapsed = isAnimActive ? animWatch.Elapsed.TotalSeconds : 999.0;

bool hasDeltaAnim = isAnimActive && animDeltaValue != 0 && animElapsed < PopupDurationSec;

float flashRatio = 0f;

if (hasDeltaAnim && animElapsed < FlashDurationSec)

{

    float t = (float)(animElapsed / FlashDurationSec);

    flashRatio = (1f - t) * (1f - t);

}

Color flashHighlight = animDeltaValue > 0 ? Color.FromArgb(205, 255, 225) : Color.FromArgb(255, 205, 205);

Color drawMainColor = (flashRatio > 0.01f) ? BlendColor(mainColor, flashHighlight, flashRatio * 0.75f) : mainColor;

if (showBox)

{

g.SmoothingMode = SmoothingMode.AntiAlias;

g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

if (flashRatio > 0.01f)

{

    Color glowBase = animDeltaValue > 0 ? Color.FromArgb(18, 52, 34) : Color.FromArgb(60, 20, 24);

    Color bgWash = BlendColor(Color.FromArgb(14, 16, 20), glowBase, flashRatio);

    using (SolidBrush bgBr = new SolidBrush(bgWash))

    {

        g.FillRectangle(bgBr, 0, 0, this.ClientSize.Width, this.ClientSize.Height);

    }

}

if (hasDeltaAnim && animElapsed < SweepDurationSec)

{

    int cw = this.ClientSize.Width;

    int ch = this.ClientSize.Height;

    if (cw > 12 && ch > 6)

    {

        float st = (float)(animElapsed / SweepDurationSec);

        float ease = 1f - (1f - st) * (1f - st);

        float bandW = Math.Max(36f, cw * 0.30f);

        float halfW = bandW * 0.5f;

        float center = -halfW - ch * 0.4f + (cw + bandW + ch * 0.8f) * ease;

        float env = (float)Math.Sin(st * Math.PI);

        int sweepAlpha = Math.Max(0, Math.Min(92, (int)Math.Round(78f * env)));

        if (sweepAlpha > 1)

        {

            Color sweepBase = animDeltaValue > 0 ? Color.FromArgb(150, 255, 200) : Color.FromArgb(255, 145, 145);

            GraphicsState clipSt = g.Save();

            g.SetClip(new Rectangle(4, 1, cw - 5, ch - 2));

            g.TranslateTransform(center, ch * 0.5f);

            g.RotateTransform(22f);

            using (LinearGradientBrush lgb = new LinearGradientBrush(

                new PointF(-halfW, 0f),

                new PointF(halfW, 0f),

                Color.FromArgb(0, sweepBase),

                Color.FromArgb(0, sweepBase)))

            {

                ColorBlend cb = new ColorBlend(3);

                cb.Positions = new float[] { 0f, 0.5f, 1f };

                cb.Colors = new Color[]

                {

                    Color.FromArgb(0, sweepBase),

                    Color.FromArgb(sweepAlpha, sweepBase),

                    Color.FromArgb(0, sweepBase)

                };

                lgb.InterpolationColors = cb;

                g.FillRectangle(lgb, -halfW, -ch * 1.6f, bandW, ch * 3.2f);

            }

            g.Restore(clipSt);

        }

    }

}

Color barCol = (flashRatio > 0.01f)

    ? BlendColor(mainColor, animDeltaValue > 0 ? Color.FromArgb(140, 255, 190) : Color.FromArgb(255, 145, 145), flashRatio)

    : mainColor;

using (SolidBrush barBrush = new SolidBrush(barCol))

{

g.FillRectangle(barBrush, 0, 0, 4, this.ClientSize.Height);

}

Color baseBorder = clickThrough ? accentBorder : Color.FromArgb(110, 150, 220);

Color drawBorder = (flashRatio > 0.01f) ? BlendColor(baseBorder, barCol, flashRatio) : baseBorder;

using (Pen borderPen = new Pen(drawBorder, 1f))

{

g.DrawRectangle(borderPen, 0, 0, this.ClientSize.Width - 1, this.ClientSize.Height - 1);

}

}

else

{

g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;

}

using (Font mainFont = new Font("Segoe UI", fontSize, FontStyle.Bold))

using (Font subFont = new Font("Segoe UI", Math.Max(9f, fontSize * 0.68f), FontStyle.Bold))

using (Font todayFont = new Font("Segoe UI", Math.Max(8.5f, fontSize * 0.62f), FontStyle.Regular))

{

string fullMain = prefix + mainText;

SizeF mainSz = g.MeasureString(fullMain, mainFont);

float x = 12f;

float y = string.IsNullOrEmpty(todayLineText) ? ((this.ClientSize.Height - mainSz.Height) / 2f) : 5f;

using (SolidBrush shadowBrush = new SolidBrush(Color.FromArgb(10, 10, 12)))

{

g.DrawString(fullMain, mainFont, shadowBrush, x + 1f, y + 1f);

}

using (SolidBrush textBrush = new SolidBrush(drawMainColor))

{

g.DrawString(fullMain, mainFont, textBrush, x, y);

}

string activeDelta = hasDeltaAnim ? animDeltaText : deltaText;

if (!string.IsNullOrEmpty(activeDelta))

{

float subX = x + mainSz.Width + 8f;

SizeF subSz = g.MeasureString(activeDelta, subFont);

float fadeFactor = 1f;

if (hasDeltaAnim)

{

    if (animElapsed < 0.14)

    {

        fadeFactor = (float)(animElapsed / 0.14);

    }

    else if (animElapsed > FadeStartSec)

    {

        float ft = (float)((animElapsed - FadeStartSec) / (PopupDurationSec - FadeStartSec));

        if (ft > 1f) ft = 1f;

        fadeFactor = 1f - ft;

    }

}

float subY = y + (mainSz.Height - subSz.Height) / 2f;

bool isGain = hasDeltaAnim ? (animDeltaValue > 0) : activeDelta.StartsWith("(+");

Color baseSubCol = isGain

? Color.FromArgb(120, 255, 175)

: Color.FromArgb(255, 138, 138);

Color subColor = (showBox && fadeFactor < 0.99f)

? BlendColor(Color.FromArgb(14, 16, 20), baseSubCol, fadeFactor)

: baseSubCol;

if (showBox || fadeFactor > 0.05f)

{

using (SolidBrush shadowBrush = new SolidBrush(Color.FromArgb(10, 10, 12)))

{

g.DrawString(activeDelta, subFont, shadowBrush, subX + 1f, subY + 1f);

}

using (SolidBrush subBrush = new SolidBrush(subColor))

{

g.DrawString(activeDelta, subFont, subBrush, subX, subY);

}

}

}

if (!string.IsNullOrEmpty(todayLineText))

{

float y2 = y + mainSz.Height + 1f;

Color todayColor;

if (todayLineSign > 0) todayColor = Color.FromArgb(115, 165, 130);

else if (todayLineSign < 0) todayColor = Color.FromArgb(180, 115, 115);

else todayColor = Color.FromArgb(128, 134, 144);

using (SolidBrush shadowBrush = new SolidBrush(Color.FromArgb(10, 10, 12)))

{

g.DrawString(todayLineText, todayFont, shadowBrush, x + 1f, y2 + 1f);

}

using (SolidBrush todayBrush = new SolidBrush(todayColor))

{

g.DrawString(todayLineText, todayFont, todayBrush, x, y2);

}

}

}

}

private void OnHudMouseDown(object sender, MouseEventArgs e)

{

if (clickThrough) return;

if (e.Button == MouseButtons.Left)

{

isDragging = true;

dragStartMouse = Control.MousePosition;

dragStartForm = this.Location;

}

}

private void OnHudMouseMove(object sender, MouseEventArgs e)

{

if (!isDragging || clickThrough) return;

Point cur = Control.MousePosition;

Point next = new Point(

dragStartForm.X + (cur.X - dragStartMouse.X),

dragStartForm.Y + (cur.Y - dragStartMouse.Y)

);

this.Location = next;

}

private void OnHudMouseUp(object sender, MouseEventArgs e)

{

if (isDragging)

{

isDragging = false;

if (PositionChangedByDrag != null)

{

PositionChangedByDrag(this.Location);

}

}

}

private void OnHudMouseWheel(object sender, MouseEventArgs e)

{

if (clickThrough) return;

int delta = e.Delta > 0 ? 1 : -1;

if (FontSizeChangedByWheel != null)

{

FontSizeChangedByWheel(delta);

}

}

}

}

