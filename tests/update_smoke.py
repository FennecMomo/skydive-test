"""Local update integration. Accepts the private --fixture builds from Run-Update.ps1 only."""
import ctypes
from ctypes import wintypes
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import subprocess as sp
import sys
import tempfile
import threading
import time
import uuid
import zipfile

HIDDEN=sp.CREATE_NO_WINDOW
def until(condition,timeout=15):
    end=time.monotonic()+timeout
    while time.monotonic()<end:
        if condition():return
        time.sleep(.16)
    raise AssertionError("Update step timed out")

class Releases(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path=='/latest':
            self.server.queries+=1
            if not self.server.offer:
                self.send_error(404)
                return
            asset=self.server.offer
            content=json.dumps(dict(tag_name='v'+asset.name.split('-')[1][:-2],
                                    assets=[dict(name=asset.name,state='uploaded',size=asset.stat().st_size,
                                                 browser_download_url=api(self.server)+'/'+asset.name,
                                                 digest='sha256:'+hashlib.sha256(asset.read_bytes()).hexdigest())])).encode()
        elif self.path=='/latest/'+self.server.offer.name:
            self.server.downloads+=1
            content=self.server.offer.read_bytes()
        else:
            self.send_error(404);return
        self.send_response(200)
        self.send_header('Content-Length',str(len(content)))
        self.end_headers()
        self.wfile.write(content)
    def log_message(self,*args):pass
def api(server):return 'http://127.0.0.1:'+str(server.server_port)+'/latest'

def lock_for_read(filename):
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    k.CreateFileW.argtypes=(wintypes.LPCWSTR,wintypes.DWORD,wintypes.DWORD,ctypes.c_void_p,
                             wintypes.DWORD,wintypes.DWORD,wintypes.HANDLE)
    k.CreateFileW.restype=wintypes.HANDLE
    h=k.CreateFileW(str(filename),0x80000000,1,None,3,0,None)
    assert h not in (None,ctypes.c_void_p(-1).value)
    return lambda:k.CloseHandle(wintypes.HANDLE(h))

def test(work,artifacts,server):
    files=sorted(artifacts.glob('SkydiveService.Update-0.3.9?.0-win-x64.zip'))
    assert len(files)==3
    root=work/'软件 安装'
    with zipfile.ZipFile(files[0]) as f:f.extractall(root)
    service=root/'SkydiveService.exe'
    update=root/'SkydiveService.Update.exe'
    assert 'SKYDIVE_TEST_RELEASES'.encode('utf-16le') in update.read_bytes()
    assert b'SKYDIVE_DEV_INSTANCE' in service.read_bytes()
    status_file=root/'.updates/status.json'
    ident=uuid.uuid4().hex
    (work/'instance.txt').write_text(ident)
    db=Path(os.environ['LOCALAPPDATA'])/'SkydiveService'/('dev-'+hashlib.sha256(ident.encode()).hexdigest()[:12])
    assert not db.exists()
    env=dict(os.environ,SKYDIVE_DEV_INSTANCE=ident,SKYDIVE_TEST_RELEASES=api(server),CODEX_THREAD_ID=ident)
    def run(exe,*args,data=None,fail=False):
        p=sp.run([exe,*args],cwd=root,env=env,input=json.dumps(data).encode()+b'\n' if data is not None else b'',
                 creationflags=HIDDEN,capture_output=True,timeout=40)
        out=p.stdout.decode('utf-8').strip()
        assert (p.returncode!=0)==fail,(args,p.returncode,out,p.stderr)
        if not out:return None
        return json.loads(out) if out.startswith('{') else out
    def ctl(*args,**kw):return run(service,*args,**kw)
    def cmd(op,**kw):return run(update,'--manage',data=dict(command=op,**kw))['data']
    def state():return json.loads(status_file.read_text('utf-8'))
    def tick():return run(update,'--tick')['data']
    def disable():return cmd('save',source='github',policy='paused')
    def automatic():return cmd('save',source='github',policy='automatic')
    def admin_status():return ctl('--status')
    assert run(update,'--verify-folder')=='0.3.90.0'
    assert ctl('--version')=='0.3.90'
    run(update,'--init')
    assert cmd('check')['state']=='empty'
    server.offer=files[0]
    assert cmd('check')['state']=='current'
    server.offer=files[1]
    assert cmd('check')['state']=='available'
    assert disable()['policy']=='paused'
    count=server.queries
    tick()
    assert server.queries==count
    print('PASS: empty channel, current, newer and pause',flush=True)
    for variant in ('manifest','payload','extra'):
        bad=work/(variant+'.zip')
        with zipfile.ZipFile(files[0]) as src,zipfile.ZipFile(bad,'w') as dst:
            for f in src.namelist():
                d=src.read(f)
                if f=='release.json' and variant=='manifest':d+=b' '
                if f=='SkydivePanel.exe' and variant=='payload':d=d[:-1]+bytes([d[-1]^1])
                dst.writestr(f,d)
            if variant=='extra':dst.writestr('unknown.txt',b'unlisted')
        assert run(update,'--verify-package',bad,fail=True)['success']==False
    print('PASS: signature, corrupt payload and extra file rejected',flush=True)
    process=sp.Popen([service,'--background'],cwd=root,env=env,creationflags=HIDDEN)
    mcp=sp.Popen([service,'--mcp'],cwd=root,env=env,creationflags=HIDDEN,stdin=sp.PIPE,stdout=sp.PIPE)
    def ask():
        req={'jsonrpc':'2.0','id':1,'method':'tools/call','params':{'name':'skydive_status','arguments':{}}}
        mcp.stdin.write(json.dumps(req).encode()+b'\n');mcp.stdin.flush()
        reply=json.loads(mcp.stdout.readline())['result']
        assert not reply['isError'],reply
        return reply['structuredContent']
    try:
        until(lambda: db.is_dir() and (db/'service.lock').exists())
        time.sleep(.35)
        before=admin_status()
        assert before['pid']==process.pid==ask()['pid'] and before['version']=='0.3.90'
        ctl('--pause')
        job=ctl('--call','skydive_submit',data={'task':'test data, never run','requestId':'held'})
        assert job['queuePosition']==1 and admin_status()['paused']
        automatic()
        result=tick()
        assert result['pendingInstall'] and result['state']=='waitingForExit',result
        assert admin_status()['pid']==process.pid and admin_status()['waiting']==1
        ctl('--call','skydive_cancel',data={'taskId':job['taskId']})
        original=hashlib.sha256(service.read_bytes()).digest()
        unlock=lock_for_read(root/'SkydivePanel.exe')
        try:
            result=tick()
            assert result['state']=='rolledBack',result
        finally:unlock()
        assert hashlib.sha256(service.read_bytes()).digest()==original
        assert ask()['pid']==process.pid and not ask()['updating']
        print('PASS: queued work holds update; locked file rolls back, original MCP still connected',flush=True)
        automatic()
        result=tick()
        assert result['state']=='installed' and result['installedVersion']=='0.3.91.0',result
        after=ask()
        assert after['pid']==process.pid and after['version']=='0.3.91' and after['paused'],after
        assert ctl('--call','skydive_result',data={'taskId':job['taskId']})['status']=='cancelled'
        assert run(update,'--verify-package',files[1])=='0.3.91.0'
        print('PASS: live patch kept PID, paused queue, prior result and MCP connection',flush=True)
        server.offer=files[0]
        assert cmd('check')['state']=='current' and ctl('--version')=='0.3.91'
        server.offer=files[2]
        automatic()
        started=time.monotonic()
        result=tick()
        assert time.monotonic()-started<22,'resident inherited updater pipes'
        assert result['state']=='installed' and result['installedVersion']=='0.3.92.0',result
        latest=ask()
        assert latest['pid']!=process.pid and latest['version']=='0.3.92' and latest['paused'],latest
        assert ctl('--call','skydive_result',data={'taskId':job['taskId']})['status']=='cancelled'
        assert not latest['updating']
        print('PASS: rejected downgrade, replaced scheduler at idle, retained queue and reconnected MCP',flush=True)
    finally:
        mcp.stdin.close();mcp.wait(timeout=6)
        if db.exists():
            try:ctl('--exit')
            except AssertionError:pass
        process.wait(timeout=8)
        time.sleep(.8)
        if db.exists():
            for filename in ['service.lock','tasks.sqlite3']:(db/filename).unlink(missing_ok=True)
            db.rmdir()

if __name__=='__main__':
    with tempfile.TemporaryDirectory(prefix='SkyHotSwap-') as temp,ThreadingHTTPServer(('127.0.0.1',0),Releases) as server:
        server.offer=None;server.queries=server.downloads=0
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:test(Path(temp),Path(sys.argv[1]),server)
        finally:server.shutdown()
