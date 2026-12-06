"""Storage and queries for the user's checkable items."""
import re
from datetime import date, datetime, timedelta, timezone
from urllib.parse import urlsplit

PAGE_SIZE = 40
CAMPUS_TZ = timezone(timedelta(hours=8))
CLOCK = re.compile(r"(?<![\d:])(?:(上午|中午|下午|晚上|凌晨)\s*)?([01]?\d|2[0-3])[:：]([0-5]\d)(?!\d)")


def ensure_schema(conn):
    conn.execute("""CREATE TABLE IF NOT EXISTS checklist_items(
        id INTEGER PRIMARY KEY, item_key TEXT UNIQUE NOT NULL, title TEXT NOT NULL, detail TEXT NOT NULL,
        kind TEXT NOT NULL, condition TEXT NOT NULL, schedule TEXT NOT NULL, day TEXT NOT NULL,
        date_role TEXT NOT NULL, done INTEGER NOT NULL DEFAULT 0, touched INTEGER NOT NULL DEFAULT 0)""")
    conn.execute("""CREATE TABLE IF NOT EXISTS checklist_refs(
        item_id INTEGER NOT NULL, entry_id INTEGER NOT NULL, PRIMARY KEY(item_id,entry_id))""")
    conn.execute("CREATE INDEX IF NOT EXISTS ck_refs_entry ON checklist_refs(entry_id,item_id)")
    columns={row[1] for row in conn.execute("PRAGMA table_info(checklist_items)")}
    for name,definition in {
        'clock': "TEXT NOT NULL DEFAULT ''", 'location': "TEXT NOT NULL DEFAULT ''",
        'previous_schedule': "TEXT NOT NULL DEFAULT ''", 'change_kind': "TEXT NOT NULL DEFAULT ''",
        'cancelled': 'INTEGER NOT NULL DEFAULT 0', 'needs_review': 'INTEGER NOT NULL DEFAULT 0',
        'revision': 'INTEGER NOT NULL DEFAULT 0', 'completed_at': "TEXT NOT NULL DEFAULT ''",
    }.items():
        if name not in columns:
            conn.execute(f"ALTER TABLE checklist_items ADD COLUMN {name} {definition}")
    if 'clock' not in columns:
        rows=conn.execute("SELECT id,schedule FROM checklist_items WHERE day<>''").fetchall()
        conn.executemany("UPDATE checklist_items SET clock=? WHERE id=?",
                         [(clock_from_display(schedule),item_id) for item_id,schedule in rows])
    conn.execute("""CREATE TRIGGER IF NOT EXISTS ck_entries_delete AFTER DELETE ON entries
        BEGIN DELETE FROM checklist_refs WHERE entry_id=OLD.id; END""")


def set_done(conn, id, done, revision=None):
    if type(id) is not int or type(done) is not bool:
        return False
    changed=conn.execute("""UPDATE checklist_items SET done=?,touched=1,needs_review=0,
                         completed_at=CASE WHEN ?=0 THEN '' WHEN done=1 THEN completed_at ELSE ? END WHERE id=?
                         AND (? IS NULL OR revision=?)
                         AND EXISTS(SELECT 1 FROM checklist_refs WHERE item_id=checklist_items.id)""",
                         (int(done),int(done),datetime.now(CAMPUS_TZ).isoformat(timespec='seconds'),id,revision,revision))
    return bool(changed.rowcount)


def acknowledge(conn, id, revision):
    changed=conn.execute("UPDATE checklist_items SET needs_review=0 WHERE id=? AND needs_review=1 AND revision=?",
                         (id,revision))
    return bool(changed.rowcount)


def clock_from_display(schedule):
    matches=CLOCK.findall(schedule)
    if len(matches)!=1:
        return ''
    period,hour,minute=matches[0]
    hour=int(hour)
    if period in ('下午','晚上','中午') and 1<=hour<=11:
        hour+=12
    elif period in ('凌晨','上午') and hour==12:
        hour=0
    return f'{hour:02d}:{minute}'


def good_link(link):
    try:
        url=urlsplit(link or "")
        return url.scheme=="https" and bool(url.hostname) and not url.username and not url.password
    except ValueError:
        return False


def evidence_links(evidence):
    links={}
    for entry in evidence:
        url=entry["link"]
        if url in links or not good_link(url):
            continue
        if url.rstrip("/").lower()=="https://i.chaoxing.com":
            label="学习通个人空间"
        else:
            label="学习通收件箱" if entry["source"]=="chaoxing" else "群通知相关页面"
        links[url]={"label":label,"url":url}
    return list(links.values())


def get_items(conn, *, state="open", kind="all", group="", source="all", q="", page=1, today=None, study_related=False):
    """Read one page of tasks. Evidence filter determines which tasks are in scope."""
    if isinstance(today,date):
        today=today.isoformat()
    moment=datetime.now(CAMPUS_TZ)
    current=today or moment.date().isoformat()
    current_date=date.fromisoformat(current)
    week=(current_date+timedelta(days=7)).isoformat()
    try:
        page=max(1,min(10000000,int(page)))
    except (ValueError,TypeError):
        page=1
    group_sql="e.group_name"
    ref_scope=["r.item_id=t.id"]
    args=[]
    if group and group!="all":
        ref_scope.append(group_sql+"=?")
        args.append(group)
    if source in ("wechat","chaoxing"):
        ref_scope.append("e.source=?")
        args.append(source)
    scoped="EXISTS(SELECT 1 FROM checklist_refs r JOIN entries e ON e.id=r.entry_id WHERE "+" AND ".join(ref_scope)+")"
    if study_related:
        scoped+=""" AND (instr(t.title||t.detail,'学习通')>0 OR EXISTS(
            SELECT 1 FROM checklist_refs sr JOIN entries se ON se.id=sr.entry_id WHERE sr.item_id=t.id AND
            (se.source='chaoxing' OR (se.source='wechat' AND instr(se.title||se.body,'学习通')>0))))"""
    if q and q.strip():
        scoped+=" AND instr(lower(t.title||' '||t.detail||' '||t.condition||' '||t.schedule),lower(?))>0"
        args.append(q.strip()[:300])
    counts=dict.fromkeys(["open","done","action","conditional","info"],0)
    conn.execute("SAVEPOINT read_checklist")
    try:
        for row_kind,done,review,n in conn.execute("SELECT kind,done,needs_review,count(*) FROM checklist_items t WHERE "+scoped+" GROUP BY kind,done,needs_review",args):
            if done:
                counts['done']+=n
            if not done or review:
                counts['open']+=n
                counts[row_kind]+=n
        filters=scoped
        if state=="open":
            filters+=" AND (t.done=0 OR t.needs_review=1)"
        elif state=="done":
            filters+=" AND t.done=1"
        if kind in ("action","conditional","info"):
            filters+=" AND t.kind=?"
            args.append(kind)
        total=conn.execute("SELECT count(*) FROM checklist_items t WHERE "+filters,args).fetchone()[0]
        query="""WITH calendar(today,week,tick) AS (SELECT ?,?,?)
            SELECT t.id,t.title,t.detail,t.kind,t.condition,t.schedule,t.day,t.date_role,t.done,t.clock,t.location,
                   t.previous_schedule,t.change_kind,t.cancelled,t.needs_review,t.revision,
                   CASE WHEN t.needs_review=1 THEN 0 WHEN t.cancelled=1 THEN 7 WHEN t.kind='info' THEN 6
                        WHEN t.day='' THEN 5
                        WHEN t.day<calendar.today OR (t.day=calendar.today AND t.date_role='due' AND t.clock<>'' AND t.clock<=calendar.tick) THEN 2
                        WHEN t.day=calendar.today THEN 1 WHEN t.day<=calendar.week THEN 3 ELSE 4 END AS bucket
            FROM checklist_items t CROSS JOIN calendar WHERE """+filters
        query+=(" ORDER BY t.completed_at DESC,t.id DESC" if state=='done' else
                " ORDER BY bucket,t.day,CASE WHEN t.clock='' THEN '24:00' ELSE t.clock END,t.id DESC")
        query+=" LIMIT ? OFFSET ?"
        tick=moment.strftime('%H:%M') if current==moment.date().isoformat() else '00:00'
        rows=conn.execute(query,[current,week,tick,*args,PAGE_SIZE,PAGE_SIZE*(page-1)]).fetchall()
        items=[]
        for values in rows:
            item=dict(zip(("id","title","detail","kind","condition","when","date","dateRole","done","clock","location",
                           "previousSchedule","change","cancelled","needsReview","revision","bucket"),values))
            for flag in ('done','cancelled','needsReview'):
                item[flag]=bool(item[flag])
            ev=conn.execute("SELECT e.id,e.source,"+group_sql+""",e.title,e.body,e.shown,e.received,e.method,e.link
                       FROM checklist_refs r JOIN entries e ON e.id=r.entry_id WHERE r.item_id=?
                       ORDER BY CASE e.method WHEN 'reviewed' THEN 0 ELSE 1 END,e.received DESC,e.id DESC""",(item["id"],))
            evidence=[dict(zip(("id","source","group","title","body","shown","received","method","link"),record)) for record in ev]
            primary=next((r for r in evidence if (source not in ("wechat","chaoxing") or source==r["source"]) and (group in ("","all") or r["group"]==group)),evidence[0])
            item.update({"source":primary["source"],"group":primary["group"],"evidence":evidence,
                         "updated":max(r["received"] for r in evidence),
                         "links":evidence_links(evidence)})
            items.append(item)
    finally:
        conn.execute("RELEASE read_checklist")
    return {"items":items,"total":total,"counts":counts,"page":page,"pageSize":PAGE_SIZE}
