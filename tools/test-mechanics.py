import hashlib
import json
import os
import subprocess
import sys
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from http.cookiejar import CookieJar
from pathlib import Path
from urllib.parse import urlsplit
from urllib.request import HTTPCookieProcessor, ProxyHandler, build_opener
from zipfile import ZipFile


def run(executable,*args,env,input):
    result=subprocess.run([str(executable),*map(str,args)],input=json.dumps(input,ensure_ascii=False).encode('utf-8'),
                          capture_output=True,check=True,env=env,timeout=12)
    assert result.stderr==b'',result.stderr
    return json.loads(result.stdout)


@contextmanager
def lecture(candidate, temp, env):
    with ZipFile(candidate) as reader:
        reader.extractall(temp)
    executable=next(temp.rglob('MechanicsClass.exe'))
    with subprocess.Popen([str(executable),'--no-open'],stdout=subprocess.PIPE,stderr=subprocess.PIPE,env=env,
                          cwd=executable.parent,creationflags=subprocess.CREATE_NO_WINDOW) as proc:
        try:
            with ThreadPoolExecutor(max_workers=1) as executor:
                observed=executor.submit(lambda: (proc.stdout.readline(),proc.stdout.readline()))
                try:
                    _,address=observed.result(timeout=15)
                except TimeoutError:
                    stop_reader(proc)
                    raise
            location=urlsplit(address.decode('utf-8').strip())
            assert location.scheme=='http' and location.hostname=='127.0.0.1'
            opener=build_opener(ProxyHandler({}),HTTPCookieProcessor(CookieJar()))
            with opener.open(location.geturl(),timeout=5) as response:
                assert response.status==200

            def homework():
                with opener.open(f'http://{location.netloc}/homework',timeout=5) as response:
                    return json.load(response)

            yield homework
        finally:
            if proc.poll() is None:
                stop_reader(proc)


def stop_reader(proc):
    # PyInstaller starts a second process that holds the lecture ZIP open.
    subprocess.run(['taskkill','/PID',str(proc.pid),'/T','/F'],capture_output=True,timeout=10)
    proc.wait(timeout=5)


with tempfile.TemporaryDirectory(prefix='mechanics-test-') as temporary, ZipFile(sys.argv[1]) as zip_file:
    assert zip_file.testzip() is None
    names=zip_file.namelist()
    assert all('/runtime/' in name or name.split('/')[-1] in {
        '课讯清单-力学联动.exe','archive.py','chatecnu.py','provider.py','course.json','detail.js','使用说明.txt',
        'Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','LICENSE.txt','NOTICE.txt',
    } for name in names)
    zip_file.extractall(temporary)
    temp=Path(temporary)
    app=temp/'课讯清单-力学联动'
    portable=temp/'different-portable-profile'
    local=temp/'win-local'
    bridge=local/'CampusClassChecklist'/'mechanics-homework.json'
    env={**os.environ,'LOCALAPPDATA':str(local),'CAMPUS_MECHANICS_DATA':str(portable)}
    cli=app/'archive.py'
    executable=app/'runtime'/'python.exe'
    observed=dict(course='',teacher='史哲雨',title='第16次作业（12.07）',proof='baseline',
                  url='https://notice.chaoxing.com/pc/notice/myNotice',online=True,identity='notice-16',
                  published='2026-12-06 17:04',body='题号：7－1、7—14、7-15、7-57\n以下是非结构化测试内容，不写入档案。')

    def collect(**kw):
        return run(executable,'-B',cli,env=env,input={**observed,**kw})

    def data():
        return json.loads(bridge.read_bytes().decode('utf-8'))

    assert collect(online=False)['status']=='waiting' and not bridge.exists()
    assert collect(body='')['status']=='waiting' and not bridge.exists()
    assert collect(teacher='无关教师')['status']=='waiting' and not bridge.exists()
    assert collect()['status']=='ok'
    original=data()
    assert original['schemaVersion']==1 and original['checkedAt'].endswith('+08:00')
    assert original['questions']==['7-1','7-14','7-15','7-57'] and len(original['history'])==16
    assert not (portable/'mechanics-homework.json').exists()
    assert collect(identity='notice-16-copy')['status']=='ok' and len(data()['history'])==16
    assert collect(proof='baseline',body='题号：7-1、7-2')['status']=='waiting'
    before=bridge.read_bytes()
    assert collect(title='第17次作业',proof='baseline',body='题号：7-40')['status']=='waiting' and bridge.read_bytes()==before

    fixture=Path(__file__).with_name('test-mechanics-detail.mjs')
    new=json.loads(subprocess.check_output(['node',str(fixture),str(app)],timeout=15))
    t0=time.perf_counter()
    assert collect(**new)['status']=='ok'
    update_ms=round((time.perf_counter()-t0)*1000)
    latest=data()
    assert latest['title']=='力学第17次作业' and latest['due']=='2026-12-20T19:00:00+08:00'
    assert latest['history'][0]['title']=='力学第16次作业'
    correction={**new,'title':'第16次作业更正','body':'将 7-57 改为 7-58。',
                'identity':'notice-16-fix','published':'2026-12-18 12:00'}
    assert collect(**correction)['status']=='ok'
    assert collect()['status']=='ok'
    revised=data()
    assert revised['title']==latest['title'] and revised['history'][0]['questions'][-1]=='7-58'
    assert revised['history'][0]['note']=='题目或提交安排已更正。'
    before=bridge.read_bytes()
    for bad in ({**new,'online':False}, {**new,'teacher':'无关教师'}, {**new,'course':'理论力学'},
                {**new,'audience':'个别学生'}, {**new,'body':'分数：98；手机号：模拟手机号；微信：模拟微信'},
                {**new,'body':'作业：请于 12-18 交到办公室。'},
                {**new,'title':'作业更正','body':'将 99-99 改为 99-100。','identity':'unmatched'}):
        assert collect(**bad)['status']=='waiting' and bridge.read_bytes()==before

    assert set(revised)<=set(('schemaVersion','checkedAt','title','questions','due','note','history'))
    assert all(set(item)<=set(('title','questions','due','note')) for item in revised['history'])
    public=bridge.read_text(encoding='utf-8')
    assert all(s not in public for s in ['史哲雨','通知','收件人','分数','微信','模拟手机号','notice-17','以下是非结构化'])
    state=(local/'CampusClassChecklistMechanics'/'archive-state.json').read_text(encoding='utf-8')
    assert 'notice-17' not in state and '以下是非结构化' not in state and '史哲雨' not in state
    assert not (portable/'archive-state.json').exists()
    assert not list(bridge.parent.glob('.mechanics-*.tmp'))
    checked=hashlib.sha256(bridge.read_bytes()).hexdigest()
    print('PASS | DOM fixture rejects title-only, unrelated, and private details without reading their bodies')
    print(f'PASS | Windows embedded Python, 17 verified baseline assignments, new snapshot in {update_ms} ms from validated fixture')
    print('PASS | stable correction, duplicate/replay protection, bad source and offline preserve exact bytes, fixed bridge path')
    print('PASS | restricted archive schema and content, clean ZIP allowlist; offline SHA-256: '+checked)

    if len(sys.argv)>2:
        bridge.unlink()
        with lecture(sys.argv[2],temp/'class-lecture',env) as read_homework:
            assert read_homework()['source']=='release'
            assert collect(**new)['status']=='ok'
            found=read_homework()
            assert found['source']=='checklist' and found['bridgeState']=='ready'
            assert found['questions']==['7-50','7-51'] and found['checkedAt']==data()['checkedAt']
            assert found['history'][0]['questions'][-1]=='7-58'
            assert collect(**{**new,'online':False})['status']=='waiting'
            assert read_homework()==found
        print('PASS | packaged MechanicsClass.exe reads bridge, corrected history and unchanged offline copy through loopback')
