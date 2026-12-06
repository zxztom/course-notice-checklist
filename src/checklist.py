"""Storage and queries for the user's checkable items."""
from datetime import date
from urllib.parse import urlsplit

PAGE_SIZE = 40


def ensure_schema(conn):
    conn.execute("""CREATE TABLE IF NOT EXISTS checklist_items(
        id INTEGER PRIMARY KEY, item_key TEXT UNIQUE NOT NULL, title TEXT NOT NULL, detail TEXT NOT NULL,
        kind TEXT NOT NULL, condition TEXT NOT NULL, schedule TEXT NOT NULL, day TEXT NOT NULL,
        date_role TEXT NOT NULL, done INTEGER NOT NULL DEFAULT 0, touched INTEGER NOT NULL DEFAULT 0)""")
    conn.execute("""CREATE TABLE IF NOT EXISTS checklist_refs(
        item_id INTEGER NOT NULL, entry_id INTEGER NOT NULL, PRIMARY KEY(item_id,entry_id))""")
    conn.execute("CREATE INDEX IF NOT EXISTS ck_refs_entry ON checklist_refs(entry_id,item_id)")
    conn.execute("""CREATE TRIGGER IF NOT EXISTS ck_entries_delete AFTER DELETE ON entries
        BEGIN DELETE FROM checklist_refs WHERE entry_id=OLD.id; END""")


def set_done(conn, id, done):
    if type(id) is not int or type(done) is not bool:
        return False
    changed=conn.execute("""UPDATE checklist_items SET done=?,touched=1 WHERE id=?
                         AND EXISTS(SELECT 1 FROM checklist_refs WHERE item_id=checklist_items.id)""",(int(done),id))
    return bool(changed.rowcount)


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
    current=today or date.today().isoformat()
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
        for row_kind,done,n in conn.execute("SELECT kind,done,count(*) FROM checklist_items t WHERE "+scoped+" GROUP BY kind,done",args):
            counts["done" if done else "open"]+=n
            if not done:
                counts[row_kind]+=n
        filters=scoped
        if state in ("open","done"):
            filters+=" AND t.done=?"
            args.append(int(state=="done"))
        if kind in ("action","conditional","info"):
            filters+=" AND t.kind=?"
            args.append(kind)
        total=conn.execute("SELECT count(*) FROM checklist_items t WHERE "+filters,args).fetchone()[0]
        query="""SELECT t.id,t.title,t.detail,t.kind,t.condition,t.schedule,t.day,t.date_role,t.done FROM checklist_items t WHERE """+filters+"""
            ORDER BY t.done,
                CASE t.kind WHEN 'info' THEN 2 WHEN 'conditional' THEN 1 ELSE 0 END,
                CASE WHEN t.day='' THEN 1 WHEN t.day<? AND t.date_role IN ('event','start') THEN 2 ELSE 0 END,
                t.day, t.id LIMIT ? OFFSET ?"""
        rows=conn.execute(query,[*args,current,PAGE_SIZE,PAGE_SIZE*(page-1)]).fetchall()
        items=[]
        for values in rows:
            item=dict(zip(("id","title","detail","kind","condition","when","date","dateRole","done"),values))
            item["done"]=bool(item["done"])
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
