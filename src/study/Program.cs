using System;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class Program
{
    [STAThread] static int Main(string[] args) {
        if(args.Length!=1)return 2;
        string action=args[0];
        if(action!="--connect" && action!="--background" && action!="--disconnect" && action!="--stop")return 2;
        try {
            if(action=="--connect") {
                Directory.CreateDirectory(LocalInbox.Folder);
                File.WriteAllText(LocalInbox.Marker,"enabled",Encoding.ASCII);
            }
            if(action=="--background" && !File.Exists(LocalInbox.Marker))return 0;
            string sid=WindowsIdentity.GetCurrent().User.Value;
            string name=@"Local\CampusClassStudy-"+sid+"-"+LocalInbox.Identifier(Path.GetFullPath(LocalInbox.Folder).ToUpperInvariant()).Substring(3,16);
            bool first;
            using(var showEvent=new EventWaitHandle(false,EventResetMode.AutoReset,name+"-show"))
            using(var offEvent=new EventWaitHandle(false,EventResetMode.AutoReset,name+"-off"))
            using(var stopEvent=new EventWaitHandle(false,EventResetMode.AutoReset,name+"-stop"))
            using(var guard=new Mutex(true,name,out first)){
                if(action=="--disconnect"){
                    if(File.Exists(LocalInbox.Marker))File.Delete(LocalInbox.Marker);
                    if(!first){offEvent.Set();return 0;}
                    LocalInbox.Send("disconnected","已停止学习通连接。",new Entry[0]).GetAwaiter().GetResult();return 0;
                }
                if(action=="--stop"){if(!first)stopEvent.Set();return 0;}
                if(!first){if(action=="--connect")showEvent.Set();return 0;}
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                using(var window=new StudyWindow(action=="--connect",showEvent,offEvent,stopEvent)) {
                    window.Start();Application.Run(window);
                }
            }
            return 0;
        } catch(Exception) {
            try {LocalInbox.Send("unsupported","学习通连接组件未能启动。请检查本机的 WebView2 运行环境。",new Entry[0]).GetAwaiter().GetResult();}
            catch(Exception){}
            return 1;
        }
    }
}
