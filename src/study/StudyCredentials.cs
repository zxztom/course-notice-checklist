using System;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

internal sealed class StudyCredentials
{
    private static string CredentialFile { get { return Path.Combine(LocalInbox.Folder,"study-login.dpapi"); } }
    private static string AttemptFile { get { return Path.Combine(LocalInbox.Folder,"study-login-attempt"); } }
    private static byte[] Entropy { get { return Encoding.UTF8.GetBytes("CampusClassChecklist.StudyLogin.1|" + Path.GetFullPath(LocalInbox.Folder).ToUpperInvariant()); } }

    internal static bool Exists { get { return File.Exists(CredentialFile); } }
    internal static bool Attempted { get { return File.Exists(AttemptFile); } }
    internal readonly string Account, Password;

    internal StudyCredentials(string account, string password)
    {
        Account=account.Trim();Password=password;
        if(Account.Length==0 || Account.Length>30 || Password.Length==0 || Password.Length>20 ||
            Array.Exists(Account.ToCharArray(),Char.IsControl) || Array.Exists(Password.ToCharArray(),Char.IsControl))
            throw new ArgumentException("请填写有效的超星手机号或账号和密码。");
    }

    internal void Save()
    {
        Directory.CreateDirectory(LocalInbox.Folder);
        var buffer=new MemoryStream();
        var writer=new BinaryWriter(buffer,Encoding.UTF8);
        byte[] encrypted;
        using(buffer)using(writer) {
            writer.Write(Account);writer.Write(Password);writer.Flush();
            byte[] secret=buffer.ToArray();
            try {encrypted=ProtectedData.Protect(secret,Entropy,DataProtectionScope.CurrentUser);}
            finally {Array.Clear(secret,0,secret.Length);Array.Clear(buffer.GetBuffer(),0,(int)buffer.Length);}
        }
        string temp=CredentialFile+"."+Guid.NewGuid().ToString("N");
        try {
            File.WriteAllBytes(temp,encrypted);
            if(Exists)File.Replace(temp,CredentialFile,null);
            else File.Move(temp,CredentialFile);
        } finally {if(File.Exists(temp))File.Delete(temp);}
        ClearAttempt();
    }

    internal static StudyCredentials Load()
    {
        using(var stream=new FileStream(CredentialFile,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            if(stream.Length<1 || stream.Length>16384)throw new InvalidDataException("学习通登录资料无效。");
            var encrypted=new byte[(int)stream.Length];
            int read=0;
            while(read<encrypted.Length) {
                int count=stream.Read(encrypted,read,encrypted.Length-read);
                if(count==0)throw new EndOfStreamException();
                read+=count;
            }
            var secret=ProtectedData.Unprotect(encrypted,Entropy,DataProtectionScope.CurrentUser);
            try {
                using(var reader=new BinaryReader(new MemoryStream(secret),Encoding.UTF8))
                    return new StudyCredentials(reader.ReadString(),reader.ReadString());
            } finally {Array.Clear(secret,0,secret.Length);}
        }
    }

    internal static bool ReserveAttempt()
    {
        try {using(var marker=new FileStream(AttemptFile,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}return true;}
        catch(IOException) {if(Attempted)return false;throw;}
    }

    internal static void ClearAttempt() {File.Delete(AttemptFile);}

    internal static void Forget()
    {
        File.Delete(CredentialFile);
        ClearAttempt();
    }
}

internal sealed class StudyCredentialDialog : Form
{
    private readonly TextBox account=new TextBox {MaxLength=30};
    private readonly TextBox password=new TextBox {MaxLength=20,UseSystemPasswordChar=true};

    internal StudyCredentialDialog()
    {
        Text="学习通 · 记住密码"; StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog; MinimizeBox=false;MaximizeBox=false;ShowInTaskbar=false;
        AutoScaleMode=AutoScaleMode.Font; Font=new Font("Microsoft YaHei UI",9F);ClientSize=new Size(457,213);
        Controls.Add(new Label {Bounds=new Rectangle(18,15,421,44),Text="保存后，下次超星要求登录时，课讯清单会尝试恢复同步一次。账号和密码由当前 Windows 用户加密保存在这台电脑上。"});
        Controls.Add(new Label {Bounds=new Rectangle(18,68,114,24),Text="手机号或超星号"});
        Controls.Add(new Label {Bounds=new Rectangle(18,110,114,24),Text="学习通密码"});
        account.Bounds=new Rectangle(136,65,300,27);account.AccessibleName="手机号或超星号";
        password.Bounds=new Rectangle(136,107,300,27);password.AccessibleName="学习通密码";
        Controls.Add(account);Controls.Add(password);
        var forget=new Button {Bounds=new Rectangle(18,162,94,32),Text="清除已保存",Enabled=StudyCredentials.Exists};
        var save=new Button {Bounds=new Rectangle(223,162,123,32),Text="保存并启用"};
        var cancel=new Button {Bounds=new Rectangle(356,162,80,32),Text="取消",DialogResult=DialogResult.Cancel};
        Controls.Add(forget);Controls.Add(save);Controls.Add(cancel);
        AcceptButton=save;CancelButton=cancel;
        save.Click+=delegate {
            try {
                new StudyCredentials(account.Text,password.Text).Save();
                DialogResult=DialogResult.OK;
            } catch(ArgumentException ex) {MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);}
            catch(Exception) {ShowStorageError("未能加密保存学习通登录资料。");}
        };
        forget.Click+=delegate {
            try {StudyCredentials.Forget();DialogResult=DialogResult.No;}
            catch(Exception) {ShowStorageError("未能清除保存的学习通登录资料。");}
        };
        FormClosed+=delegate {password.Clear();account.Clear();};
    }

    private void ShowStorageError(string message)
    {
        MessageBox.Show(this,message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
}
