"""Windows personal notification inbox. SQLite storage and a loopback-only web UI."""
from __future__ import annotations

import argparse
import contextlib
import hashlib
import hmac
import json
import os
import re
import secrets
import sqlite3
import subprocess
import sys
import threading
import time
import unicodedata
import webbrowser
import winreg
from datetime import datetime, timedelta
from http.cookies import SimpleCookie, CookieError
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlparse, parse_qs
sys.dont_write_bytecode = True
from feed_query import get_feed
import ai_checklist
import checklist
import provider
import reminders

ROOT = Path(__file__).resolve().parent
DATA = Path(os.environ.get("NOTIFY_INBOX_DATA") or (Path(os.environ["LOCALAPPDATA"]) / "CampusClassChecklist"))
PORT = int(os.environ.get("NOTIFY_INBOX_PORT", 18767))
HOST = f"127.0.0.1:{PORT}"
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
FLAGS = re.compile(r"截止|更正|延期|取消|改期|作业|测验|考试|缴费|缴纳|选课|报名|提交|签到|准考证|补交|停课|开课|讲座|宣讲|招募|提醒|必修|通知|录播|所有人")
SOURCE_NAMES = {"wechat", "chaoxing"}
POLL_LOCK = threading.Lock()
REVIEW_LOCK = threading.Lock()
REMINDER_POPUP = threading.Lock()
REMINDER_WAKE = threading.Event()
STUDY_LOCK = threading.Lock()
STUDY_SHUTDOWN = threading.Event()
STUDY_PROCESS = None
POLL_PERIOD_SECONDS = 60 * 60

def now():
    return datetime.now().astimezone().isoformat(timespec="seconds")

@contextlib.contextmanager
def db():
    conn = sqlite3.connect(DATA / "inbox.sqlite3", timeout=8)
    conn.row_factory = sqlite3.Row
    try:
        with conn:
            yield conn
    finally:
        conn.close()

def norm(value):
    return "".join(unicodedata.normalize("NFKC", str(value)).lower().split())

def sha(value):
    return hashlib.sha256(value.encode("utf-8")).hexdigest()

def state(conn, channel, status, detail):
    stamp = now()
    conn.execute("""INSERT INTO channels(channel,status,detail,checked,last_ok) VALUES(?,?,?,?,?)
        ON CONFLICT(channel) DO UPDATE SET status=excluded.status, detail=excluded.detail,
        checked=excluded.checked,last_ok=COALESCE(excluded.last_ok,channels.last_ok)""",
        (channel,status,str(detail)[:260],stamp,stamp if status in ("ok","empty") else None))

def insert(conn, source, method, key, title, body, shown="", link="", received=None, group=""):
    title, body = str(title or "").strip()[:220], str(body or "").strip()[:10000]
    if source not in SOURCE_NAMES or not (title or body):
        return False
    if source=="wechat" and not conn.execute("SELECT 1 FROM group_history WHERE name=? AND enabled=1",(group,)).fetchone():
        return False
    transport = "chaoxing-inbox" if method=="study" else method
    namespace = group+"|" if source=="wechat" else ""
    ext = sha(f"{source}|{transport}|{namespace}{key}")
    if source=="wechat" and method in ("capture","toast") and len(norm(body))>=30:
        other = "toast" if method=="capture" else "capture"
        prior = conn.execute("SELECT id FROM entries WHERE source=? AND group_name=? AND method=? AND fingerprint=? AND received>=? LIMIT 1",
            (source,group,other,sha(norm(body)),(datetime.now().astimezone()-timedelta(minutes=5)).isoformat())).fetchone()
        if prior:
            return False
    exists=conn.execute("SELECT 1 FROM entries WHERE ext=?",(ext,)).fetchone()
    row=conn.execute("""INSERT INTO entries(source,method,ext,title,body,shown,link,received,fingerprint,flagged,group_name)
        VALUES(?,?,?,?,?,?,?,?,?,?,?) ON CONFLICT(ext) DO UPDATE SET title=excluded.title,body=excluded.body,
        shown=CASE WHEN excluded.shown='' THEN entries.shown ELSE excluded.shown END,link=excluded.link,
        fingerprint=excluded.fingerprint,flagged=excluded.flagged
        WHERE entries.title<>excluded.title OR entries.body<>excluded.body OR entries.link<>excluded.link
           OR (excluded.shown<>'' AND entries.shown<>excluded.shown) RETURNING *""",
        (source,method,ext,title,body,str(shown or "")[:100],link,received or now(),sha(norm(body)),int(bool(FLAGS.search(title+" "+body))),group)).fetchone()
    if row:
        ai_checklist.enqueue(conn,row)
    if group and not exists and method in ("capture","toast"):
        conn.execute("UPDATE group_history SET last_collected=? WHERE name=?",(now(),group))
    return not exists

def group_states(conn):
    return [dict(row) for row in conn.execute("""
        SELECT h.name,h.last_seen AS lastSeen,h.last_collected AS lastCollected,h.visible,
            (SELECT count(*) FROM entries e WHERE e.source='wechat' AND e.group_name=h.name) AS count
        FROM group_history h WHERE h.enabled=1 ORDER BY h.position""")]


def save_groups(conn, groups):
    if not isinstance(groups,list) or len(groups)>24 or any(not isinstance(g,str) for g in groups):
        raise ValueError("每次最多添加 24 个群，请逐行填写完整群名。")
    names=[g.strip() for g in groups if g.strip()]
    if any(len(g)>100 or any(ord(c)<32 for c in g) for g in names):
        raise ValueError("群名应为 1 到 100 个字，不能包含控制字符。")
    if len({norm(g) for g in names})!=len(names):
        raise ValueError("有重复的群名，请去掉重复项。")
    conn.execute("UPDATE group_history SET enabled=0,visible=0 WHERE enabled=1")
    conn.executemany("""INSERT INTO group_history(name,enabled,position) VALUES(?,1,?)
        ON CONFLICT(name) DO UPDATE SET enabled=1,position=excluded.position""",
        [(name,position) for position,name in enumerate(names)])

def init():
    DATA.mkdir(parents=True,exist_ok=True)
    (DATA/"open-tickets").mkdir(exist_ok=True)
    for ticket in (DATA/"open-tickets").iterdir():
        if re.fullmatch(r"[0-9a-f]{64}",ticket.name) and ticket.stat().st_mtime<time.time()-120:
            ticket.unlink(missing_ok=True)
    with db() as conn:
        conn.executescript("""PRAGMA journal_mode=WAL;
          CREATE TABLE IF NOT EXISTS entries(id INTEGER PRIMARY KEY,source TEXT NOT NULL,method TEXT NOT NULL,
          ext TEXT UNIQUE NOT NULL,title TEXT NOT NULL,body TEXT NOT NULL,shown TEXT,link TEXT,received TEXT NOT NULL,
          fingerprint TEXT NOT NULL,flagged INTEGER NOT NULL,done INTEGER NOT NULL DEFAULT 0,group_name TEXT NOT NULL DEFAULT '');
          CREATE INDEX IF NOT EXISTS idx_fingerprint ON entries(source,fingerprint,received);
          CREATE INDEX IF NOT EXISTS idx_received_order ON entries(received DESC,id DESC);
          CREATE TABLE IF NOT EXISTS channels(channel TEXT PRIMARY KEY,status TEXT,detail TEXT,checked TEXT,last_ok TEXT);
          CREATE TABLE IF NOT EXISTS sessions(hash TEXT PRIMARY KEY,expires INTEGER NOT NULL);
          CREATE TABLE IF NOT EXISTS group_history(name TEXT PRIMARY KEY,last_seen TEXT,last_collected TEXT,
            visible INTEGER NOT NULL DEFAULT 0,enabled INTEGER NOT NULL DEFAULT 1,position INTEGER NOT NULL DEFAULT 0);
          CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);""")
        conn.execute("CREATE INDEX IF NOT EXISTS idx_entries_group ON entries(source,group_name,received)")
        checklist.ensure_schema(conn)
        ai_checklist.ensure_schema(conn)
        reminders.ensure_schema(conn)
        conn.execute("INSERT OR IGNORE INTO settings VALUES('token',?)",(secrets.token_urlsafe(32),))
        key_file = DATA/"pairing.key"
        pairing = conn.execute("SELECT value FROM settings WHERE key='token'").fetchone()[0]
        if not key_file.exists() or key_file.read_text(encoding="utf-8").strip()!=pairing:
            temp=key_file.with_suffix(".tmp")
            temp.write_text(pairing,encoding="utf-8")
            temp.replace(key_file)
        conn.execute("DELETE FROM sessions WHERE expires<?",(time.time(),))
        provider.ensure_schema(conn)

def invoke(exe, *args):
    if not exe.is_file():
        return {"status":"unavailable","detail":"采集组件尚未就绪。"}
    result = subprocess.run([str(exe),*args],stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,timeout=35,creationflags=NO_WINDOW,cwd=exe.parent)
    obj = json.loads(result.stdout.decode("utf-8-sig"))
    if not isinstance(obj,dict):
        raise ValueError("unexpected output")
    return obj

def wx_title(body):
    match = re.search(r"[【《]([^】》]{2,50})[】》]",body)
    if match:
        return match.group(1)
    line = next((v.strip() for v in body.splitlines() if v.strip()),"班群消息")
    return line[:40]+("…" if len(line)>40 else "")

def ingest_windows(channel):
    with db() as conn:
        groups=[row['name'] for row in group_states(conn)]
        if not groups:
            state(conn,channel,"off","请先添加需要收录的微信群。")
            return
    if channel == "capture":
        obj = invoke(ROOT/"capture"/"WeChatCapture.exe","--groups",*groups)
    else:
        obj = invoke(ROOT/"toasts"/"ToastSource.exe","read-groups",*groups)
    status = str(obj.get("status","unavailable"))
    with db() as conn:
        state(conn,channel,status,obj.get("detail",""))
        if channel=="capture":
            conn.execute("UPDATE group_history SET visible=0 WHERE visible<>0")
        if status not in ("ok","empty","allowed"):
            return
        matched=set(groups).intersection(obj.get("matchedGroups",[])) if channel=="capture" else set()
        previous,visible={},{}
        for group in matched:
            conn.execute("UPDATE group_history SET visible=1,last_seen=? WHERE name=?",(now(),group))
            last=conn.execute("SELECT value FROM settings WHERE key=?",("capture_visible:"+group,)).fetchone()
            previous[group]=set(json.loads(last[0])) if last else set()
            visible[group]=set()
        for row in obj.get("items",[])[:120]:
            if not isinstance(row,dict):
                continue
            body = str(row.get("body") or "").strip()
            if not body:
                continue
            label = str(row.get("source","")).lower()
            group=str(row.get("group") or "")
            if label not in ("wechat","weixin","微信") or group not in groups or channel=="capture" and group not in matched:
                continue
            title = str(row.get("title") or "").strip()
            if not title or title==group:
                title = wx_title(body)
            fingerprint = sha(norm(body))
            if channel=="capture":
                visible[group].add(fingerprint)
                if fingerprint in previous[group]:
                    continue
            key = str(row.get("key") or (datetime.now().date().isoformat()+"|"+fingerprint))
            fresh=insert(conn,"wechat",channel,key,title,body,row.get("time") or "",group=group)
            if fresh and group and channel=="toast":
                conn.execute("UPDATE group_history SET last_seen=? WHERE name=?",(now(),group))
        for group,fingerprints in visible.items():
            conn.execute("INSERT OR REPLACE INTO settings VALUES(?,?)",("capture_visible:"+group,json.dumps(sorted(fingerprints))))

def poll():
    if not POLL_LOCK.acquire(blocking=False):
        return
    try:
        for channel in ("toast","capture"):
            try:
                ingest_windows(channel)
            except (OSError,ValueError,TimeoutError,subprocess.SubprocessError,sqlite3.Error):
                with db() as conn:
                    state(conn,channel,"unavailable","本次采集未完成，将在下次检查时重试。")
                    if channel=="capture":
                        conn.execute("UPDATE group_history SET visible=0 WHERE visible<>0")
    finally:
        POLL_LOCK.release()

def run_worker():
    while True:
        poll()
        time.sleep(POLL_PERIOD_SECONDS-time.time()%POLL_PERIOD_SECONDS)


def review():
    if not REVIEW_LOCK.acquire(blocking=False):
        return
    try:
        for _ in range(3):
            with db() as conn:
                config=provider.load(conn)
                if not config.enabled:
                    return
                batch=ai_checklist.batch(conn,12)
                state(conn,"ai","working","正在整理新通知。")
            notices=batch['notices']
            if notices:
                payload={**batch,'notices':[{k:v for k,v in row.items() if k!='revision'} for row in notices]}
                items=provider.complete(config,payload)
                known={item['id'] for item in batch['currentItems']}
                if any(not isinstance(item,dict) or (item.get('existingId') is not None and
                    (type(item['existingId']) is not int or item['existingId'] not in known)) for item in items):
                    raise provider.ProviderError('模型引用了不存在的清单项。新通知仍待整理。')
            else:
                items=[]
            with db() as conn:
                conn.execute('BEGIN IMMEDIATE')
                if provider.load(conn)!=config:
                    return
                result=ai_checklist.apply(conn,{'covered':[{'id':n['id'],'revision':n['revision']} for n in notices],'items':items})
                detail=f"已核对 {len(notices)} 条通知，写入 {result['itemsWritten']} 项。" if notices else '没有新的待整理通知。'
                state(conn,"ai","ok",detail)
            if not result['pending']:
                return
    except (ValueError,sqlite3.Error) as exc:
        message=str(exc) if isinstance(exc,provider.ProviderError) else '整理结果未能入库。待整理通知已保留。'
        with db() as conn:
            state(conn,"ai","error",message)
    finally:
        REVIEW_LOCK.release()


def run_review_worker():
    # Let the source collectors check the current hour's data before reviewing.
    offset_seconds=120
    while True:
        time.sleep((offset_seconds-time.time())%POLL_PERIOD_SECONDS)
        review()


def check_and_review():
    poll()
    review()
    REMINDER_WAKE.set()


def desktop_popup(items, *, more=0, test=False):
    if not REMINDER_POPUP.acquire(blocking=False):
        return 4
    try:
        payload=json.dumps({'items':items,'more':more,'test':test},ensure_ascii=False).encode('utf-8')
        result=subprocess.run([str(ROOT/'课讯清单.exe'),'--reminder'],input=payload,stdout=subprocess.DEVNULL,
                              stderr=subprocess.DEVNULL,creationflags=NO_WINDOW,timeout=24)
        return result.returncode
    except (OSError,subprocess.SubprocessError):
        return 1
    finally:
        REMINDER_POPUP.release()


def run_reminder_worker():
    while True:
        REMINDER_WAKE.clear()
        try:
            moment=datetime.now(checklist.CAMPUS_TZ)
            with db() as conn:
                due=reminders.ready(conn,moment)
            if due:
                items=[{'title':title,'when':display} for _,_,_,_,title,display in due[:3]]
                if desktop_popup(items,more=max(0,len(due)-3))==0:
                    with db() as conn:
                        reminders.mark_delivered(conn,due,moment)
        except (ValueError,sqlite3.Error):
            pass
        REMINDER_WAKE.wait(30)


def paired(conn, value):
    token = conn.execute("SELECT value FROM settings WHERE key='token'").fetchone()[0]
    return hmac.compare_digest(value.encode("utf-8"), ("Bearer "+token).encode("utf-8"))

def observe_time(item):
    observed = item.get("observed")
    stamp = datetime.now().astimezone()
    if isinstance(observed,(float,int)) and 946684800000 <= observed <= (time.time()+300)*1000:
        stamp = datetime.fromtimestamp(observed/1000).astimezone()
    shown=str(item.get("time") or "")[:100]
    for word,days in (("今天",0),("昨天",1),("前天",2)):
        if shown.startswith(word):
            shown=(stamp.date()-timedelta(days=days)).isoformat()+" "+shown[len(word):].strip()
            break
    if re.fullmatch(r"\d{1,2}:\d{2}",shown):
        shown=shown+"（"+stamp.date().isoformat()+" 采集）"
    return shown.strip(),stamp.isoformat(timespec="seconds")

def study_command(command):
    global STUDY_PROCESS
    exe=ROOT/"study"/"StudyInbox.exe"
    if not exe.is_file():
        return False
    with STUDY_LOCK:
        active=STUDY_PROCESS is not None and STUDY_PROCESS.poll() is None
        starting=command in ("--connect","--background")
        if starting and STUDY_SHUTDOWN.is_set():
            return False
        if command=="--background" and active:
            return True
        process=subprocess.Popen([str(exe),command],cwd=exe.parent,stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,creationflags=NO_WINDOW)
        if starting and not active:
            STUDY_PROCESS=process
    return True


def run_study_worker():
    while not STUDY_SHUTDOWN.is_set():
        if (DATA/"study.enabled").is_file():
            try:
                study_command("--background")
            except OSError:
                pass
        STUDY_SHUTDOWN.wait(30)

def autostart():
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER,r"Software\Microsoft\Windows\CurrentVersion\Run") as key:
            value=winreg.QueryValueEx(key,"CampusClassChecklist")[0]
            return str(ROOT/"课讯清单.exe").casefold() in str(value).casefold()
    except OSError:
        return False

def public_link(value):
    try:
        url = urlparse(str(value))
        if url.scheme=="https" and (url.hostname or "").endswith(".chaoxing.com") and not url.username and not url.password:
            return "https://notice.chaoxing.com/pc/notice/myNotice"
    except ValueError:
        pass
    return ""

class Handler(BaseHTTPRequestHandler):
    server_version = "LocalInbox"
    def log_message(self, *args):
        pass

    def reply(self, status, data=b"", kind="application/json; charset=utf-8", cookie=None):
        if not isinstance(data,bytes):
            data=json.dumps(data,ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type",kind)
        self.send_header("Content-Length",str(len(data)))
        self.send_header("Cache-Control","no-store")
        self.send_header("X-Content-Type-Options","nosniff")
        self.send_header("Referrer-Policy","no-referrer")
        if cookie:
            self.send_header("Set-Cookie",f"course_session={cookie}; Path=/; Max-Age=7776000; HttpOnly; SameSite=Strict")
        self.send_header("Content-Security-Policy","default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
        self.end_headers()
        if data:
            self.wfile.write(data)

    def allowed_host(self):
        return self.headers.get("Host")==HOST

    def same_ui_request(self):
        return self.allowed_host() and self.headers.get("X-Inbox-UI")=="1" and self.headers.get("Origin",f"http://{HOST}")==f"http://{HOST}" and self.headers.get("Sec-Fetch-Site","same-origin")!="cross-site"

    def ui(self):
        if not self.same_ui_request():
            return False
        try:
            cookies=SimpleCookie(self.headers.get("Cookie",""))
            token=cookies["course_session"].value
        except (CookieError,KeyError):
            return False
        if not re.fullmatch(r"[0-9a-f]{64}",token):
            return False
        with db() as conn:
            return bool(conn.execute("SELECT 1 FROM sessions WHERE hash=? AND expires>?",(sha(token),time.time())).fetchone())

    def do_GET(self):
        if not self.allowed_host():
            return self.reply(403,{})
        path=urlparse(self.path).path
        if path=="/health":
            return self.reply(200,{"app":"CampusClassChecklist","version":4})
        files={"/":("index.html","text/html"),"/app.css":("app.css","text/css"),"/app.js":("app.js","application/javascript"),
               "/icon.ico":("icon.ico","image/x-icon"),"/icon.png":("icon.png","image/png"),
               "/favicon.ico":("icon.ico","image/x-icon")}
        if path in files:
            name,kind=files[path]
            mime=kind if kind.startswith('image/') else kind+"; charset=utf-8"
            return self.reply(200,(ROOT/"web"/name).read_bytes(),mime)
        if not self.ui():
            return self.reply(401,{})
        if path=="/api/overview":
            with db() as conn:
                channels=[dict(r) for r in conn.execute("SELECT * FROM channels")]
                entries,total=get_feed(conn,self.path)
                groups=group_states(conn)
                review=ai_checklist.status(conn)
                settings=provider.load(conn).public()
                desktop_reminders=reminders.enabled(conn)
                count=conn.execute("SELECT count(*) FROM entries").fetchone()[0]
            return self.reply(200,{"groups":groups,"channels":channels,"entries":entries,"total":total,"archiveCount":count,
                "time":now(),"autostart":autostart(),"studyAvailable":(ROOT/"study"/"StudyInbox.exe").is_file(),
                "aiReview":review,"provider":settings,"desktopReminders":desktop_reminders})
        if path=="/api/checklist":
            params={key:v[-1] for key,v in parse_qs(urlparse(self.path).query).items()}
            page=params.get("page","1")
            page=int(page) if page.isascii() and page.isdigit() and len(page)<10 else 1
            with db() as conn:
                result=checklist.get_items(conn,state=params.get("view","open"),kind=params.get("kind","all"),
                    group=params.get("group",""),source=params.get("source","all"),q=params.get("q",""),page=max(1,page),
                    study_related=params.get("studyRelated")=="1")
                if reminders.enabled(conn):
                    moment=datetime.now(checklist.CAMPUS_TZ)
                    for item in result['items']:
                        item['nextReminder']=reminders.next_notice(conn,item,moment)
            return self.reply(200,result)
        return self.reply(404,{})

    def do_POST(self):
        if not self.allowed_host():
            return self.reply(403,{})
        path=urlparse(self.path).path
        if path=="/api/chaoxing":
            origin=self.headers.get("Origin","")
            if origin:
                return self.reply(403,{})
            with db() as conn:
                if not paired(conn,self.headers.get("Authorization","")):
                    return self.reply(401,{"error":"配对码无效"})
        elif path=="/api/open" and self.same_ui_request():
            pass
        elif not self.ui():
            return self.reply(403,{})
        try:
            size=int(self.headers.get("Content-Length","0"))
            if size<0 or size>1024*1024:
                return self.reply(413,{})
            payload=json.loads(self.rfile.read(size) or b"{}")
            if not isinstance(payload,dict):
                raise ValueError()
        except (ValueError,UnicodeError):
            return self.reply(400,{})
        if path=="/api/open":
            ticket=payload.get("ticket","")
            if not isinstance(ticket,str) or not re.fullmatch(r"[0-9a-f]{64}",ticket):
                return self.reply(403,{})
            file=DATA/"open-tickets"/ticket
            try:
                age=time.time()-file.stat().st_mtime
                file.unlink()
                if not -5<=age<=120:
                    return self.reply(403,{})
            except OSError:
                return self.reply(403,{})
            cookie=secrets.token_hex(32)
            with db() as conn:
                conn.execute("INSERT INTO sessions VALUES(?,?)",(sha(cookie),int(time.time()+7776000)))
            return self.reply(200,{"ok":True},cookie=cookie)
        if path=="/api/chaoxing":
            items=payload.get("items")
            if not isinstance(items,list) or len(items)>300:
                return self.reply(400,{})
            with db() as conn:
                for item in items:
                    if not isinstance(item,dict) or not item.get("id"):
                        continue
                    shown,observed=observe_time(item)
                    insert(conn,"chaoxing","study",item["id"],item.get("title"),item.get("text"),shown,public_link(item.get("url","")),observed)
                state(conn,"study",str(payload.get("status","ok"))[:30],payload.get("detail","学习通页面已连接。"))
            return self.reply(200,{"ok":True,"received":len(items)})
        if path=="/api/groups":
            try:
                with db() as conn:
                    save_groups(conn,payload.get('groups'))
            except ValueError as exc:
                return self.reply(400,{"error":str(exc)})
            return self.reply(200,{"ok":True})
        if path in ("/api/provider/test","/api/provider/save"):
            try:
                if path.endswith('/test'):
                    with db() as conn:
                        config=provider.details(payload,provider.load(conn))
                    provider.verify(config)
                    return self.reply(200,{"ok":True})
                with db() as conn:
                    conn.execute('BEGIN IMMEDIATE')
                    config=provider.details(payload,provider.load(conn))
                    provider.save(conn,config)
                    state(conn,'ai','ready' if config.enabled else 'off','已开启每小时整理。' if config.enabled else '已暂停 AI 整理。')
                return self.reply(200,{"ok":True,"provider":config.public()})
            except provider.ProviderError as exc:
                return self.reply(422,{"error":str(exc)})
        if path=="/api/provider/forget":
            with db() as conn:
                conn.execute('DELETE FROM model_config')
                state(conn,'ai','off','接口和密钥已清除。')
            return self.reply(200,{"ok":True})
        if path=="/api/checklist/done":
            revision=payload.get('revision')
            if (type(payload.get("id")) is not int or type(payload.get("done")) is not bool or
                (revision is not None and type(revision) is not int)):
                return self.reply(400,{})
            with db() as conn:
                changed=checklist.set_done(conn,payload["id"],payload["done"],revision)
            if not changed and revision is not None:
                return self.reply(409,{"error":"清单有变更，请查看最新安排。"})
            REMINDER_WAKE.set()
            return self.reply(200 if changed else 404,{"ok":bool(changed)})
        if path=="/api/checklist/acknowledge":
            if type(payload.get('id')) is not int or type(payload.get('revision')) is not int:
                return self.reply(400,{})
            with db() as conn:
                changed=checklist.acknowledge(conn,payload['id'],payload['revision'])
            if not changed:
                return self.reply(409,{"error":"安排又有变化，请核对最新通知。"})
            return self.reply(200,{"ok":True})
        if path=="/api/reminders":
            if type(payload.get('enabled')) is not bool:
                return self.reply(400,{})
            with db() as conn:
                reminders.set_enabled(conn,payload['enabled'])
            REMINDER_WAKE.set()
            return self.reply(200,{"ok":True})
        if path=="/api/reminders/test":
            result=desktop_popup([{'title':'课程提醒示例','when':'测试提醒 · 可以关闭或点击「查看清单」'}],test=True)
            if result==0:
                return self.reply(200,{"ok":True})
            error={3:'请在 Windows 桌面解锁时测试。',4:'桌面上已有一条提醒，请关闭后再试。'}.get(result,'未能显示提醒，请确认使用新版课讯清单启动。')
            return self.reply(503,{"error":error})
        if path=="/api/done":
            if type(payload.get("id")) is not int or type(payload.get("done")) is not bool:
                return self.reply(400,{})
            with db() as conn:
                changed=conn.execute("UPDATE entries SET done=? WHERE id=?",(int(payload["done"]),payload["id"])).rowcount
            return self.reply(200 if changed else 404,{"ok":bool(changed)})
        if path=="/api/check":
            threading.Thread(target=check_and_review,daemon=True).start()
            return self.reply(202,{"ok":True})
        if path=="/api/autostart" and type(payload.get("enabled")) is bool:
            exe=ROOT/"课讯清单.exe"
            command="--autostart-on" if payload["enabled"] else "--autostart-off"
            try:
                result=subprocess.run([str(exe),command],timeout=8,creationflags=NO_WINDOW)
            except (OSError,subprocess.SubprocessError):
                return self.reply(503,{"ok":False})
            return self.reply(200 if result.returncode==0 else 503,{"ok":result.returncode==0,"enabled":autostart()})
        if path=="/api/toast-access":
            try:
                subprocess.Popen([str(ROOT/"toasts"/"ToastSource.exe"),"enable"],cwd=ROOT,stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,creationflags=NO_WINDOW)
            except OSError:
                return self.reply(503,{"ok":False})
            return self.reply(202,{"ok":True})
        if path in ("/api/study-connect","/api/study-disconnect"):
            try:
                available=study_command("--connect" if path.endswith("-connect") else "--disconnect")
            except OSError:
                available=False
            return self.reply(202 if available else 503,{"ok":available})
        if path=="/api/stop":
            STUDY_SHUTDOWN.set()
            try:
                study_command("--stop")
            except OSError:
                pass
            self.reply(200,{"ok":True})
            threading.Thread(target=self.server.shutdown,daemon=True).start()
            return
        return self.reply(404,{})

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--headless",action="store_true")
    args=parser.parse_args()
    try:
        server=ThreadingHTTPServer(("127.0.0.1",PORT),Handler)
    except OSError:
        return 1
    init()
    threading.Thread(target=run_study_worker,daemon=True).start()
    threading.Thread(target=run_worker,daemon=True).start()
    threading.Thread(target=run_review_worker,daemon=True).start()
    threading.Thread(target=run_reminder_worker,daemon=True).start()
    if not args.headless:
        ticket=secrets.token_hex(32)
        (DATA/"open-tickets"/ticket).touch(exist_ok=False)
        webbrowser.open(f"http://{HOST}/#open={ticket}")
    server.serve_forever()

if __name__=="__main__":
    sys.exit(main())
