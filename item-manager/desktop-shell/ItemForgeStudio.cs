using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ItemForgeStudioHost
{
    internal static class ForgeStringVault
    {
        private static readonly object _sync = new object();
        private static string[] _strings;

        private static byte[] DeriveKeyStream(byte[] salt, int length)
        {
            byte[] k1 = new byte[] { 0x49, 0x46, 0x56, 0x31, 0x9A, 0x3C, 0x7E, 0x51 };
            byte[] k2 = new byte[] { 0xB2, 0x68, 0x1D, 0xE4, 0x55, 0x8F, 0x20, 0xC9 };
            byte[] seed = new byte[k1.Length + salt.Length + k2.Length];
            Buffer.BlockCopy(k1, 0, seed, 0, k1.Length);
            Buffer.BlockCopy(salt, 0, seed, k1.Length, salt.Length);
            Buffer.BlockCopy(k2, 0, seed, k1.Length + salt.Length, k2.Length);

            byte[] output = new byte[length];
            int offset = 0;
            uint counter = 0;
            using (var sha = SHA256.Create())
            {
                byte[] blockInput = new byte[seed.Length + 4];
                Buffer.BlockCopy(seed, 0, blockInput, 0, seed.Length);
                while (offset < length)
                {
                    blockInput[seed.Length] = (byte)(counter & 0xFF);
                    blockInput[seed.Length + 1] = (byte)((counter >> 8) & 0xFF);
                    blockInput[seed.Length + 2] = (byte)((counter >> 16) & 0xFF);
                    blockInput[seed.Length + 3] = (byte)((counter >> 24) & 0xFF);
                    byte[] hash = sha.ComputeHash(blockInput);
                    int take = Math.Min(hash.Length, length - offset);
                    Buffer.BlockCopy(hash, 0, output, offset, take);
                    offset += take;
                    counter++;
                }
            }
            return output;
        }

        private static void EnsureLoaded()
        {
            if (_strings != null) return;
            lock (_sync)
            {
                if (_strings != null) return;
                try
                {
                    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("if_s.bin"))
                    {
                        if (s == null) { _strings = new string[0]; return; }
                        byte[] raw = new byte[s.Length];
                        int read = 0;
                        while (read < raw.Length)
                        {
                            int n = s.Read(raw, read, raw.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        if (raw.Length < 24 || raw[0] != (byte)'I' || raw[1] != (byte)'F' || raw[2] != (byte)'S' || raw[3] != (byte)'1')
                        {
                            _strings = new string[0];
                            return;
                        }
                        byte[] salt = new byte[16];
                        Buffer.BlockCopy(raw, 4, salt, 0, 16);
                        int encLen = raw.Length - 20;
                        byte[] ks = DeriveKeyStream(salt, encLen);
                        byte[] plain = new byte[encLen];
                        for (int i = 0; i < encLen; i++) plain[i] = (byte)(raw[20 + i] ^ ks[i]);
                        using (var ms = new MemoryStream(plain))
                        using (var br = new BinaryReader(ms, Encoding.UTF8))
                        {
                            int count = br.ReadInt32();
                            var arr = new string[count];
                            for (int i = 0; i < count; i++)
                            {
                                int len = br.ReadInt32();
                                byte[] u8 = br.ReadBytes(len);
                                arr[i] = Encoding.UTF8.GetString(u8);
                            }
                            _strings = arr;
                        }
                    }
                }
                catch
                {
                    _strings = new string[0];
                }
            }
        }

        public static string D(int id)
        {
            EnsureLoaded();
            if (_strings != null && id >= 0 && id < _strings.Length) return _strings[id];
            return string.Empty;
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            Process serverProc = null;
            string readyUrl;
            string errorMsg;

            if (!StartBackendServer(exeDir, out serverProc, out readyUrl, out errorMsg))
            {
                MessageBox.Show(errorMsg, "ItemForge Studio 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            AppDomain.CurrentDomain.ProcessExit += (s, e) => StopServer(ref serverProc);

            try
            {
                using (var form = new StudioMainForm(exeDir, readyUrl, () => StopServer(ref serverProc)))
                {
                    Application.Run(form);
                }
            }
            finally
            {
                StopServer(ref serverProc);
            }
            Environment.Exit(0);
        }

        private static string ComputeFileSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static bool VerifyRuntimeIntegrity(string exeDir, out string errorMsg)
        {
            errorMsg = null;
            string serverExe = Path.Combine(exeDir, "ItemForgeServer.exe");
            string payloadPkg = Path.Combine(exeDir, "resources", "payload.ifpkg");

            if (!File.Exists(serverExe))
            {
                errorMsg = "缺少后端核心组件：" + serverExe + "\n请勿单独移动 ItemForgeStudio.exe，请重新安装正版发行包。";
                return false;
            }
            if (!File.Exists(payloadPkg))
            {
                errorMsg = "缺少加密载荷包：" + payloadPkg + "\n核心资源不完整，请重新安装正版发行包。";
                return false;
            }

            string expectedServer = BuildIntegrity.ExpectedServerSha256;
            if (!string.IsNullOrEmpty(expectedServer))
            {
                string actualServer = ComputeFileSha256(serverExe);
                if (!string.Equals(actualServer, expectedServer, StringComparison.OrdinalIgnoreCase))
                {
                    errorMsg = "完整性校验失败：检测到 ItemForgeServer.exe 已被篡改或损坏。\n为防止非官方修改版带来安全风险，程序已终止启动。\n请前往官方交流群（903635610）获取正版安装包。";
                    return false;
                }
            }

            string expectedPkg = BuildIntegrity.ExpectedPayloadPkgSha256;
            if (!string.IsNullOrEmpty(expectedPkg))
            {
                string actualPkg = ComputeFileSha256(payloadPkg);
                if (!string.Equals(actualPkg, expectedPkg, StringComparison.OrdinalIgnoreCase))
                {
                    errorMsg = "完整性校验失败：检测到 resources\\payload.ifpkg 已被篡改或损坏。\n为防止非官方修改版带来联机冲突与安全风险，程序已终止启动。\n请前往官方交流群（903635610）获取正版安装包。";
                    return false;
                }
            }

            return true;
        }

        private static bool StartBackendServer(string exeDir, out Process proc, out string readyUrl, out string errorMsg)
        {
            proc = null;
            readyUrl = null;
            errorMsg = null;

            if (!VerifyRuntimeIntegrity(exeDir, out errorMsg))
            {
                return false;
            }

            string serverExe = Path.Combine(exeDir, "ItemForgeServer.exe");
            string resourcesDir = Path.Combine(exeDir, "resources");

            var psi = new ProcessStartInfo
            {
                FileName = serverExe,
                WorkingDirectory = exeDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.EnvironmentVariables["ITEMFORGE_PACKAGED"] = "1";
            psi.EnvironmentVariables["ITEMFORGE_RESOURCES_DIR"] = resourcesDir;
            psi.EnvironmentVariables["ITEMFORGE_PARENT_PID"] = Process.GetCurrentProcess().Id.ToString();
            psi.EnvironmentVariables["ITEMFORGE_SESSION_TOKEN"] = GenerateSessionToken();
            psi.EnvironmentVariables["PORT"] = "0";
            // 允许 Node.js 24 fetch 尊重环境变量代理，并将 Windows 系统代理透传给后端（强制本机回环直连）
            psi.EnvironmentVariables["NODE_USE_ENV_PROXY"] = "1";
            ConfigureSystemProxyEnv(psi);

            try
            {
                proc = Process.Start(psi);
            }
            catch (Exception ex)
            {
                errorMsg = "无法启动本地后端 ItemForgeServer.exe：\n" + ex.Message;
                return false;
            }

            string capturedUrl = null;
            var errBuilder = new StringBuilder();
            var readyEvent = new ManualResetEventSlim(false);

            proc.OutputDataReceived += (s, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                string line = e.Data.Trim();
                if (line.StartsWith("ITEMFORGE_READY_URL=", StringComparison.Ordinal))
                {
                    capturedUrl = line.Substring("ITEMFORGE_READY_URL=".Length).Trim();
                    readyEvent.Set();
                }
            };
            proc.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data) && errBuilder.Length < 1500)
                {
                    errBuilder.AppendLine(e.Data);
                }
            };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            bool signaled = readyEvent.Wait(TimeSpan.FromSeconds(15));
            if (!signaled || string.IsNullOrEmpty(capturedUrl) || proc.HasExited)
            {
                StopServer(ref proc);
                string detail = errBuilder.ToString().Trim();
                errorMsg = "本地后端启动超时或提前退出。" + (detail.Length > 0 ? ("\n\n日志：\n" + detail) : "\n请检查安全软件是否拦截了 ItemForgeServer.exe。");
                return false;
            }

            readyUrl = capturedUrl;
            return true;
        }

        private static void ConfigureSystemProxyEnv(ProcessStartInfo psi)
        {
            try
            {
                string existingNoProxy = psi.EnvironmentVariables["NO_PROXY"] ?? "";
                if (existingNoProxy.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    psi.EnvironmentVariables["NO_PROXY"] = string.IsNullOrWhiteSpace(existingNoProxy)
                        ? "127.0.0.1,localhost,::1"
                        : existingNoProxy + ",127.0.0.1,localhost,::1";
                }
                if (!string.IsNullOrWhiteSpace(psi.EnvironmentVariables["HTTPS_PROXY"]) ||
                    !string.IsNullOrWhiteSpace(psi.EnvironmentVariables["https_proxy"]))
                {
                    return;
                }
                var sysProxy = WebRequest.GetSystemWebProxy();
                if (sysProxy == null) return;
                var probeUri = new Uri("https://gitee.com/huasjj/pummel-toybox-release/raw/master/latest.json");
                if (sysProxy.IsBypassed(probeUri)) return;
                var proxyUri = sysProxy.GetProxy(probeUri);
                if (proxyUri != null && proxyUri != probeUri &&
                    (string.Equals(proxyUri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(proxyUri.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
                {
                    string proxyStr = proxyUri.GetLeftPart(UriPartial.Authority);
                    psi.EnvironmentVariables["HTTPS_PROXY"] = proxyStr;
                    if (string.IsNullOrWhiteSpace(psi.EnvironmentVariables["HTTP_PROXY"]) &&
                        string.IsNullOrWhiteSpace(psi.EnvironmentVariables["http_proxy"]))
                    {
                        psi.EnvironmentVariables["HTTP_PROXY"] = proxyStr;
                    }
                }
            }
            catch
            {
                // 系统代理读取异常不影响后端启动（后端另有 Windows 原生栈兜底）
            }
        }

        private static string GenerateSessionToken()
        {
            byte[] bytes = new byte[32];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(64);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        private static void StopServer(ref Process proc)
        {
            var p = Interlocked.Exchange(ref proc, null);
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
            }
            catch { }
            finally
            {
                try { p.Dispose(); } catch { }
            }
        }
    }

    internal sealed class StudioMainForm : Form
    {
        private readonly string _exeDir;
        private readonly string _url;
        private readonly Action _onShutdown;
        private readonly WebView2 _webView;
        private Icon _customIcon;

        public StudioMainForm(string exeDir, string url, Action onShutdown)
        {
            _exeDir = exeDir;
            _url = url;
            _onShutdown = onShutdown;

            Text = "ItemForge Studio v1.2.9 · 揍击派对道具工坊";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1360, 860);
            MinimumSize = new Size(960, 640);
            BackColor = Color.FromArgb(255, 251, 242);

            TryLoadWindowIcon();

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(255, 251, 242),
            };
            Controls.Add(_webView);

            Load += OnFormLoad;
            FormClosing += (s, e) =>
            {
                if (_onShutdown != null) _onShutdown();
            };
            FormClosed += (s, e) =>
            {
                if (_customIcon != null) { try { _customIcon.Dispose(); } catch { } _customIcon = null; }
                if (_onShutdown != null) _onShutdown();
                Application.Exit();
            };
        }

        private void TryLoadWindowIcon()
        {
            try
            {
                _customIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (_customIcon != null)
                {
                    Icon = _customIcon;
                }
            }
            catch { }
        }

        private string ResolveWebViewDataDir()
        {
            string dir;
            if (File.Exists(Path.Combine(_exeDir, "portable.flag")))
            {
                dir = Path.Combine(_exeDir, "data", "webview2");
            }
            else
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                dir = Path.Combine(string.IsNullOrEmpty(localApp) ? _exeDir : localApp, "ItemForgeStudio", "WebView2");
            }
            Directory.CreateDirectory(dir);
            return dir;
        }

        private async void OnFormLoad(object sender, EventArgs e)
        {
            try
            {
                string userDataDir = ResolveWebViewDataDir();
                var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                await _webView.EnsureCoreWebView2Async(env);
                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Navigate(_url);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "无法初始化 Microsoft Edge WebView2 运行时：\n" + ex.Message + "\n\n请确认系统已安装 Microsoft Edge WebView2 Runtime。",
                    "ItemForge Studio 初始化失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                Close();
            }
        }
    }
}
