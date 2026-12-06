"""Local queue and checked writes for Codex checklist reviews."""
import hashlib
import json
import re
from datetime import date, datetime

from checklist import clock_from_display


def ensure_schema(conn):
    conn.execute("""CREATE TABLE IF NOT EXISTS ai_notice_reviews(
        entry_id INTEGER PRIMARY KEY, revision TEXT NOT NULL, reviewed INTEGER NOT NULL DEFAULT 0)""")
    conn.execute("CREATE INDEX IF NOT EXISTS ai_notice_pending ON ai_notice_reviews(reviewed,entry_id)")
    conn.execute("""CREATE TRIGGER IF NOT EXISTS ai_notice_delete AFTER DELETE ON entries
        BEGIN DELETE FROM ai_notice_reviews WHERE entry_id=OLD.id; END""")


def digest(value):
    return hashlib.sha256(json.dumps(value,ensure_ascii=False).encode('utf-8')).hexdigest()


def enqueue(conn, row):
    revision = digest([row[k] for k in ('ext','title','body','shown','link','received','group_name')])
    conn.execute("""INSERT INTO ai_notice_reviews(entry_id,revision) VALUES(?,?)
        ON CONFLICT(entry_id) DO UPDATE SET revision=excluded.revision,reviewed=0
        WHERE ai_notice_reviews.revision<>excluded.revision""", (row['id'],revision))


def status(conn):
    pending = conn.execute("SELECT count(*) FROM ai_notice_reviews WHERE reviewed=0").fetchone()[0]
    last = conn.execute("SELECT value FROM settings WHERE key='ai_last_check'").fetchone()
    return {'pending':pending, 'lastCheck':last[0] if last else ''}


def batch(conn, limit):
    notices = conn.execute("""SELECT e.id,r.revision,e.source,e.group_name AS 'group',e.title,
        substr(e.body,1,3500) AS body,e.shown AS sentAt,e.received AS recordedAt
        FROM ai_notice_reviews r JOIN entries e ON e.id=r.entry_id WHERE r.reviewed=0
        ORDER BY e.id LIMIT ?""", (limit,)).fetchall()
    items = conn.execute("""SELECT t.id,t.title,t.detail,t.kind,t.condition,t.schedule AS 'when',
        t.day AS date,t.date_role AS dateRole,t.clock AS time,t.location,t.cancelled,t.done, (SELECT group_concat(DISTINCT e.group_name)
            FROM checklist_refs r JOIN entries e ON e.id=r.entry_id WHERE r.item_id=t.id) AS groups
        FROM checklist_items t WHERE EXISTS(SELECT 1 FROM checklist_refs r WHERE r.item_id=t.id)
        AND t.done=? ORDER BY t.id DESC LIMIT ?""", (0,50)).fetchall() if notices else []
    if notices:
        items += conn.execute("""SELECT id,title,kind,condition,schedule AS 'when',day AS date,date_role AS dateRole,
            clock AS time,location,cancelled,done
            FROM checklist_items WHERE done=1 AND EXISTS(SELECT 1 FROM checklist_refs r
                WHERE r.item_id=checklist_items.id) ORDER BY id DESC LIMIT 15""").fetchall()
    return {'notices':[dict(row) for row in notices], 'currentItems':[dict(row) for row in items]}


def field(item, key, limit, required=False):
    value = item.get(key, '')
    if not isinstance(value,str) or len(value)>limit or required and not value.strip():
        raise ValueError('内容无效或过长: '+key)
    return value.strip()


def write_item(conn, existing, key, values, change):
    title,detail,kind,condition,schedule,day,role,clock,location=values
    if existing is None:
        return conn.execute("""INSERT INTO checklist_items(item_key,title,detail,kind,condition,schedule,day,date_role,
            clock,location,cancelled,change_kind) VALUES(?,?,?,?,?,?,?,?,?,?,?,?) RETURNING id""",
            (key,*values,int(change=='cancelled'),change)).fetchone()[0]
    prior=conn.execute("SELECT * FROM checklist_items WHERE id=?",(existing,)).fetchone()
    if not schedule:
        schedule,day,role,clock=(prior[name] for name in ('schedule','day','date_role','clock'))
    location=location or prior['location']
    cancelled=change=='cancelled' or (prior['cancelled'] and change!='rescheduled')
    dates_changed=bool(prior['day'] and day and (prior['day']!=day or prior['date_role']!=role))
    clock_changed=bool(prior['clock'] and clock and prior['clock']!=clock)
    place_changed=bool(prior['location'] and location!=prior['location'])
    confirmed_change=change=='rescheduled' and (schedule!=prior['schedule'] or location!=prior['location'])
    changed=bool(cancelled!=bool(prior['cancelled']) or dates_changed or clock_changed or place_changed or confirmed_change)
    previous=' · '.join(filter(None,(prior['schedule'],prior['location']))) if changed else prior['previous_schedule']
    badge=('cancelled' if cancelled else 'updated') if changed else prior['change_kind']
    conn.execute("""UPDATE checklist_items SET title=?,detail=?,kind=?,condition=?,schedule=?,day=?,date_role=?,clock=?,
        location=?,cancelled=?,previous_schedule=?,change_kind=?,needs_review=?,revision=revision+? WHERE id=?""",
        (title,detail,kind,condition,schedule,day,role,clock,location,int(cancelled),previous,badge,
         int(prior['needs_review'] or (changed and prior['done'])),int(changed),existing))
    return existing


def apply(conn, document):
    if not isinstance(document,dict) or not all(isinstance(document.get(k),list) for k in ('covered','items')):
        raise ValueError('结果必须含 covered 和 items 两个数组。')
    if len(document['covered'])>25 or len(document['items'])>60:
        raise ValueError('此批结果超出容量。')
    covered = {}
    for notice in document['covered']:
        if not isinstance(notice,dict) or type(notice.get('id')) is not int or notice['id'] in covered:
            raise ValueError('covered 通知编号无效或重复。')
        row = conn.execute("SELECT revision FROM ai_notice_reviews WHERE entry_id=? AND reviewed=0",(notice['id'],)).fetchone()
        if not row or row[0]!=notice.get('revision'):
            raise ValueError('有通知已经更新或处理。请重新读取批次。')
        covered[notice['id']] = row[0]

    used = set()
    kept = set()
    for item in document['items']:
        if not isinstance(item,dict):
            raise ValueError('清单事项无效。')
        ids = item.get('evidenceIds')
        if not isinstance(ids,list) or not ids or any(type(x) is not int or x not in covered for x in ids):
            raise ValueError('每个事项必须引用本批已核对的通知编号。')
        title = field(item,'title',100,required=True)
        detail = field(item,'detail',650,required=True)
        kind = field(item,'kind',12,required=True)
        condition = field(item,'condition',150,required=kind=='conditional')
        schedule = field(item,'when',160)
        day = field(item,'date',10)
        role = field(item,'dateRole',5)
        location = field(item,'location',120)
        clock = field(item,'time',20)
        change = field(item,'change',16)
        if kind not in ('action','conditional','info') or role not in ('','due','event','start','check'):
            raise ValueError('事项分类或日期类型无效。')
        if change not in ('','cancelled','rescheduled'):
            raise ValueError('事项变更类型无效。')
        if day and date.fromisoformat(day).isoformat()!=day:
            raise ValueError('日期应为 YYYY-MM-DD。')
        if day and (not role or not schedule) or role and not schedule:
            raise ValueError('有结构化日期时需要可读时间和日期类型。')
        if not re.fullmatch(r'(?:[01]\d|2[0-3]):[0-5]\d',clock):
            clock=clock_from_display(schedule) if day else ''
        if not day:
            clock=''

        existing = item.get('existingId')
        if existing is not None and (type(existing) is not int or not conn.execute("""SELECT 1 FROM checklist_refs
            WHERE item_id=? LIMIT 1""",(existing,)).fetchone()):
            raise ValueError('不存在可更新的事项编号。')
        key = 'ai:'+digest([sorted(set(ids)),title])
        if existing is None:
            match=conn.execute("SELECT id FROM checklist_items WHERE item_key=?",(key,)).fetchone()
            if match:
                existing=match[0]
            elif change=='' and day:
                matches=conn.execute("""SELECT t.id FROM checklist_items t WHERE t.title=? AND t.detail=? AND t.kind=?
                    AND t.day=? AND t.date_role=? AND t.cancelled=0 AND EXISTS
                    (SELECT 1 FROM checklist_refs r WHERE r.item_id=t.id) LIMIT 2""",(title,detail,kind,day,role)).fetchall()
                if len(matches)==1 and matches[0][0] not in used:
                    existing=matches[0][0]
        identity = existing if existing is not None else key
        if identity in used:
            raise ValueError('同一事项在一批中只能写入一次。')
        used.add(identity)
        target=write_item(conn,existing,key,(title,detail,kind,condition,schedule,day,role,clock,location),change)
        conn.executemany("INSERT OR IGNORE INTO checklist_refs VALUES(?,?)",[(target,x) for x in set(ids)])
        kept.update((target,x) for x in ids)

    for entry_id in covered:
        prior = conn.execute("""SELECT r.item_id FROM checklist_refs r JOIN checklist_items t ON t.id=r.item_id
            WHERE r.entry_id=? AND t.touched=0 AND t.done=0
            AND (t.item_key LIKE 'ai:%' OR t.item_key LIKE 'generic:%')""",(entry_id,)).fetchall()
        remove = [(r[0],entry_id) for r in prior if (r[0],entry_id) not in kept]
        conn.executemany("DELETE FROM checklist_refs WHERE item_id=? AND entry_id=?",remove)
    conn.executemany("UPDATE ai_notice_reviews SET reviewed=1 WHERE entry_id=?",[(i,) for i in covered])
    checked = datetime.now().astimezone().isoformat(timespec='seconds')
    conn.execute("INSERT OR REPLACE INTO settings VALUES('ai_last_check',?)",(checked,))
    return {'reviewed':len(covered),'itemsWritten':len(used),**status(conn)}
