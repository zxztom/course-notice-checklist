"""Package only the mechanics companion and verified portable runtime."""
import argparse
import hashlib
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

ROOT=Path(__file__).resolve().parents[1]
FOLDER='课讯清单-力学联动'
RUNTIME_SHA='90905e64a840557d8c1bc4f5b74db3d7ee85e3ffb217611cac1c7813acea4159'
APP=('课讯清单-力学联动.exe','archive.py','chatecnu.py','detail.js','course.json','使用说明.txt')
WEBVIEW=('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll','LICENSE.txt','NOTICE.txt')


def package(output,runtime):
    with runtime.open('rb') as stream:
        if hashlib.file_digest(stream,'sha256').hexdigest()!=RUNTIME_SHA:
            raise ValueError('Python.org runtime checksum mismatch.')
    output.parent.mkdir(parents=True,exist_ok=True)
    with ZipFile(output,'w',ZIP_DEFLATED,compresslevel=5) as result:
        for directory,files in [('mechanics',APP),('study',WEBVIEW)]:
            for name in files:
                result.write(ROOT/'src'/directory/name,f'{FOLDER}/{name}')
        result.write(ROOT/'src'/'provider.py',f'{FOLDER}/provider.py')
        with ZipFile(runtime) as original:
            for name in original.namelist():
                if not name or '/' in name or '\\' in name or name in ('.','..'):
                    raise ValueError('Unexpected path in the verified runtime.')
                if name!='python314._pth':
                    result.writestr(f'{FOLDER}/runtime/{name}',original.read(name))
        result.writestr(f'{FOLDER}/runtime/python314._pth',b'python314.zip\n.\n..\n')
    with ZipFile(output) as result:
        assert result.testzip() is None
        return len(result.namelist())


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('output',type=Path)
    parser.add_argument('--runtime',type=Path,required=True)
    args=parser.parse_args()
    print(f'Packaged {package(args.output,args.runtime)} allowlisted files.')
