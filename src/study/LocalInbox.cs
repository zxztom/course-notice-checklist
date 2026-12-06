using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class Entry {
    public string id, title, text, time, url;
    public long observed;
}
internal sealed class PageRow { public string identity {get;set;} public string title {get;set;} public string text {get;set;} public string time {get;set;} }
internal sealed class PageResult { public List<PageRow> items {get;set;} public string detail {get;set;} public string status {get;set;} }
internal static class LocalInbox {
    internal const string Url="https://notice.chaoxing.com/pc/notice/myNotice";
    internal static readonly string Folder = Environment.GetEnvironmentVariable("NOTIFY_INBOX_DATA") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CampusClassChecklist");
    internal static string Marker {get{return Path.Combine(Folder,"study.enabled");}}
    static readonly JavaScriptSerializer json=new JavaScriptSerializer();
    static readonly HttpClient http=CreateClient();
    static HttpClient CreateClient() {
        var handler=new HttpClientHandler {AllowAutoRedirect=false,UseProxy=false,UseCookies=false,UseDefaultCredentials=false};
        int port;
        if(!int.TryParse(Environment.GetEnvironmentVariable("NOTIFY_INBOX_PORT"),out port) || port<1 || port>65535) port=18767;
        return new HttpClient(handler){BaseAddress=new Uri("http://127.0.0.1:"+port+"/"),Timeout=TimeSpan.FromSeconds(4)};
    }
    internal static string Limit(string value,int max) {
        value=value??"";return value.Length>max?value.Substring(0,max):value;
    }
    internal static string Identifier(string identity) {
        using(var hash=SHA256.Create()) {
            var bytes=hash.ComputeHash(Encoding.UTF8.GetBytes(Limit(identity,800)));
            return "cx-"+BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
        }
    }
    internal static List<Entry> Entries(PageResult report) {
        long stamp=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return (report.items??new List<PageRow>()).Where(r=>r!=null && !String.IsNullOrWhiteSpace(r.identity)
            && !String.IsNullOrWhiteSpace(r.title)).Take(100).Select(r=>new Entry{id=Identifier(r.identity),
                title=Limit(r.title,180),text=Limit(r.text,900),time=Limit(r.time,80),url=Url,observed=stamp}).ToList();
    }
    internal static PageResult Parse(string raw) {return json.Deserialize<PageResult>(raw);}
    internal static async Task<bool> Send(string state,string detail,IEnumerable<Entry> entries) {
        try {
            // The bearer never enters the browser or its JavaScript context.
            string key=File.ReadAllText(Path.Combine(Folder,"pairing.key"),Encoding.UTF8).Trim();
            if(key.Length<16 || key.Length>512 || key.Any(c=>c<33||c>126)) return false;
            using(var req=new HttpRequestMessage(HttpMethod.Post,"api/chaoxing")){
                req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                req.Content=new StringContent(json.Serialize(new {client="study",status=state,detail=detail,items=entries.ToArray()}),
                                              Encoding.UTF8,"application/json");
                using(var res=await http.SendAsync(req).ConfigureAwait(false)) return res.IsSuccessStatusCode;
            }
        } catch(IOException){return false;} catch(UnauthorizedAccessException){return false;}
          catch(HttpRequestException){return false;} catch(TaskCanceledException){return false;}
    }
}
