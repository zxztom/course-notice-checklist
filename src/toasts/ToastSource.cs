using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Windows.ApplicationModel;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

internal static class ToastSource
{
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> WechatIds = new HashSet<string>(Ids) {
        @"{6D809377-6AF0-444B-8957-A3773F02200E}\Tencent\Weixin\Weixin.exe",
        @"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Tencent\Weixin\Weixin.exe",
        @"{6D809377-6AF0-444B-8957-A3773F02200E}\Tencent\WeChat\WeChat.exe",
        @"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Tencent\WeChat\WeChat.exe",
        "Tencent.WeChat", "Tencent.Weixin"
    };
    private static readonly HashSet<string> Browsers = new HashSet<string>(Ids) { "Chrome", "MSEdge" };
    private static readonly Regex Generic = new Regex(
        @"^(?:(?:你|您)?(?:有|收到|收到了)?)?(?:\d+|[一二两三四五几多])?条?(?:微信)?新?(?:消息|通知)(?:[，,。！!].*)?$");

    internal sealed class Item
    {
        public string source, group, title, body, key, time;
    }

    private sealed class Result
    {
        public string status, detail;
        public List<Item> items = new List<Item>();
        public Result(string state, string explanation) { status = state; detail = explanation; }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Result result;
        try {
            string verb = args.Length == 0 ? "" : args[0];
            if ((verb == "read" && args.Length == 2) || (verb == "read-groups" && args.Length >= 2)) {
                var groups = new GroupTitles(args.Skip(1));
                result = Task.Run(() => Read(groups)).GetAwaiter().GetResult();
            } else if (verb == "status" && args.Length == 1) {
                result = Status(UserNotificationListener.Current.GetAccessStatus());
            } else if (verb == "enable" && args.Length == 1) {
                result = Enable();
            } else {
                result = new Result("error", "用法：status、read <群名>、read-groups <群名...> 或 enable。");
            }
        } catch (ArgumentException) {
            result = new Result("error", "请提供可区分的完整群名。");
        } catch (UnauthorizedAccessException) {
            result = Status(UserNotificationListenerAccessStatus.Denied);
        } catch (Exception e) {
            result = new Result("unavailable", "系统通知接口不可用（0x" + e.HResult.ToString("X8") + "）。");
        }
        var json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        Console.WriteLine(json.Serialize(result));
    }

    private static Result Status(UserNotificationListenerAccessStatus access)
    {
        if (access == UserNotificationListenerAccessStatus.Allowed)
            return new Result("ok", "Windows 已允许读取系统通知中心。");
        if (access == UserNotificationListenerAccessStatus.Unspecified)
            return new Result("permission_required", "需要在界面中启用 Windows 通知访问。");
        return new Result("denied", "Windows 未授权通知访问；可在系统“隐私和安全性 > 通知”中查看。");
    }

    // Called only after a user action. Polling and status queries never open a window.
    private static Result Enable()
    {
        var listener = UserNotificationListener.Current;
        Result result = Status(listener.GetAccessStatus());
        if (result.status != "permission_required") return result;
        using (var form = new Form()) {
            form.Text = "为本地收件箱启用 Windows 通知访问";
            form.Width = 430; form.Height = 140;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.Controls.Add(new Label { Dock = DockStyle.Fill, Padding = new Padding(14),
                Text = "请在 Windows 的授权提示中选择。你随时可以在系统设置里撤销权限。" });
            form.Shown += async delegate {
                try {
                    result = Status(await listener.RequestAccessAsync());
                } catch (Exception e) {
                    result = new Result("unavailable", "此应用未能请求系统授权（0x"
                        + e.HResult.ToString("X8") + "）。该系统可能要求注册带通知监听能力的应用包。");
                } finally {
                    if (!form.IsDisposed) form.Close();
                }
            };
            Application.Run(form);
        }
        return result;
    }

    private static async Task<Result> Read(GroupTitles groups)
    {
        var listener = UserNotificationListener.Current;
        var result = Status(listener.GetAccessStatus());
        if (result.status != "ok") return result;
        var notifications = await listener.GetNotificationsAsync(NotificationKinds.Toast);
        foreach (var notification in notifications) {
            try {
                var item = Select(notification, groups);
                if (item != null) result.items.Add(item);
            } catch (Exception) {
                // Notification can expire while the snapshot is being read.
            }
        }
        var finalAccess = Status(listener.GetAccessStatus());
        if (finalAccess.status != "ok") return finalAccess;
        result.detail = result.items.Count == 0 ? "通知中心当前没有匹配的预览。"
            : "已读取匹配的系统通知预览。";
        return result;
    }

    private static bool VerifiedChaoxing(AppInfo app)
    {
        string title = app.DisplayInfo.DisplayName;
        if (title != "学习通" && title != "超星学习通") return false;
        var package = app.Package;
        return package != null && package.SignatureKind == PackageSignatureKind.Store
            && package.PublisherDisplayName == "北京世纪超星信息技术发展有限责任公司";
    }

    // Only a browser-provided attribution is accepted. A domain embedded in the body is untrusted.
    private static bool IsAttribution(AdaptiveNotificationText element)
    {
        string placement;
        return (element.Hints.TryGetValue("placement", out placement)
            || element.Hints.TryGetValue("hint-placement", out placement))
            && Ids.Equals(placement, "attribution");
    }

    internal static bool MatchesOrigin(string attribution)
    {
        if (String.IsNullOrWhiteSpace(attribution)) return false;
        var origin = attribution.Trim();
        if (origin.IndexOf("://", StringComparison.Ordinal) < 0) origin = "https://" + origin;
        Uri uri;
        return Uri.TryCreate(origin, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps
            && String.IsNullOrEmpty(uri.UserInfo) && uri.IsDefaultPort
            && uri.AbsolutePath == "/" && uri.Query == "" && uri.Fragment == ""
            && (Ids.Equals(uri.IdnHost, "chaoxing.com")
                || uri.IdnHost.EndsWith(".chaoxing.com", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool MatchesGroup(string title, string group)
    {
        if (String.IsNullOrWhiteSpace(title) || String.IsNullOrWhiteSpace(group)) return false;
        return new GroupTitles(new[]{group}).Match(title) != null;
    }

    private static Item Select(UserNotification notification, GroupTitles groups)
    {
        var app = notification.AppInfo;
        if (app == null) return null;
        string appId = app.AppUserModelId ?? "";
        bool wechat = WechatIds.Contains(appId);
        bool browser = Browsers.Contains(appId);
        if (!wechat && !browser && !VerifiedChaoxing(app)) return null;
        var binding = notification.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
        if (binding == null) return null;
        var texts = binding.GetTextElements();
        if (texts.Count < 2) return null;
        if (browser && !texts.Any(t => IsAttribution(t) && MatchesOrigin(t.Text))) return null;
        var content = texts.Where(t => !IsAttribution(t)).ToList();
        if (content.Count < 2) return null;
        string title = (content[0].Text ?? "").Trim();
        string group = wechat ? groups.Match(title) : null;
        if (wechat && group == null) return null;
        string body = String.Join("\n", content.Skip(1).Select(t => (t.Text ?? "").Trim())
            .Where(s => s.Length > 0));
        if (title.Length == 0 || body.Length == 0 || Generic.IsMatch(body)) return null;
        if (wechat) title = group;
        string time = notification.CreationTime.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
        var item = new Item { source = wechat ? "wechat" : "chaoxing", group=group, title = title,
            body = body, time = time };
        using (var hash = SHA256.Create()) {
            string material = String.Join("\0", appId, notification.Id.ToString(CultureInfo.InvariantCulture),
                time, title, body);
            item.key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(material)))
                .Replace("-", "").ToLowerInvariant();
        }
        return item;
    }
}
