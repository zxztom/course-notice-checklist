using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class StudyWindow : Form
{
    readonly WebView2 browser=new WebView2();
    readonly Label location=new Label();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    readonly EventWaitHandle showRequest, disconnectRequest, stopRequest;
    readonly Dictionary<string,Entry> pending=new Dictionary<string,Entry>();
    readonly Dictionary<string,string> delivered=new Dictionary<string,string>();
    readonly string readScript,refreshScript,passwordLogin;
    readonly Button managePassword=new Button {Dock=DockStyle.Left,Width=112};
    bool canShow,exiting,ready,running,navigating,sessionRetried,editingCredentials,loginRequested;
    DateTime nextScan=DateTime.MinValue, nextReload=DateTime.MinValue;
    DateTime navigationDeadline=DateTime.MaxValue, recoveryAt=DateTime.MaxValue;
    DateTime loginResultAt=DateTime.MinValue;
    ulong navigationId;
    int deliveryFailures, recoveryFailures;

    static DateTime NextHour() {
        var now = DateTime.UtcNow;
        return now.Date.AddHours(now.Hour + 1);
    }

    internal StudyWindow(bool show,EventWaitHandle showEvent,EventWaitHandle disconnectEvent,EventWaitHandle stopEvent) {
        showRequest=showEvent;disconnectRequest=disconnectEvent;stopRequest=stopEvent;canShow=show;
        Text="学习通通知收件箱";Size=new Size(1050,760);MinimumSize=new Size(580,420);
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition=FormStartPosition.CenterScreen;ShowInTaskbar=show;
        Font=new Font("Microsoft YaHei UI",9F);
        var bar=new Panel{Dock=DockStyle.Top,Height=45,Padding=new Padding(8,7,8,7)};
        var home=new Button{Dock=DockStyle.Left,Width=96,Text="收件箱首页"};
        var hide=new Button{Dock=DockStyle.Right,Width=105,Text="转入后台"};
        UpdatePasswordButton();
        managePassword.Click+=delegate{ConfigurePassword();};
        home.Click+=delegate{if(ready){sessionRetried=false;OpenInbox();}};
        hide.Click+=delegate{ToBackground();};
        location.Dock=DockStyle.Fill;location.TextAlign=ContentAlignment.MiddleLeft;
        location.Padding=new Padding(9,0,0,0);location.Text="正在打开超星官方收件箱";
        bar.Controls.Add(location);bar.Controls.Add(managePassword);bar.Controls.Add(home);bar.Controls.Add(hide);
        browser.Dock=DockStyle.Fill;Controls.Add(browser);Controls.Add(bar);
        string reader;
        using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("extract.js"))
        using(var txt=new StreamReader(source,System.Text.Encoding.UTF8)) reader=txt.ReadToEnd();
        using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("password-login.js"))
        using(var txt=new StreamReader(source,System.Text.Encoding.UTF8)) passwordLogin=txt.ReadToEnd().Trim();
        string prefix="(() => { if (location.href !== '"+LocalInbox.Url+"') return null;\n"+reader+"\n";
        readScript=prefix+@"if(document.readyState==='loading')return {items:[],status:'unsupported',detail:'正在加载收件箱。'};
          return InboxReader.read(document);})()";
        refreshScript=prefix+"if(document.visibilityState==='hidden' && !InboxReader.refreshReadiness(document,location.href)){location.reload();return true;}return false;})()";
        timer.Interval=700;timer.Tick+=OnTick;
    }

    void UpdatePasswordButton() {managePassword.Text=StudyCredentials.Exists?"管理已存密码":"记住密码";}

    void ConfigurePassword() {
        if(running) {
            MessageBox.Show(this,"正在检查学习通，请稍后再试。",Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
            return;
        }
        editingCredentials=true;
        try {
            using(var dialog=new StudyCredentialDialog()) {
                var change=dialog.ShowDialog(this);
                if(change==DialogResult.OK || change==DialogResult.No) {
                    loginRequested=change==DialogResult.OK;
                    loginResultAt=DateTime.MinValue;
                    nextScan=DateTime.UtcNow;
                    location.Text=loginRequested?"已加密保存，超星要求登录时会自动尝试。":"已清除保存的学习通密码。";
                }
            }
        } finally {editingCredentials=false;UpdatePasswordButton();}
    }

    protected override void SetVisibleCore(bool value) {base.SetVisibleCore(value && canShow);}

    internal void Start() {
        // Create the native parent/control handles without showing the window.
        var parent=Handle;var child=browser.Handle;
        timer.Start();Initialize();
    }
    async void Initialize() {
        try {
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(LocalInbox.Folder,"study-profile"));
            if(exiting)return;
            await browser.EnsureCoreWebView2Async(env);
            if(exiting)return;
            var core=browser.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;core.Settings.IsWebMessageEnabled=false;
            core.Settings.IsPasswordAutosaveEnabled=false;core.Settings.IsGeneralAutofillEnabled=false;
            core.NewWindowRequested+=(s,e)=>{
                e.Handled=true;
                if(Visible && e.IsUserInitiated && Trusted(e.Uri))core.Navigate(e.Uri);
            };
            core.DownloadStarting+=(s,e)=>{e.Cancel=true;};
            core.NavigationStarting+=(s,e)=>{
                if(e.Uri.StartsWith("http://notice.chaoxing.com/pc/notice/myNotice",StringComparison.OrdinalIgnoreCase)
                   && String.Equals(e.Uri.Replace("http://","https://"),LocalInbox.Url,StringComparison.OrdinalIgnoreCase)) {
                    e.Cancel=true;BeginInvoke(new Action(()=>core.Navigate(LocalInbox.Url)));return;
                }
                if(!Trusted(e.Uri)){e.Cancel=true;location.Text="此窗口仅用于超星和学校官方登录页面。";return;}
                navigating=true;navigationId=e.NavigationId;
                navigationDeadline=DateTime.UtcNow.AddSeconds(30);
            };
            core.NavigationCompleted+=(s,e)=>{
                if(!navigating || e.NavigationId!=navigationId)return;
                navigating=false;navigationDeadline=DateTime.MaxValue;
                nextScan=DateTime.UtcNow.AddSeconds(1);
                if(e.IsSuccess){recoveryAt=DateTime.MaxValue;recoveryFailures=0;}
                else ScheduleRecovery("学习通页面未加载，稍后会重试。");
            };
            core.ProcessFailed+=(s,e)=>{
                if(exiting)return;
                if(e.ProcessFailedKind==CoreWebView2ProcessFailedKind.BrowserProcessExited) {
                    BeginInvoke(new Action(Finish));
                } else if(e.ProcessFailedKind==CoreWebView2ProcessFailedKind.RenderProcessExited ||
                          e.ProcessFailedKind==CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) {
                    ScheduleRecovery("学习通页面暂时无响应，后台会重试。");
                }
            };
            ready=true;nextReload=NextHour();OpenInbox();return;
        } catch(Exception) {
            if(exiting)return;
            location.Text="无法启动 WebView2。请确认已安装 Microsoft Edge WebView2 Runtime。";
        }
        await LocalInbox.Send("unsupported",location.Text,new Entry[0]);
        if(!Visible)Finish();
    }
    static bool Trusted(string raw) {
        Uri uri;if(!Uri.TryCreate(raw,UriKind.Absolute,out uri) || uri.Scheme!="https" || uri.UserInfo.Length!=0 || !uri.IsDefaultPort) return false;
        string host=uri.IdnHost.ToLowerInvariant();
        return host=="chaoxing.com" || host.EndsWith(".chaoxing.com",StringComparison.Ordinal)
            || host=="passport2.xuexitong.com"
            || host=="ecnu.edu.cn" || host.EndsWith(".ecnu.edu.cn",StringComparison.Ordinal);
    }
    void OpenInbox() {
        recoveryAt=DateTime.MaxValue;
        browser.CoreWebView2.Navigate(LocalInbox.Url);
    }
    void ScheduleRecovery(string message) {
        location.Text=Visible?"页面暂时无法加载。可点“收件箱首页”重试。":message;
        if(recoveryAt!=DateTime.MaxValue)return;
        recoveryAt=DateTime.UtcNow.AddSeconds(Math.Min(300,15*Math.Pow(2,Math.Min(5,recoveryFailures++))));
        nextScan=DateTime.UtcNow;
    }
    void Reveal() {
        if(exiting)return;
        canShow=true;ShowInTaskbar=true;Show();if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();nextScan=DateTime.UtcNow.AddSeconds(1);
    }
    void ToBackground() {canShow=false;Hide();ShowInTaskbar=false;nextScan=DateTime.UtcNow.AddSeconds(1);}
    protected override void OnFormClosing(FormClosingEventArgs e) {
        if(e.CloseReason==CloseReason.UserClosing && !exiting){e.Cancel=true;ToBackground();return;}
        base.OnFormClosing(e);
    }
    void Finish() {
        if(IsDisposed)return;
        exiting=true;timer.Stop();Close();Application.ExitThread();
    }
    async void OnTick(object sender,EventArgs args) {
        if(exiting)return;
        if(disconnectRequest.WaitOne(0) || !File.Exists(LocalInbox.Marker)){
            exiting=true;timer.Stop();
            try{File.Delete(LocalInbox.Marker);}catch(IOException){}
            // Let a previously started post finish first so its status cannot overwrite disconnection.
            for(int i=0;running && i<70;i++) await Task.Delay(100);
            await LocalInbox.Send("disconnected","已停止学习通连接。",new Entry[0]);Finish();return;
        }
        if(stopRequest.WaitOne(0)){Finish();return;}
        if(showRequest.WaitOne(0))Reveal();
        if(!ready||running||editingCredentials)return;
        var now=DateTime.UtcNow;
        if(navigating) {
            if(now<navigationDeadline || Visible)return;
            navigating=false;
            ScheduleRecovery("学习通加载超时，后台会重试。");
        }
        if(recoveryAt!=DateTime.MaxValue && !Visible && now>=recoveryAt) {
            try {OpenInbox();} catch(InvalidOperationException) {Finish();}
            return;
        }
        if(now<nextScan)return;
        running=true;nextScan=NextHour();
        try {
            bool failed=false;
            try {
                if(recoveryAt!=DateTime.MaxValue)await Post("reconnecting",location.Text);
                else await Check();
            } catch(Exception) {failed=true;}
            if(failed && !exiting){ScheduleRecovery("学习通页面暂时无法读取，后台会重试。");await Post("reconnecting",location.Text);}
        } finally {running=false;}
    }

    static string Signature(Entry item) {return item.title+"\0"+item.text+"\0"+item.time;}
    async Task Post(string status,string detail) {
        if(exiting)return;
        bool shown=Visible;
        string note=(shown?"连接窗口已打开。":"后台。")+LocalInbox.Limit(detail,155);
        var sent=pending.Values.Take(100).ToArray();
        bool ok=await LocalInbox.Send(status,note,sent);
        if(!ok){
            var again=DateTime.UtcNow.AddSeconds(Math.Min(300,15*Math.Pow(2,Math.Min(5,deliveryFailures++))));
            if(again<nextScan)nextScan=again;
            return;
        }
        deliveryFailures=0;
        foreach(var item in sent){delivered[item.id]=Signature(item);pending.Remove(item.id);}
        if(delivered.Count>3000)delivered.Clear();
    }
    async Task Check() {
        var core=browser.CoreWebView2;
        string source=core.Source;
        Uri current;
        if(!Uri.TryCreate(source,UriKind.Absolute,out current))return;
        // Only the official inbox can run the notification reader.
        if(!String.Equals(source,LocalInbox.Url,StringComparison.Ordinal)) {
            bool login=current.Host.StartsWith("passport",StringComparison.OrdinalIgnoreCase) ||
                current.AbsolutePath.IndexOf("login",StringComparison.OrdinalIgnoreCase)>=0 ||
                current.Host.EndsWith("ecnu.edu.cn",StringComparison.OrdinalIgnoreCase);
            if(login && !Visible && !sessionRetried) {
                sessionRetried=true;
                ScheduleRecovery("正在用本机保存的会话重新打开学习通收件箱。");
                await Post("reconnecting",location.Text);return;
            }
            if(login && await TrySavedLogin(core,current))return;
            location.Text=login?"请在官方页面完成登录。":"请点“收件箱首页”回到通知列表。";
            string hint=StudyCredentials.Attempted?"已尝试自动登录。请核对密码，或按超星页面完成验证。":
                "请完成超星的登录或验证。需要自动使用账号密码时，可在连接窗口选择“记住密码”。";
            await Post(login?"login_required":"unsupported",login?hint:"当前页面不是通知收件箱首页。");return;
        }
        var report=LocalInbox.Parse(await RunScript(core,readScript));
        if(exiting || report==null || navigating || core.Source!=LocalInbox.Url)return;
        if(report.status!="ok" && report.status!="empty" && report.status!="unsupported")return;
        if(report.status!="unsupported") {
            sessionRetried=false;loginRequested=false;loginResultAt=DateTime.MinValue;
            if(StudyCredentials.Attempted) {
                try{StudyCredentials.ClearAttempt();}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        else if(!Visible)nextScan=DateTime.UtcNow.AddMinutes(3);
        if(report.status=="ok"){
            foreach(var item in LocalInbox.Entries(report)) {
                string prior;
                if(delivered.TryGetValue(item.id,out prior) && prior==Signature(item))continue;
                Entry queued;
                if(!pending.TryGetValue(item.id,out queued) || Signature(queued)!=Signature(item))pending[item.id]=item;
            }
            if(pending.Count>500)foreach(string id in pending.Values.OrderBy(v=>v.observed).Take(pending.Count-500).Select(v=>v.id).ToArray())pending.Remove(id);
        }
        location.Text="notice.chaoxing.com   "+report.detail;
        await Post(report.status,report.detail);
        if(exiting||Visible||navigating||core.Source!=LocalInbox.Url||DateTime.UtcNow<nextReload)return;
        nextReload=NextHour();
        // Re-check the live page, exact URL, folder and editor state at reload time.
        if(report.status!="unsupported")await RunScript(core,refreshScript);
    }

    async Task<bool> TrySavedLogin(CoreWebView2 core,Uri current) {
        if(DateTime.UtcNow<loginResultAt){nextScan=loginResultAt;return true;}
        if(Visible && !loginRequested)return false;
        loginRequested=false;
        if(current.Scheme!="https" || !current.IsDefaultPort || current.UserInfo.Length!=0 ||
           current.IdnHost!="passport2.chaoxing.com" || current.AbsolutePath!="/login" ||
           !StudyCredentials.Exists || StudyCredentials.Attempted)return false;
        try {
            var json=new JavaScriptSerializer();
            var state=json.Deserialize<string>(await RunScript(core,passwordLogin+"(null)"));
            if(exiting || navigating || core.Source!=current.AbsoluteUri)return false;
            if(state=="wait") {
                nextScan=DateTime.UtcNow.AddSeconds(3);
                if(Visible)loginRequested=true;
                return true;
            }
            if(state!="ready")return false;
            var saved=StudyCredentials.Load();
            if(!StudyCredentials.ReserveAttempt())return false;
            string values=json.Serialize(new {account=saved.Account,password=saved.Password})
                .Replace("\u2028","\\u2028").Replace("\u2029","\\u2029");
            state=json.Deserialize<string>(await RunScript(core,passwordLogin+"("+values+")"));
            if(state=="manual" || state=="wait") {StudyCredentials.ClearAttempt();return false;}
            if(state!="submitted")return false;
            if(exiting)return true;
            loginResultAt=DateTime.UtcNow.AddSeconds(13);
            nextScan=loginResultAt;
        } catch(Exception) {return false;}
        location.Text="已向超星官方登录页提交，正在确认登录结果。";
        await Post("reconnecting",location.Text);
        return true;
    }

    static async Task<string> RunScript(CoreWebView2 core,string script) {
        var result=core.ExecuteScriptAsync(script);
        if(await Task.WhenAny(result,Task.Delay(TimeSpan.FromSeconds(15)))!=result)
            throw new TimeoutException("学习通收件箱响应超时。");
        return await result;
    }

    protected override void Dispose(bool disposing) {
        if(disposing){exiting=true;timer.Dispose();browser.Dispose();}base.Dispose(disposing);
    }
}
