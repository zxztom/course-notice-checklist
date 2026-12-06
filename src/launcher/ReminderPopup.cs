using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class ReminderPopup : Form
{
    private static readonly Color Paper = Color.FromArgb(255, 253, 247);
    private static readonly Color Forest = Color.FromArgb(21, 59, 47);
    private static readonly Color Muted = Color.FromArgb(67, 93, 81);
    private readonly Timer timer = new Timer { Interval = 14000 };

    public sealed class Message
    {
        public Entry[] items { get; set; }
        public int more { get; set; }
        public bool test { get; set; }
    }

    public sealed class Entry
    {
        public string title { get; set; }
        public string when { get; set; }
    }

    internal static int Run()
    {
        if (!DesktopIsAvailable()) return 3;
        using (var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8)) {
            var message = new JavaScriptSerializer().Deserialize<Message>(input.ReadToEnd());
            if (message == null || message.items == null || message.items.Length == 0 || message.items.Length > 3) return 2;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new ReminderPopup(message)) Application.Run(form);
        }
        return 0;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    private ReminderPopup(Message message)
    {
        Text = "课讯清单提醒";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Paper;
        Font = new Font("Microsoft YaHei UI", 10F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(392, 121 + 56 * message.items.Length + (message.more > 0 ? 24 : 0));

        Controls.Add(new Panel { BackColor = Forest, Bounds = new Rectangle(0, 0, 392, 5) });
        AddText(message.test ? "课讯清单 · 测试提醒" : "课讯清单 · 课程提醒", 20, 20, 310, 26, 12F, true, Forest);
        var close = AddButton("×", 350, 13, 29, 28, Paper, Forest);
        close.AccessibleName = "关闭提醒";
        close.Click += delegate { Close(); };

        int y = 59;
        foreach (var item in message.items) {
            AddText(item.title, 20, y, 353, 25, 10.5F, true, Forest);
            AddText(item.when, 20, y + 25, 353, 20, 9F, false, Muted);
            y += 56;
        }
        if (message.more > 0) {
            AddText("还有 " + message.more + " 项，请打开清单查看", 20, y, 350, 20, 9F, false, Muted);
            y += 24;
        }
        var open = AddButton("查看清单", 20, y + 8, 105, 32, Forest, Color.White);
        open.Click += delegate {
            Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true });
            Close();
        };
        Load += delegate {
            Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(work.Right - Width - 18, work.Bottom - Height - 18);
        };
        timer.Tick += delegate { Close(); };
        Shown += delegate { timer.Start(); };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }

    private void AddText(string text, int x, int y, int width, int height, float points, bool bold, Color color)
    {
        Controls.Add(new Label { Text = text ?? "", Bounds = new Rectangle(x, y, width, height), AutoEllipsis = true,
            UseMnemonic = false, ForeColor = color, Font = new Font(Font.FontFamily, points, bold ? FontStyle.Bold : FontStyle.Regular) });
    }

    private Button AddButton(string text, int x, int y, int width, int height, Color fill, Color ink)
    {
        var button = new Button { Text = text, Bounds = new Rectangle(x, y, width, height), BackColor = fill,
            ForeColor = ink, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderSize = 0;
        Controls.Add(button);
        return button;
    }

    private static bool DesktopIsAvailable()
    {
        IntPtr desktop = OpenInputDesktop(0, false, 1); // DESKTOP_READOBJECTS
        if (desktop == IntPtr.Zero) return false;
        try {
            var name = new StringBuilder(128);
            int required;
            return GetUserObjectInformation(desktop, 2, name, name.Capacity * sizeof(char), out required)
                && string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        } finally { CloseDesktop(desktop); }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(int flags, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int size, out int required);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr handle);
}
