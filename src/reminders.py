"""Choose and record Windows reminders for dated campus tasks."""
from datetime import date, datetime, time, timedelta

from checklist import CAMPUS_TZ


QUIET_FROM = 22
QUIET_UNTIL = 8
ROLES = ('due','event','start')


def ensure_schema(conn):
    conn.execute("""CREATE TABLE IF NOT EXISTS reminder_deliveries (
        item_id INTEGER NOT NULL, schedule_key TEXT NOT NULL, slot INTEGER NOT NULL, delivered TEXT NOT NULL,
        PRIMARY KEY(item_id,schedule_key))""")


def enabled(conn):
    row=conn.execute("SELECT value FROM settings WHERE key='desktop_reminders'").fetchone()
    return row is None or row[0]=='1'


def set_enabled(conn, value):
    conn.execute("INSERT OR REPLACE INTO settings VALUES('desktop_reminders',?)",('1' if value else '0',))


def at(day, hour, minute=0):
    return datetime.combine(day,time(hour,minute),CAMPUS_TZ)


def before_quiet(stamp):
    if stamp.hour<QUIET_UNTIL:
        return at(stamp.date()-timedelta(days=1),QUIET_FROM-1,55)
    if stamp.hour>=QUIET_FROM:
        return at(stamp.date(),QUIET_FROM-1,55)
    return stamp


def schedule_for(day, clock, role):
    day=date.fromisoformat(day)
    if not clock:
        return at(day+timedelta(days=1),0), (at(day-timedelta(days=1),18),at(day,9))
    hour,minute=map(int,clock.split(':'))
    target=at(day,hour,minute)
    leads=(timedelta(days=1),timedelta(hours=2)) if role=='due' else (timedelta(hours=2),timedelta(minutes=30))
    return target, tuple(sorted({before_quiet(target-lead) for lead in leads}))


def next_notice(conn, item, now):
    if item['done'] or item['cancelled'] or item['kind']!='action' or item['dateRole'] not in ROLES or not item['date']:
        return ''
    key='|'.join((item['date'],item['clock'],item['dateRole']))
    sent=conn.execute("SELECT slot FROM reminder_deliveries WHERE item_id=? AND schedule_key=?",(item['id'],key)).fetchone()
    expires,slots=schedule_for(item['date'],item['clock'],item['dateRole'])
    unsent=slots[sent[0] if sent else 0:]
    if not unsent or expires<=now:
        return ''
    scheduled=max(now,unsent[0])
    if scheduled.hour<QUIET_UNTIL:
        scheduled=at(scheduled.date(),QUIET_UNTIL)
    elif scheduled.hour>=QUIET_FROM:
        scheduled=at(scheduled.date()+timedelta(days=1),QUIET_UNTIL)
    return scheduled.isoformat(timespec='seconds') if scheduled<expires else ''


def ready(conn, now):
    now=now.astimezone(CAMPUS_TZ)
    if not enabled(conn) or not QUIET_UNTIL<=now.hour<QUIET_FROM:
        return []
    rows=conn.execute("""SELECT t.id,t.title,t.schedule,t.day,t.clock,t.date_role,
        t.day||'|'||t.clock||'|'||t.date_role AS schedule_key,coalesce(r.slot,0) AS last_slot
        FROM checklist_items t LEFT JOIN reminder_deliveries r
        ON r.item_id=t.id AND r.schedule_key=t.day||'|'||t.clock||'|'||t.date_role
        WHERE t.done=0 AND t.cancelled=0 AND t.kind='action' AND t.date_role IN ('due','event','start')
        AND t.day>=? AND t.day<=? AND EXISTS(SELECT 1 FROM checklist_refs c WHERE c.item_id=t.id)""",
        (now.date().isoformat(),(now.date()+timedelta(days=2)).isoformat()))
    notices=[]
    for item_id,title,display,day,clock,role,key,last_slot in rows:
        expires,slots=schedule_for(day,clock,role)
        eligible=sum(stamp<=now for stamp in slots)
        if now<expires and eligible>last_slot:
            notices.append((expires,item_id,key,eligible,title,display))
    return sorted(notices)


def mark_delivered(conn, notices, now):
    stamp=now.astimezone(CAMPUS_TZ).isoformat(timespec='seconds')
    conn.executemany("""INSERT INTO reminder_deliveries VALUES(?,?,?,?) ON CONFLICT(item_id,schedule_key)
        DO UPDATE SET slot=max(slot,excluded.slot),delivered=excluded.delivered""",
        [(item_id,key,slot,stamp) for _,item_id,key,slot,_,_ in notices])
    conn.execute("DELETE FROM reminder_deliveries WHERE delivered<?",((now-timedelta(days=60)).isoformat(timespec='seconds'),))
