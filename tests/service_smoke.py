"""Isolated test for the Windows debug build. Does not control the real desktop."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
CMD = ROOT / 'service/target/debug/skydive-service.exe'
HIDDEN = sp.CREATE_NO_WINDOW
clients = []

class Client:
    def __init__(self, key):
        env = dict(ENV)
        env.pop('CODEX_THREAD_ID', None)
        if key:
            env['CODEX_THREAD_ID'] = key
        self.p = sp.Popen([EXE, '--mcp'], env=env, cwd=BASE, stdin=sp.PIPE, stdout=sp.PIPE,
                          encoding='utf-8', creationflags=HIDDEN)
        clients.append(self)
        self.i = 0
        assert self.rpc("initialize", {"protocolVersion":"2025-11-25"})["protocolVersion"]=="2025-11-25"
        assert len(self.rpc('tools/list', {})['tools'])==7

    def rpc(self, method, params):
        self.i+=1
        self.p.stdin.write(json.dumps(dict(jsonrpc="2.0",id=self.i,method=method,params=params))+'\n')
        self.p.stdin.flush()
        r=json.loads(self.p.stdout.readline())
        assert r['id']==self.i
        return r['result']

    def call(self, name, fail=False, **kw):
        r=self.rpc('tools/call', {'name':'skydive_'+name, 'arguments':kw})
        assert r['isError']==fail, (name, r)
        if fail: return r['content'][0]['text']
        return r['structuredContent']

    def close(self):
        if self.p.poll() is None:
            self.p.stdin.close()
            self.p.wait(timeout=4)

def control(cmd):
    return json.loads(sp.check_output([EXE,'--'+cmd],env=ENV,cwd=BASE,creationflags=HIDDEN,timeout=8))

def test():
    cold=sp.run([EXE,'--call','skydive_status'],input=b'{}\n',env=ENV,cwd=BASE,creationflags=HIDDEN,
                capture_output=True,timeout=8,check=True)
    started=json.loads(cold.stdout)
    assert started['service']=='online' and not cold.stderr
    a,b,c=[Client(x) for x in ('agent-A','agent-B','agent-C')]
    pid=a.call('status')['pid']
    assert pid==started['pid']
    print('PASS: cold-start command returned both pipes while daemon stayed online')
    assert control('pause')['paused']
    assert b.call('status')['pid']==c.call('status')['pid']==pid
    keys=[]
    for i,client in enumerate([a,b,c]):
        j=client.call('submit',task=['计数器','failed 中文','检查 𝟚'][i],requestId='first',project="测试"+str(i))
        assert j['queuePosition']==i+1
        keys.append(j['taskId'])
    assert len(set(keys))==3
    assert a.call('submit',task='计数器',requestId='first',project="测试0")['duplicate']
    a.call('submit',task='changed',requestId='first',fail=True)
    for op in ('result','task_status','cancel','wait'):
        b.call(op,taskId=keys[0],fail=True)
    assert b.call('list')['total']==1
    assert a.call('wait',taskId=keys[0],timeoutSeconds=1)['waitTimedOut']
    a.close()
    assert control('resume')['paused']==False
    assert c.call('wait',taskId=keys[2],timeoutSeconds=9)['result']['report']=='检查 𝟚'
    a=Client('agent-A')
    record=a.call('result',taskId=keys[0])
    assert record['result']['report']=='计数器'
    assert record['progress'] is None
    assert record['taskId']==keys[0] and record['result']['skydiveTaskId']==17
    assert all(k not in record['result'] for k in ('session','sessionPid','helperPid','expires','taskId'))
    assert a.call('status')['session']=='authorized'
    print('PASS: completed report has no stale progress, authorization or ambiguous task ID')
    assert b.call('result',taskId=keys[1])['stage']=='failed'
    assert (BASE/'order.txt').read_text().splitlines()==keys
    print('PASS: 3 clients, FIFO, isolation, exact results, timeout, reconnect, deduplication')
    assert a.call('status')['sendMode']=='Ask'
    waiting=a.call('submit',task='wait-for-permission',requestId='gate')['taskId']
    for _ in range(60):
        v=a.call('task_status',taskId=waiting)
        if v['stage']=='asking': break
        time.sleep(.05)
    assert v['status']=='waiting' and v['stage']=='asking' and not v['progress']['sendAttempted']
    a.call('cancel',taskId=waiting)
    assert a.call('wait',taskId=waiting,timeoutSeconds=3)['status']=='cancelled'
    visible=a.call('submit',task='leave-visible',requestId='visible')['taskId']
    assert a.call('wait',taskId=visible,timeoutSeconds=4)['result']['cleanup']=='idle_visible'
    state=a.call('status')
    assert state['skydive']=='ready' and not state['paused']
    print('PASS: waiting before permission, cancel before submission, idle composer does not block next job')
    h=a.call('submit',task='hold',requestId='hold')['taskId']
    k=c.call('submit',task='waiting',requestId='cancel')['taskId']
    assert c.call('cancel',taskId=k)['status']=='cancelled'
    a.call('cancel',taskId=h)
    assert a.call('wait',taskId=h,timeoutSeconds=4)['status']=='cancelled'
    token=Client(None)
    token.call('list',fail=True)
    sk=token.call('status',newSession=True)['sessionKey']
    j=token.call('submit',task='isolated',requestId='isolated',sessionKey=sk)
    assert Client(None).call('wait',taskId=j['taskId'],sessionKey=sk,timeoutSeconds=5)['stage']=='passed'
    print('PASS: active and queued cancellation, session keys')
    j=a.call('submit',task='lost',requestId='disconnect')
    q=b.call('submit',task='after restart',requestId='q')
    assert a.call('wait',taskId=j['taskId'],timeoutSeconds=5)['stage']=='interrupted'
    state=control('status')
    assert state['paused'] and state['session']=='closed' and state['remainingSeconds']==0
    assert state['skydive']=='unavailable'
    assert '意外断开' in state['authorizationMessage'] and state['authorizationMessageAt']>=j['createdAt']
    control('exit')
    time.sleep(.8)
    assert b.call('status')['paused']
    assert b.call('task_status',taskId=q['taskId'])['startedAt'] is None
    assert a.call('result',taskId=keys[0])['result']==record['result']
    control('resume')
    assert b.call('wait',taskId=q['taskId'],timeoutSeconds=6)['stage']=='passed'
    assert (BASE/'order.txt').read_text().splitlines().count(j['taskId'])==1
    assert b'after restart' not in (DB/'tasks.sqlite3').read_bytes()
    print('PASS: worker loss, pause, persisted queue + receipts, no automatic replay')

if __name__=='__main__':
    key=uuid.uuid4().hex
    ENV=dict(os.environ,SKYDIVE_DEV_INSTANCE=key)
    DB=Path(os.environ['LOCALAPPDATA'])/'SkydiveService'/('dev-'+hashlib.sha256(key.encode()).hexdigest()[:12])
    assert not DB.exists()
    with tempfile.TemporaryDirectory(prefix="SkydiveQueue-") as td:
        BASE=Path(td)
        EXE=BASE/'SkydiveService.exe'
        shutil.copyfile(CMD,EXE)
        compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        sp.check_call([compiler,'/nologo','/codepage:65001','/r:System.Web.Extensions.dll',
                       '/out:'+str(BASE/'SkydiveTest.exe'),ROOT/'tests/QueueFixture.cs'],creationflags=HIDDEN)
        try:
            test()
        finally:
            for client in clients: client.close()
            if DB.exists():
                control('exit')
                time.sleep(1.5)
                (DB/'tasks.sqlite3').unlink(missing_ok=True)
                (DB/'service.lock').unlink(missing_ok=True)
                DB.rmdir()
