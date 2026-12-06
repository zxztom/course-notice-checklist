using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class MechanicsWindow : Form
{
    private const string Inbox = "https://notice.chaoxing.com/pc/notice/myNotice";
    private const string Portal = "https://i.chaoxing.com/";
    private static readonly string ProgramFolder = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string UserLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Local = Path.GetFullPath(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? UserLocal);
    private static readonly string Export = Path.Combine(Local,"CampusClassChecklist","mechanics-homework.json");
    private readonly string profileFolder = Environment.GetEnvironmentVariable("CAMPUS_MECHANICS_DATA") ?? Path.Combine(Local,"CampusClassChecklistMechanics");
    private readonly WebView2 browser = new WebView2 {Dock=DockStyle.Fill};
    private readonly Label status = new Label {AutoEllipsis=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
    private readonly Label cache = new Label {AutoEllipsis=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
    private readonly Button sync = new Button {Text="采集当前详情",Width=126,Enabled=false};
    private readonly Button organize = new Button {Text="AI 整理当前详情",Width=132,Enabled=false};
    private readonly Button settings = new Button {Text="ChatECNU 设置",Width=122};
    private readonly Button checklist = new Button {Text="AI 清单",Width=82};
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private bool ready, navigating, available, checking;
    private uint viewVersion;

    [STAThread]
    private static void Main()
    {
        bool first;
        string name = @"Local\CampusMechanicsBridge-" + WindowsIdentity.GetCurrent().User.Value;
        if(!string.Equals(Local,UserLocal,StringComparison.OrdinalIgnoreCase))
            using(var hash=SHA256.Create())
                name+="-"+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Local.ToUpperInvariant()))).Replace("-","");
        using (var guard = new Mutex(true,name,out first)) {
            if (!first) {
                MessageBox.Show("力学联动窗口已经打开。","课讯清单 · 力学联动");
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MechanicsWindow());
        }
    }

    private MechanicsWindow()
    {
        Text="课讯清单 · 力学联动";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition=FormStartPosition.CenterScreen;
        Size=new Size(1150,810);MinimumSize=new Size(890,490);
        Font=new Font("Microsoft YaHei UI",9F);

        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,BackColor=Color.FromArgb(247,249,243),ColumnCount=1,RowCount=4};
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,47));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,29));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
        var buttons=new FlowLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(9,6,0,0),WrapContents=false};
        var inbox=new Button {Text="官方收件箱",Width=112,Enabled=false};
        var courses=new Button {Text="学习通课程",Width=112,Enabled=false};
        var locate=new Button {Text="查看导出文件",Width=112};
        foreach(var button in new[]{inbox,courses,sync,locate}) {button.Height=32;buttons.Controls.Add(button);}
        foreach(var button in new[]{settings,organize,checklist}) {button.Height=32;buttons.Controls.Add(button);}
        status.Padding=new Padding(13,0,7,0);cache.Padding=new Padding(13,0,7,0);
        layout.Controls.Add(buttons,0,0);layout.Controls.Add(status,0,1);layout.Controls.Add(browser,0,2);layout.Controls.Add(cache,0,3);
        Controls.Add(layout);
        status.Text="正在打开学习通。首次请在官方页面自行登录。";
        UpdateCache();
        inbox.Click+=delegate {if(ready)browser.CoreWebView2.Navigate(Inbox);};
        courses.Click+=delegate {if(ready)browser.CoreWebView2.Navigate(Portal);};
        sync.Click+=async delegate {await Synchronize(false);};
        organize.Click+=async delegate {await Synchronize(true);};
        settings.Click+=delegate {using(var dialog=new ChatEcnuSettings(RunAI))dialog.ShowDialog(this);};
        checklist.Click+=delegate {using(var dialog=new ChatEcnuChecklist(RunAI))dialog.ShowDialog(this);};
        locate.Click+=delegate {
            if(File.Exists(Export))Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+Export+"\"") {UseShellExecute=true});
            else status.Text="首次导出会在本机生成 mechanics-homework.json。";
        };
        Shown+=async delegate {
            await Initialize();
            if(!IsDisposed){inbox.Enabled=ready;courses.Enabled=ready;}
        };
    }

    private async Task Initialize()
    {
        try {
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(profileFolder,"webview"));
            if(IsDisposed)return;
            await browser.EnsureCoreWebView2Async(env);
            if(IsDisposed)return;
            var core=browser.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            core.Settings.IsPasswordAutosaveEnabled=false;
            core.Settings.IsGeneralAutofillEnabled=false;
            core.DownloadStarting+=(sender,args)=>{args.Cancel=true;};
            core.NewWindowRequested+=(sender,args)=>{
                args.Handled=true;
                if(args.IsUserInitiated && Trusted(args.Uri))core.Navigate(args.Uri);
            };
            core.NavigationStarting+=(sender,args)=>{
                if(args.Uri=="http://notice.chaoxing.com/pc/notice/myNotice") {
                    args.Cancel=true;BeginInvoke(new Action(()=>core.Navigate(Inbox)));return;
                }
                if(!Trusted(args.Uri)){args.Cancel=true;return;}
                navigating=true;available=false;viewVersion++;UpdateButtons();
            };
            core.NavigationCompleted+=(sender,args)=>{
                navigating=false;available=args.IsSuccess;UpdateButtons();
                status.Text=available?"打开力学课的官方作业通知详情，再点「采集当前详情」。":
                    "页面加载失败。请检查网络后再打开，已有档案已保留。";
            };
            core.ProcessFailed+=(sender,args)=>{
                if(args.ProcessFailedKind==CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                   args.ProcessFailedKind==CoreWebView2ProcessFailedKind.RenderProcessExited) {
                    available=false;UpdateButtons();viewVersion++;
                    status.Text="学习通页面已停止。重新打开本工具可继续使用原档案。";
                }
            };
            ready=true;
            core.Navigate(Inbox);
        } catch(Exception) {
            if(!IsDisposed)status.Text="无法启动学习通窗口，请确认 Windows 已安装 Microsoft Edge WebView2 Runtime。";
        }
    }

    private static bool Trusted(string destination)
    {
        Uri url;
        if(!Uri.TryCreate(destination,UriKind.Absolute,out url) || url.Scheme!="https" || url.UserInfo.Length!=0 || !url.IsDefaultPort)
            return false;
        var host=url.IdnHost.ToLowerInvariant();
        return host=="chaoxing.com" || host.EndsWith(".chaoxing.com",StringComparison.Ordinal) ||
            host=="passport2.xuexitong.com" || host=="ecnu.edu.cn" || host.EndsWith(".ecnu.edu.cn",StringComparison.Ordinal);
    }

    private void UpdateButtons()
    {
        sync.Enabled=organize.Enabled=available&&!navigating&&!checking;
        settings.Enabled=checklist.Enabled=!checking;
    }

    private async Task Synchronize(bool useAI)
    {
        if(checking || navigating || !available)return;
        if(!browser.CoreWebView2.Source.StartsWith("https://notice.chaoxing.com/",StringComparison.OrdinalIgnoreCase) &&
           !browser.CoreWebView2.Source.StartsWith("https://mooc1.chaoxing.com/",StringComparison.OrdinalIgnoreCase) &&
           !browser.CoreWebView2.Source.StartsWith("https://mooc1-2.chaoxing.com/",StringComparison.OrdinalIgnoreCase)) {
            status.Text="请在官方学习通自行登录，再打开力学作业详情。已有档案已保留。";return;
        }
        uint observed=viewVersion;
        checking=true;UpdateButtons();
        try {
            var reader=File.ReadAllText(Path.Combine(ProgramFolder,"detail.js"),Encoding.UTF8).Trim();
            var scope=File.ReadAllText(Path.Combine(ProgramFolder,"course.json"),Encoding.UTF8).Trim();
            var action=browser.CoreWebView2.ExecuteScriptAsync(reader+"("+scope+")");
            if(await Task.WhenAny(action,Task.Delay(10000))!=action)throw new TimeoutException();
            var raw=await action;
            if(IsDisposed || navigating || observed!=viewVersion)return;
            var report=json.Deserialize<Dictionary<string,object>>(raw);
            if(report==null)throw new InvalidDataException();
            if((string)report["status"]=="candidate") {
                if(useAI)await Organize(report);
                else {
                    var result=await Task.Run(()=>RunWorker("archive.py",raw,7000));
                    if(!IsDisposed)status.Text=(string)result["message"];
                }
            } else status.Text=(string)report["message"];
        } catch(Exception) {
            if(!IsDisposed)status.Text="这次未能读取或写入。请重新打开官方详情，已有档案已保留。";
        } finally {
            checking=false;
            if(!IsDisposed){UpdateButtons();UpdateCache();}
        }
    }

    private async Task Organize(Dictionary<string,object> notice)
    {
        var request=new Dictionary<string,object>{{"action","preview"},{"notice",notice}};
        var result=await RunAI(request);
        if(IsDisposed)return;
        if((string)result["status"]!="ok"){status.Text=(string)result["message"];return;}
        var configuration=await RunAI(new Dictionary<string,object>{{"action","status"}});
        if(IsDisposed)return;
        if((string)configuration["status"]!="ok"){status.Text=(string)configuration["message"];return;}
        if(!(bool)configuration["hasKey"]){status.Text="要使用 AI，请先在「ChatECNU 设置」保存个人令牌。";return;}
        var data=(Dictionary<string,object>)result["preview"];
        using(var dialog=new ChatEcnuPreview(data)) {
            if(dialog.ShowDialog(this)!=DialogResult.OK){status.Text="已取消本次 AI 整理。";return;}
        }
        request["action"]="organize";
        request["consent"]=true;
        status.Text="ChatECNU 正在整理这条已确认的作业。";
        result=await RunAI(request);
        if(IsDisposed)return;
        status.Text=(string)result["message"];
        if((string)result["status"]=="ok")
            using(var dialog=new ChatEcnuChecklist(RunAI))dialog.ShowDialog(this);
    }

    private Task<Dictionary<string,object>> RunAI(Dictionary<string,object> request)
    {
        var payload=new JavaScriptSerializer().Serialize(request);
        return Task.Run(()=>{
            try {return RunWorker("chatecnu.py",payload,42000);}
            catch(Exception) {
                return new Dictionary<string,object>{{"status","error"},{"message","AI 未能完成。请检查网络后重试。"}};
            }
        });
    }

    private Dictionary<string,object> RunWorker(string script,string input,int timeout)
    {
        var command=new ProcessStartInfo(Path.Combine(ProgramFolder,"runtime","python.exe"),"-B "+script) {
            WorkingDirectory=ProgramFolder,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8
        };
        using(var child=Process.Start(command)) {
            var output=child.StandardOutput.ReadToEndAsync();
            var text=Encoding.UTF8.GetBytes(input);
            using(var pipe=child.StandardInput.BaseStream)pipe.Write(text,0,text.Length);
            if(!child.WaitForExit(timeout)){child.Kill();throw new TimeoutException();}
            if(child.ExitCode!=0 || !output.Wait(2000))throw new IOException();
            return new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(output.Result);
        }
    }

    private void UpdateCache()
    {
        cache.Text="目标：力学（荣誉课程） · 史哲雨　　"+(File.Exists(Export)?"已找到本机作业档案。":"等首次核验后创建本机档案。");
    }
}
