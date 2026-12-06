"""Project a verified course notice into the local mechanics homework bridge."""
import hashlib
import json
import os
import re
import sys
import tempfile
import time
import unicodedata
from datetime import datetime, timedelta, timezone
from pathlib import Path


BEIJING = timezone(timedelta(hours=8))
ID = r"(?:[1-9]\d?)-(?:[1-9]\d{0,2})"
QUESTION = re.compile(rf"(?<![\d-])({ID})(?![\d-])")
DATE = re.compile(r"(?<!\d)(20\d{2})[-年/.](\d{1,2})[-月/.](\d{1,2})日?(?:[ T\s]+(\d{1,2}):(\d{2}))?(?!\d)")
HOMEWORK = re.compile(r"(?:课后作业|力学作业|作业|习题)")
GROUP = re.compile(r"第\s*(0|[1-9]\d{0,2})\s*(次|章)\s*(?:力学)?(?:作业|习题)")
CORRECTION = re.compile(r"(?:更正|订正|修正|更改|变更|改为|替换|延期|延至)")
COMPLETE = re.compile(r"^\s*(?:更正后(?:的)?|更新后(?:的)?|最终|现(?:在)?)\s*(?:题号|习题|作业题目)\s*[:：]\s*(.+)$",re.M)
SWAP = re.compile(rf"(?<![\d-])({ID})(?:\s*题)?\s*(?:改为|更正为|替换为|换成)\s*({ID})(?![\d-])")
QUESTIONS_LINE = re.compile(r"^\s*(?:力学作业题目|作业题目|作业题号|作业|习题|练习题|题号|布置题目|完成下列习题)\s*[:：]\s*(.+)$",re.M)
QUESTION_LIST = re.compile(
    rf"\s*(?:第\s*\d{{1,2}}\s*章\s*[:：]?\s*)?{ID}(?:\s*[、,，;；\s]+{ID})*\s*[。.]?\s*"
)
DUE_LINE = re.compile(r"(?:提交截止(?:时间)?|截止(?:时间|日期)?|交作业时间|最迟(?:到|于)?|提交延至|延期至)\s*[:：]?\s*(.*)")
VERIFY_URL = re.compile(r"https://(?:notice\.chaoxing\.com/pc/notice/[\w/-]+|mooc1(?:-2)?\.chaoxing\.com/(?:mooc-ans/)?(?:mycourse|notice)/[\w/-]+)\Z",re.I)
SHARED = {"全班", "本班", "全体学生", "本班全体学生", "本课程全体学生", "课程全体学生", "本课程全部班级", "全部班级"}
SAFE_NOTE = "题目或提交安排已更正。"
MAX_QUESTIONS = 150
MAX_HISTORY = 150


class Skip(ValueError):
    """The visible evidence is insufficient for publication."""


def normalized(value):
    value = unicodedata.normalize('NFKC', value)
    return re.sub(r'[‐‑‒–—―−]', '-', value).strip()


def fingerprint(value):
    return hashlib.sha256(json.dumps(value, ensure_ascii=False, sort_keys=True).encode('utf-8')).hexdigest()


def stamp(text):
    hit=DATE.search(normalized(text))
    if not hit:
        return None
    year,month,day,hour,minute=hit.groups()
    try:
        dt=datetime(int(year),int(month),int(day),int(hour or 0),int(minute or 0),tzinfo=BEIJING)
        return dt.isoformat(timespec='seconds') if hour is not None else dt.date().isoformat()
    except ValueError:
        return None


def published_at(raw):
    value=stamp(raw)
    if not value:
        raise Skip('官方详情里没有可确认的发布日期，原档案已保留。')
    return value if 'T' in value else value+'T00:00:00+08:00'


def exact_questions(raw):
    return list(dict.fromkeys(hit[1] for hit in QUESTION.finditer(normalized(raw))))


def question_lists(lines):
    return exact_questions('\n'.join(line for line in lines if QUESTION_LIST.fullmatch(line)))


def extract(scope, notice):
    def field(name, limit):
        value=notice.get(name,'')
        if not isinstance(value,str) or len(value)>limit:
            raise Skip('页面字段超出可识别范围。')
        return normalized(value)

    course,teacher=field('course',120),field('teacher',100)
    if (course and course!=scope['course']) or teacher!=scope['teacher'] or not VERIFY_URL.fullmatch(field('url',800)):
        raise Skip('课程或发布者与已设置的力学课程不符。')
    title,body=field('title',250),field('body',9000)
    if not HOMEWORK.search(title) or not body:
        raise Skip('请打开已核验的力学作业通知正文。')
    posted=published_at(field('published',150))
    deduced_due={value for hit in DUE_LINE.finditer(body) if (value:=stamp(hit[1]))}
    due=deduced_due.pop() if len(deduced_due)==1 else None
    assignment=GROUP.search(title)
    key=(assignment[2]+assignment[1]) if assignment else ''
    correction=bool(CORRECTION.search(title))
    complete=COMPLETE.findall(body)
    swaps=SWAP.findall(body) if correction else []
    lines=QUESTIONS_LINE.findall(body)
    if correction and complete:
        questions=question_lists(complete)
    elif correction and swaps:
        questions=[]
    else:
        # In ordinary homework, numbers on labelled assignment lines take
        # precedence. Without a label, accept only an explicit question list.
        questions=question_lists(lines or body.splitlines())
    if not questions and not swaps and not (correction and due):
        raise Skip('正文没有可确定的“章-题”编号，原档案已保留。')
    proof=field('proof',20)
    if proof=='baseline':
        match=next((item for item in scope['verified'] if item['title']==title),None)
        if (not match or correction or swaps or set(match['questions'])!=set(questions) or
                match.get('published',posted)!=posted):
            raise Skip('这条详情与已核验的班级作业不一致，请从官方力学课程的通知页打开。')
    elif proof!='course' or course!=scope['course'] or field('audience',80) not in SHARED:
        raise Skip('详情里未确认课程和班级通知范围，原档案已保留。')
    if len(questions)>MAX_QUESTIONS or len(swaps)>40:
        raise Skip('题目列表超出可识别范围。')
    native=field('identity',150)
    source=fingerprint(native) if native and re.fullmatch(r'[A-Za-z0-9_:-]+',native) else fingerprint([title,posted])
    return dict(source=source, posted=posted, batch=key, questions=questions,
                due=due, correction=correction, swaps=swaps)


def clean_entry(entry):
    title=entry.get('title')
    if not isinstance(title,str) or not re.fullmatch(r'力学(?:第(?:0|[1-9]\d{0,2})(?:次|章))?作业',title):
        raise ValueError('Invalid local archive title.')
    questions=entry.get('questions')
    if not isinstance(questions,list) or len(questions)>MAX_QUESTIONS or (not questions and title!='力学第0次作业') or any(
        not isinstance(value,str) or not re.fullmatch(ID,value) for value in questions):
        raise ValueError('Invalid local archive questions.')
    result={'title':title,'questions':list(dict.fromkeys(questions))}
    if entry.get('due'):
        if stamp(entry['due'])!=entry['due']:
            raise ValueError('Invalid local archive deadline.')
        result['due']=entry['due']
    if entry.get('note')==SAFE_NOTE:
        result['note']=SAFE_NOTE
    return result


def apply(records,event):
    signature=fingerprint(event)
    by_source=[r for r in records if event['source'] in r['sources']]
    by_batch=[r for r in records if event['batch'] and r['batch']==event['batch']]
    duplicates=[r for r in records if event['questions'] and set(r['entry']['questions'])==set(event['questions'])
                and (not r['entry'].get('due') or not event['due'] or r['entry']['due']==event['due'])
                and (not event['batch'] or r['batch'] in ('',event['batch']))]
    if event['correction'] and not (by_source or by_batch) and event['swaps']:
        changed={old for old,_ in event['swaps']}
        by_batch=[r for r in records if changed.issubset(r['entry']['questions'])]
    exact=by_source or by_batch or duplicates
    if len(exact)>1:
        raise Skip('这条通知可能对应多份作业，原档案已保留。')
    current=exact[0] if exact else None
    if event['correction'] and current is None:
        raise Skip('未找到可明确对应的原作业，请先查看原通知。')
    if current is not None:
        if signature in current['seen'] or event['posted']<current['revision_at']:
            return '已核对。历史和顺序保持原样。'
        if not event['correction'] and not by_source and by_batch and not duplicates:
            raise Skip('同一作业编号有不同内容，请核对是否为更正通知。')

    previous=current['entry'] if current else {}
    questions=event['questions'] or previous.get('questions',[])
    if event['swaps'] and not event['questions']:
        substitutions=dict(event['swaps'])
        if not set(substitutions).issubset(questions):
            raise Skip('更正中的原题号与已有作业不符。')
        questions=list(dict.fromkeys(substitutions.get(q,q) for q in questions))
    title=previous.get('title') or ('力学第'+event['batch'][1:]+event['batch'][0]+'作业' if event['batch'] else '力学作业')
    entry={'title':title,'questions':questions,'due':event['due'] or previous.get('due')}
    if event['correction'] or previous.get('note')==SAFE_NOTE:
        entry['note']=SAFE_NOTE
    entry=clean_entry(entry)
    if current is None:
        records.append(dict(batch=event['batch'],order_at=event['posted'],revision_at=event['posted'],
                            entry=entry,sources=[event['source']],seen=[signature]))
        return '已导出新的班级共同作业。'
    current['sources']=list(dict.fromkeys([*current['sources'],event['source']]))[-64:]
    current['seen']=[*current['seen'],signature][-128:]
    current['revision_at']=event['posted']
    if not current['order_at'] and not event['correction']:
        current['order_at']=event['posted']
    current['entry']=entry
    return '已在原位置更新作业。' if entry!=previous else '已核对同一份作业。'


def atomic_json(path,value):
    path.parent.mkdir(parents=True,exist_ok=True)
    fd,temp_name=tempfile.mkstemp(dir=path.parent,prefix='.mechanics-',suffix='.tmp')
    temp=Path(temp_name)
    try:
        with os.fdopen(fd,'wb') as stream:
            stream.write((json.dumps(value,ensure_ascii=False,indent=2)+'\n').encode('utf-8'))
            stream.flush()
            os.fsync(stream.fileno())
        for attempt in range(5):
            try:
                os.replace(temp,path)
                break
            except PermissionError:
                if attempt==4:
                    raise
                time.sleep(.04)
    finally:
        temp.unlink(missing_ok=True)


def verified_history(scope):
    """Use the maintainer-audited public history only after a live UI match."""
    for item in scope['verified']:
        assignment=GROUP.search(item['title'])
        if not assignment or assignment[2]!='次':
            raise ValueError('Missing verified assignment number.')
        when=item.get('published','')
        yield dict(batch='次'+assignment[1],order_at=when,revision_at=when,sources=[],seen=[],
                   entry=clean_entry({'title':'力学第'+assignment[1]+'次作业','questions':item['questions']}))


def display_order(records):
    # The verified course numbers its assignments in order. Publish those
    # in sequence, and place any unnumbered item using confirmed timestamps.
    numbered=sorted((r for r in records if r['batch'].startswith('次')),
                    key=lambda r:int(r['batch'][1:]),reverse=True)
    other=sorted((r for r in records if not r['batch'].startswith('次')),
                 key=lambda r:r['order_at'])
    for row in other:
        position=next((i for i,item in enumerate(numbered) if item['order_at'] and item['order_at']<row['order_at']),len(numbered))
        numbered.insert(position,row)
    return numbered


def paths():
    local=Path(os.environ['LOCALAPPDATA'])
    return local/'CampusClassChecklistMechanics', local/'CampusClassChecklist'/'mechanics-homework.json'


def load_scope():
    scope=json.loads(Path(__file__).with_name('course.json').read_text(encoding='utf-8-sig'))
    for key in ('course','teacher'):
        scope[key]=normalized(scope[key])
    for notice in scope['verified']:
        notice['title']=normalized(notice['title'])
    return scope


def main():
    private,bridge=paths()
    document=json.loads(sys.stdin.buffer.read(65537).decode('utf-8'))
    if not isinstance(document,dict) or document.get('online') is not True:
        raise Skip('当前离线。已保留上次的作业档案。')
    scope=load_scope()
    event=extract(scope,document)
    sidecar=private/'archive-state.json'
    scope_id=fingerprint([scope['course'],scope['teacher']])
    data=json.loads(sidecar.read_text(encoding='utf-8')) if sidecar.is_file() else {'scope':scope_id,'records':list(verified_history(scope))}
    if data['scope']!=scope_id:
        raise Skip('原档案属于已确认的另一组课程和老师，未更改共享文件。')
    result=apply(data['records'],event)
    views=display_order(data['records'])
    newest,*history=[clean_entry(r['entry']) for r in views]
    checked=datetime.now(BEIJING).isoformat(timespec='seconds')
    public={'schemaVersion':1,'checkedAt':checked,**newest,'history':history[:MAX_HISTORY]}
    atomic_json(sidecar,data)
    atomic_json(bridge,public)
    return {'status':'ok','message':result,'count':len(views),'checkedAt':checked}


if __name__=='__main__':
    try:
        result=main()
    except Skip as exc:
        result={'status':'waiting','message':str(exc)}
    except (OSError,ValueError,KeyError,TypeError):
        result={'status':'error','message':'本次无法写入或读取档案。上次可用的共享文件已保留。'}
    sys.stdout.buffer.write(json.dumps(result,ensure_ascii=False).encode('utf-8'))
