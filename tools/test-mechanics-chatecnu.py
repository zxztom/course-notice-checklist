"""Run the RC2 code from the staged Windows ZIP with a fake school response."""
import io
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile


RUN = """
import io, json, os
from pathlib import Path
import chatecnu, provider

token='synthetic-token-for-rc2-tests'
assert not chatecnu.handle({'action':'status'})['hasKey']
assert chatecnu.handle({'action':'save','key':token})['hasKey']
assert token.encode() not in chatecnu.credential().read_bytes()
assert chatecnu.configuration().key()==token
assert chatecnu.configuration().base_url=='https://chat.ecnu.edu.cn/open/api/v1'

calls=[]
def fake_open(request, timeout):
    assert request.full_url=='https://chat.ecnu.edu.cn/open/api/v1/chat/completions'
    assert request.method=='POST' and timeout==35
    assert request.get_header('Authorization')=='Bearer '+token
    data=json.loads(request.data)
    assert data['model']=='ecnu-max'
    body=json.loads(data['messages'][1]['content'])
    calls.append(body)
    if body.get('currentItems')==[]:
        items=[{'title':'确认分组','evidenceIds':[1]}]
    else:
        items=[
            {'title':'完成 7-50','detail':'按要求完成已确认的习题。','kind':'action','evidenceIds':[1]},
            {'title':'多做 7-59','detail':'未经来源确认的题。','kind':'action','evidenceIds':[1]},
            {'title':'无关通知','detail':'测试跨通知引用。','kind':'action','evidenceIds':[7]},
        ]
    return io.BytesIO(json.dumps({'choices':[{'message':{'content':json.dumps({'items':items})}}]}).encode())

class Intercept:
    open=staticmethod(fake_open)

def fake_opener(proxy,redirect):
    assert proxy.proxies=={} and isinstance(redirect,provider.NoRedirect)
    assert redirect.redirect_request(None,None,None,None,None,None) is None
    return Intercept()

provider.build_opener=fake_opener
assert '连接通过' in chatecnu.handle({'action':'test'})['message']
assert calls==[provider.PROBE]
notice=dict(online=True, url='https://notice.chaoxing.com/pc/notice/myNotice',
            title='第17次作业', published='2026-12-17 08:00', teacher='史哲雨',
            body='题号：7-50、7-51\\n截止：2026年12月20日 19:00\\n测试私密附言',
            course='力学（荣誉课程）', audience='全班', proof='course', identity='test-notice-17')
preview=chatecnu.handle({'action':'preview','notice':notice})['preview']
assert preview=={'title':'力学第17次作业','questions':['7-50','7-51'],'due':'2026-12-20T19:00:00+08:00'}
for invalid in [{'notice':notice},{'notice':{**notice,'teacher':'模拟其他教师'},'consent':True},
                {'notice':{**notice,'online':False},'consent':True},
                {'notice':{**notice,'proof':'baseline'},'consent':True}]:
    try:
        chatecnu.handle({'action':'organize',**invalid})
    except (chatecnu.Skip, provider.ProviderError):
        pass
    else:
        raise AssertionError('Unverified or unapproved source accepted')
assert len(calls)==1
request={'action':'organize','consent':True,'notice':notice,
         'baseUrl':'https://example.invalid','model':'not-the-school-model'}
result=chatecnu.handle(request)['items']
assert len(result)==1 and calls[-1]=={'notices':[{'id':1,**preview}]} and len(calls)==2
assert chatecnu.handle(request)['items']==result and len(calls)==2
card=result[0]['id']
assert not result[0]['done']
chatecnu.handle({'action':'mark','id':card,'done':True})
assert chatecnu.handle({'action':'list'})['items'][0]['done']
chatecnu.handle({'action':'mark','id':card,'done':False})
assert chatecnu.handle({'action':'list'})['items']==result
assert '测试私密附言' not in chatecnu.store()[0].read_text(encoding='utf-8')
assert not chatecnu.handle({'action':'forget'})['hasKey'] and not chatecnu.credential().exists()
assert not (Path(os.environ['LOCALAPPDATA'])/'CampusClassChecklist'/'mechanics-homework.json').exists()
print('PASS | pinned school transport, synthetic probe, DPAPI token, consent, safe projection, checklist recovery')
"""


with tempfile.TemporaryDirectory(prefix='mechanics-rc2-') as folder, ZipFile(sys.argv[1]) as package:
    assert package.testzip() is None
    assert len(package.namelist())==49
    assert not any(Path(name).suffix in ('.dpapi','.sqlite3') or '/test-' in name for name in package.namelist())
    package.extractall(folder)
    app=Path(folder)/'课讯清单-力学联动'
    environment={**os.environ,'LOCALAPPDATA':str(Path(folder)/'local'),'PYTHONIOENCODING':'utf-8'}
    test_path=app/'rc2-check.py'
    test_path.write_text(RUN,encoding='utf-8')
    with subprocess.Popen([str(app/'runtime'/'python.exe'),'-B',str(test_path)],cwd=app,
                          env=environment,stdout=subprocess.PIPE,stderr=subprocess.PIPE) as proc:
        out,err=proc.communicate(timeout=12)
        if proc.returncode:
            raise SystemExit(err.decode('utf-8'))
        print(out.decode('utf-8').strip())
