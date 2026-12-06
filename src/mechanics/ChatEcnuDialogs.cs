using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal abstract class ChatEcnuDialog : Form
{
    protected readonly Color Ink=Color.FromArgb(25,47,39);
    protected readonly Color Paper=Color.FromArgb(247,249,244);
    protected readonly Color Soft=Color.FromArgb(231,239,229);
    protected readonly Color Green=Color.FromArgb(43,93,64);
    private readonly TableLayoutPanel rows;

    protected ChatEcnuDialog(string title,int width,int height)
    {
        Text=title;ClientSize=new Size(width,height);StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog;MinimizeBox=false;MaximizeBox=false;
        BackColor=Paper;ForeColor=Ink;Font=new Font("Microsoft YaHei UI",10F);
        rows=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,Padding=new Padding(26,20,26,18)};
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));Controls.Add(rows);
    }

    protected void Add(Control control,int height)
    {
        int row=rows.RowCount++;
        control.Dock=DockStyle.Fill;
        rows.RowStyles.Add(height<0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,height));
        rows.Controls.Add(control,0,row);
    }

    protected Label TextLabel(string text,int fontSize,bool bold)
    {
        return new Label {Text=text,ForeColor=Ink,TextAlign=ContentAlignment.MiddleLeft,
            Font=new Font(Font.FontFamily,fontSize,bold?FontStyle.Bold:FontStyle.Regular)};
    }

    protected Button ActionButton(string text,int width,bool primary)
    {
        var button=new Button {Text=text,Width=width,Height=34,FlatStyle=FlatStyle.Flat,
            BackColor=primary?Green:Soft,ForeColor=primary?Color.White:Ink,UseVisualStyleBackColor=false};
        button.FlatAppearance.BorderSize=0;
        return button;
    }

    protected static string Value(Dictionary<string,object> data,string key)
    {
        object value;return data.TryGetValue(key,out value)?Convert.ToString(value):"";
    }

    protected static IEnumerable<Dictionary<string,object>> Objects(object values)
    {
        return ((IEnumerable)values).Cast<object>().OfType<Dictionary<string,object>>();
    }
}

internal sealed class ChatEcnuSettings : ChatEcnuDialog
{
    private readonly Func<Dictionary<string,object>,Task<Dictionary<string,object>>> run;
    private readonly TextBox secret=new TextBox {UseSystemPasswordChar=true,MaxLength=1024};
    private readonly Label notice;
    private readonly Button save,test,forget;
    private bool hasKey,busy;

    internal ChatEcnuSettings(Func<Dictionary<string,object>,Task<Dictionary<string,object>>> worker)
        : base("ChatECNU 设置 · 课讯清单",620,410)
    {
        run=worker;
        Add(TextLabel("ChatECNU",24,true),48);
        Add(TextLabel("华东师范大学大模型开放平台",10,false),29);
        var info=TextLabel("接口  https://chat.ecnu.edu.cn/open/api/v1\r\n模型  ecnu-max",10,false);
        info.BackColor=Soft;info.Padding=new Padding(14,0,12,0);Add(info,68);
        var tokenLine=new TableLayoutPanel {ColumnCount=2,Margin=new Padding(0,12,0,0)};
        tokenLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));tokenLine.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,124));
        var link=new LinkLabel {Text="申请个人令牌",Dock=DockStyle.Fill,LinkColor=Green,TextAlign=ContentAlignment.MiddleRight};
        tokenLine.Controls.Add(TextLabel("个人令牌",10,true),0,0);tokenLine.GetControlFromPosition(0,0).Dock=DockStyle.Fill;
        tokenLine.Controls.Add(link,1,0);Add(tokenLine,42);
        link.LinkClicked+=delegate {Process.Start(new ProcessStartInfo("https://aiconsole.ecnu.edu.cn/#/api-key"){UseShellExecute=true});};
        secret.Font=new Font(Font.FontFamily,13);secret.AccessibleName="ChatECNU 个人令牌";Add(secret,37);
        Add(TextLabel("令牌由当前 Windows 用户加密保存。测试连接只发送内置示例。",9,false),27);
        notice=TextLabel("正在读取本机设置…",9,false);Add(notice,31);
        var actions=new FlowLayoutPanel {WrapContents=false,Margin=new Padding(0,4,0,0)};
        save=ActionButton("保存令牌",102,true);test=ActionButton("测试连接",102,false);forget=ActionButton("移除令牌",102,false);
        var close=ActionButton("关闭",76,false);close.DialogResult=DialogResult.Cancel;CancelButton=close;
        actions.Controls.AddRange(new Control[]{save,test,forget,close});Add(actions,44);
        save.Click+=async delegate {await Run("save");};
        test.Click+=async delegate {await Run("test");};
        forget.Click+=async delegate {await Run("forget");};
        secret.TextChanged+=delegate {SetButtons();};
        Shown+=async delegate {await Run("status");};
        SetButtons();
    }

    private void SetButtons()
    {
        bool typed=secret.Text.Trim().Length!=0;
        save.Enabled=!busy&&typed;test.Enabled=!busy&&(hasKey||typed);forget.Enabled=!busy&&hasKey;
    }

    private async Task Run(string action)
    {
        if(busy)return;
        busy=true;SetButtons();secret.Enabled=false;
        var request=new Dictionary<string,object>{{"action",action}};
        if(action=="save"||action=="test")request["key"]=secret.Text;
        if(action=="test")notice.Text="正在使用内置示例测试连接…";
        var result=await run(request);
        if(IsDisposed)return;
        object found;
        if(result.TryGetValue("hasKey",out found))hasKey=(bool)found;
        string message=Value(result,"message");
        notice.Text=message.Length>0?message:(hasKey?"已保存个人令牌。":"尚未保存个人令牌。");
        if(action=="save"||action=="forget")secret.Clear();
        busy=false;secret.Enabled=true;SetButtons();
    }
}

internal sealed class ChatEcnuPreview : ChatEcnuDialog
{
    internal ChatEcnuPreview(Dictionary<string,object> data)
        : base("确认发送给 ChatECNU",585,335)
    {
        Add(TextLabel("本次发送的作业",21,true),48);
        Add(TextLabel("接收方  华东师范大学 ChatECNU · ecnu-max",10,false),33);
        var lines=new List<string>{Value(data,"title")};
        if(data.ContainsKey("correction"))lines.Add("作业更正");
        var numbers=((IEnumerable)data["questions"]).Cast<object>().Select(Convert.ToString).ToArray();
        if(numbers.Length>0)lines.Add("题号  "+string.Join("、",numbers));
        if(data.ContainsKey("changes"))
            foreach(var change in Objects(data["changes"]))lines.Add("更正  "+Value(change,"from")+" → "+Value(change,"to"));
        if(data.ContainsKey("due"))lines.Add("截止  "+Value(data,"due"));
        var text=new TextBox {Multiline=true,ReadOnly=true,BackColor=Soft,ForeColor=Ink,
            BorderStyle=BorderStyle.FixedSingle,ScrollBars=ScrollBars.Vertical,Lines=lines.ToArray()};
        Add(text,-1);
        Add(TextLabel("AI 生成可勾选清单。安排请以官方作业详情为准。",9,false),36);
        var actions=new FlowLayoutPanel {FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
        var send=ActionButton("发送并整理",117,true);send.DialogResult=DialogResult.OK;
        var cancel=ActionButton("取消",78,false);cancel.DialogResult=DialogResult.Cancel;
        CancelButton=cancel;actions.Controls.AddRange(new Control[]{send,cancel});Add(actions,42);
    }
}

internal sealed class ChatEcnuChecklist : ChatEcnuDialog
{
    private readonly Func<Dictionary<string,object>,Task<Dictionary<string,object>>> run;
    private readonly FlowLayoutPanel cards;
    private readonly CheckBox completed=new CheckBox {Text="查看已完成",AutoSize=true};
    private readonly Label notice;
    private bool updating;

    internal ChatEcnuChecklist(Func<Dictionary<string,object>,Task<Dictionary<string,object>>> worker)
        : base("AI 清单 · 课讯清单",838,490)
    {
        run=worker;
        Add(TextLabel("AI 清单",22,true),49);
        var filter=new FlowLayoutPanel {Margin=new Padding(0,0,0,3)};
        completed.ForeColor=Ink;filter.Controls.Add(completed);Add(filter,34);
        cards=new FlowLayoutPanel {FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,
            BackColor=Color.White,Padding=new Padding(12)};
        Add(cards,-1);
        notice=TextLabel("",9,false);Add(notice,34);
        completed.CheckedChanged+=async delegate {await LoadRows();};
        Shown+=async delegate {await LoadRows();};
    }

    private Control Card(Dictionary<string,object> data)
    {
        var width=Math.Max(350,cards.ClientSize.Width-48);
        var box=new TableLayoutPanel {ColumnCount=1,Padding=new Padding(14,8,14,9),Width=width,
            Margin=new Padding(0,0,0,8),AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,BackColor=Soft};
        box.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,width-28));
        var tick=new CheckBox {Text=Value(data,"title"),AutoSize=true,ForeColor=Ink,Checked=(bool)data["done"],
            Font=new Font(Font.FontFamily,11,FontStyle.Bold),AccessibleName=Value(data,"title")};
        box.Controls.Add(tick,0,0);
        var detail=TextLabel(Value(data,"detail"),10,false);
        detail.AutoSize=true;detail.MaximumSize=new Size(width-56,0);detail.Margin=new Padding(24,4,0,5);
        box.Controls.Add(detail,0,1);
        string due=DisplayDue(Value(data,"due"));
        if(due.Length>0) {
            var date=TextLabel("截止  "+due,9,false);
            date.AutoSize=true;date.Margin=new Padding(24,3,0,0);box.Controls.Add(date,0,2);
        }
        tick.CheckedChanged+=async delegate {await LoadRows((string)data["id"],tick.Checked);};
        return box;
    }

    private static string DisplayDue(string value)
    {
        DateTimeOffset moment;
        if(value.Contains("T") && DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out moment))
            return moment.ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);
        return value;
    }

    private async Task LoadRows(string id=null,bool done=false)
    {
        if(updating)return;
        updating=true;cards.Enabled=completed.Enabled=false;
        var request=new Dictionary<string,object>{{"action",id==null?"list":"mark"}};
        if(id!=null){request["id"]=id;request["done"]=done;}
        var result=await run(request);
        if(IsDisposed)return;
        if(Value(result,"status")=="ok") {
            cards.SuspendLayout();
            while(cards.Controls.Count>0)cards.Controls[0].Dispose();
            foreach(var item in Objects(result["items"]).Where(item=>(bool)item["done"]==completed.Checked))
                cards.Controls.Add(Card(item));
            cards.ResumeLayout();
            notice.Text=cards.Controls.Count>0?(completed.Checked?"取消勾选，可把该事项恢复到待办。":"勾选后，可在「查看已完成」找回事项。"):
                (completed.Checked?"暂无已完成事项。":"暂无待办。从已核验的作业详情开始整理。");
        } else notice.Text=Value(result,"message");
        cards.Enabled=completed.Enabled=true;updating=false;
    }
}
