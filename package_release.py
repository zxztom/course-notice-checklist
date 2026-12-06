"""Assemble the Windows preview ZIP from an explicit, shareable allowlist."""
import argparse
import hashlib
import shutil
import tempfile
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


ROOT=Path(__file__).resolve().parent
RUNTIME_SHA='90905e64a840557d8c1bc4f5b74db3d7ee85e3ffb217611cac1c7813acea4159'
FILES=('课讯清单.exe','使用说明.txt','inbox.pyw','provider.py','ai_checklist.py','checklist.py','reminders.py','feed_query.py',
       'web/index.html','web/app.css','web/app.js','web/icon.ico','web/icon.png','capture/WeChatCapture.exe','toasts/ToastSource.exe',
       'study/StudyInbox.exe','study/Microsoft.Web.WebView2.Core.dll','study/Microsoft.Web.WebView2.WinForms.dll',
       'study/WebView2Loader.dll','study/LICENSE.txt','study/NOTICE.txt')


def package(output):
    runtime=ROOT/'work'/'python-embed.zip'
    with runtime.open('rb') as stream:
        if hashlib.file_digest(stream,'sha256').hexdigest()!=RUNTIME_SHA:
            raise ValueError('Python runtime checksum does not match the python.org release.')
    with tempfile.TemporaryDirectory(dir=ROOT/'work',prefix='release-') as temporary:
        stage=Path(temporary)/'课讯清单'
        for name in FILES:
            target=stage/name
            target.parent.mkdir(parents=True,exist_ok=True)
            shutil.copy2(ROOT/'src'/name,target)
        runtime_dir=stage/'runtime'
        with ZipFile(runtime) as archive:
            if any('/' in name or '\\' in name or name in ('.','..') for name in archive.namelist()):
                raise ValueError('Unexpected file paths in the verified runtime.')
            archive.extractall(runtime_dir)
        (runtime_dir/'python314._pth').write_text('python314.zip\n.\n..\n',encoding='ascii')
        output.parent.mkdir(parents=True,exist_ok=True)
        with ZipFile(output,'w',ZIP_DEFLATED,compresslevel=5) as archive:
            for f in sorted(stage.rglob('*')):
                if f.is_file():
                    archive.write(f,f.relative_to(stage.parent).as_posix())
    with ZipFile(output) as archive:
        if archive.testzip() is not None:
            raise ValueError('Release ZIP integrity check failed.')
        return len(archive.namelist())


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('output',type=Path)
    args=parser.parse_args()
    count=package(args.output.resolve())
    print(f'Packaged {count} files.')
