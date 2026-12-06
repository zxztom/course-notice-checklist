using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Launcher
{
    private const string AppName = "CampusClassChecklist";
    private const int RequiredVersion = 4;

    [STAThread]
    private static int Main(string[] args)
    {
        bool background = args.Length == 1 && args[0] == "--background";
        bool interactive = args.Length == 0;
        try {
            if (args.Length == 1 && args[0] == "--reminder") return ReminderPopup.Run();
            if (args.Length == 1 && (args[0] == "--autostart-on" || args[0] == "--autostart-off")) {
                SetAutostart(args[0] == "--autostart-on");
                return 0;
            }
            if (!interactive && !background) return 2;
            int port = 18767;
            string setting = Environment.GetEnvironmentVariable("NOTIFY_INBOX_PORT");
            if (setting != null && (!Int32.TryParse(setting, out port) || port < 1 || port > 65535))
                throw new InvalidOperationException("本地收件箱端口无效。");
            string url = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/";
            using (var mutex = new Mutex(false, @"Local\CampusClassChecklist.Start." + port)) {
                bool acquired;
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new InvalidOperationException("另一个收件箱启动操作仍在进行，请稍后重试。");
                try { EnsureService(url); }
                finally { mutex.ReleaseMutex(); }
            }
            if (interactive) {
                string ticket = CreateTicket();
                Process.Start(new ProcessStartInfo(url + "#open=" + ticket) { UseShellExecute = true });
            }
            return 0;
        } catch (Exception ex) {
            if (interactive)
                MessageBox.Show(ex.Message, "课讯清单", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    private static string CreateTicket()
    {
        string data = Environment.GetEnvironmentVariable("NOTIFY_INBOX_DATA");
        if (String.IsNullOrEmpty(data))
            data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
        string directory = Path.Combine(data, "open-tickets");
        Directory.CreateDirectory(directory);
        var bytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        string token = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        using (new FileStream(Path.Combine(directory, token), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        return token;
    }

    private static void EnsureService(string url)
    {
        int port = new Uri(url).Port;
        if (!CanBind(port)) {
            int version = ServiceVersion(url);
            if (version >= RequiredVersion) return;
            if (version > 0)
                throw new InvalidOperationException("旧版课讯清单仍在运行。请在旧版设置里点「退出本次后台」，再打开新版。");
            throw new InvalidOperationException("本地端口已被其他服务占用，或收件箱暂时没有响应。");
        }
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        string script = Path.Combine(directory, "inbox.pyw");
        if (!File.Exists(script))
            throw new InvalidOperationException("缺少 inbox.pyw。请从完整解压的收件箱目录启动。");
        string python = FindPython();
        if (python == null)
            throw new InvalidOperationException("未找到已安装的 Python 3 桌面运行环境（pythonw.exe）。");
        var command = new ProcessStartInfo(python, Quote(script) + " --headless") {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (Path.GetFileName(python).Equals("pyw.exe", StringComparison.OrdinalIgnoreCase)) {
            command.Arguments = "-3 " + command.Arguments;
            command.EnvironmentVariables.Remove("PYLAUNCHER_ALLOW_INSTALL");
            command.EnvironmentVariables["PYTHON_MANAGER_AUTOMATIC_INSTALL"] = "false";
        }
        using (var child = Process.Start(command)) {
            if (child == null) throw new InvalidOperationException("无法启动本地收件箱服务。");
            var wait = Stopwatch.StartNew();
            do {
                Thread.Sleep(150);
                if (ServiceVersion(url) >= RequiredVersion) return;
                if (child.HasExited)
                    throw new InvalidOperationException("收件箱服务启动后退出。请检查目录和 Python 运行环境。");
            } while (wait.Elapsed < TimeSpan.FromSeconds(12));
        }
        throw new InvalidOperationException("未能在 12 秒内确认收件箱已就绪，请稍后重新打开。");
    }

    // Windows can report a refused loopback connection after our HTTP deadline.
    // Probe the intended bind before spawning, while the launch mutex is held.
    // Never bind during the subsequent health checks: the child is starting then.
    private static bool CanBind(int port)
    {
        using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)) {
            probe.ExclusiveAddressUse = true;
            try { probe.Bind(new IPEndPoint(IPAddress.Loopback, port)); return true; }
            catch (SocketException error) {
                if (error.SocketErrorCode == SocketError.AddressAlreadyInUse ||
                    error.SocketErrorCode == SocketError.AccessDenied) return false;
                throw;
            }
        }
    }

    private static int ServiceVersion(string url)
    {
        var request = (HttpWebRequest)WebRequest.Create(url + "health");
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Timeout = 900;
        request.ReadWriteTimeout = 900;
        try {
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > 4096)
                    return 0;
                char[] buf = new char[4097];
                int count = reader.ReadBlock(buf, 0, buf.Length);
                if (count == buf.Length) return 0;
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    new string(buf, 0, count));
                object app, version;
                return data != null && data.TryGetValue("app", out app) && AppName.Equals(app)
                    && data.TryGetValue("version", out version) && version is int ? (int)version : 0;
            }
        } catch (WebException ex) {
            if (ex.Response != null) ex.Response.Close();
            return 0;
        } catch (ArgumentException) { return 0; }
          catch (InvalidOperationException) { return 0; }
          catch (IOException) { return 0; }
    }

    private static string FindPython()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string managed = Path.Combine(local, "Python");
        string classic = Path.Combine(local, "Programs", "Python");
        var candidates = new List<string> { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime", "pythonw.exe"), Path.Combine(managed, "pythoncore-3.14-64", "pythonw.exe") };
        foreach (string root in new[] { managed, classic }) {
            if (!Directory.Exists(root)) continue;
            foreach (string folder in Directory.GetDirectories(root).OrderByDescending(p => p))
                if (!Path.GetFileName(folder).Equals("bin", StringComparison.OrdinalIgnoreCase))
                    candidates.Add(Path.Combine(folder, "pythonw.exe"));
        }
        foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine }) {
            using (var versions = hive.OpenSubKey(@"Software\Python\PythonCore")) {
                if (versions == null) continue;
                foreach (string version in versions.GetSubKeyNames().Where(s => s.StartsWith("3."))) {
                    using (var install = versions.OpenSubKey(version + @"\InstallPath")) {
                        if (install == null) continue;
                        string folder = install.GetValue("") as string;
                        string windowed = install.GetValue("WindowedExecutablePath") as string;
                        if (!String.IsNullOrEmpty(windowed)) candidates.Add(windowed);
                        if (!String.IsNullOrEmpty(folder)) candidates.Add(Path.Combine(folder, "pythonw.exe"));
                    }
                }
            }
        }
        // Avoid the Store's loose WindowsApps aliases, which may launch an installer.
        foreach (string item in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
            string dir = item.Trim().Trim('"');
            if (dir.Length > 0 && Path.IsPathRooted(dir)
                    && dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) < 0)
                candidates.Add(Path.Combine(dir, "pythonw.exe"));
        }
        candidates.Add(Path.Combine(classic, "Launcher", "pyw.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "pyw.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    // Microsoft C runtime / CommandLineToArgvW quoting, including trailing backslashes.
    internal static string Quote(string text)
    {
        var value = new StringBuilder("\"");
        int slashes = 0;
        foreach (char ch in text) {
            if (ch == '\\') { slashes++; continue; }
            value.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes);
            value.Append(ch);
            slashes = 0;
        }
        return value.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static void SetAutostart(bool enable)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) {
            if (enable) key.SetValue(AppName, Quote(Assembly.GetExecutingAssembly().Location)
                + " --background", RegistryValueKind.String);
            else key.DeleteValue(AppName, false);
        }
    }
}
