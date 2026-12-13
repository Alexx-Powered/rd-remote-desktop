"""No network. Local, disposable policy + object DB, using the deployed sources."""
from pathlib import Path
import base64,contextlib,json,sqlite3,sys,tempfile,secrets,concurrent.futures,types,unittest.mock as mock
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'Server'))
import access as a
A,B,U='rdusera','rduserb','rdseat01'
def pwd_entry(n):
    return types.SimpleNamespace(pw_uid={A:1002,B:1003,U:1011,'rdv2gate':976}[n])
def reject(f,*args,**kw):
    try:f(*args,**kw)
    except PermissionError:return
    except ValueError as e:
        if str(e)=='DENIED':return
        raise
    raise AssertionError('expected rejection')
def run(tmp):
    import shared as sh
    sh.DIR=tmp
    a.DB=tmp/'policy.sqlite'
    a.init()
    with a.policy(True) as db:db.execute('INSERT INTO users(user,uid) VALUES (?,?)',(U,pwd_entry(U).pw_uid))
    def cmd(op,u=U,**kw):return a.manage(dict(op=op,user=u,**kw))
    reject(cmd,'invite')
    reject(cmd,'enable','root')
    cmd('enable')
    reject(cmd,'capabilities',publish=1,delegate=0)
    cmd('enable',label='user1')
    info=next(x for x in cmd('status')['users'] if x['user']==U)
    assert not any(info[k] for k in ['publish','delegate','legacy'])
    def enrollment(u=U):
        invite=cmd('invite',u)
        return dict(digest=secrets.token_hex(32),code=invite['code'],device='local')
    x=enrollment()
    y=enrollment()
    reject(a.enroll,x)
    cmd('cancel')
    reject(a.enroll,y)
    x=enrollment()
    with mock.patch.object(a,'clock',return_value=a.clock()+601):reject(a.enroll,x)
    cmd('cancel')
    x=enrollment()
    def enroll(q):
        try:return a.enroll(q)
        except PermissionError:return None
    with concurrent.futures.ThreadPoolExecutor(2) as ex:
        winners=[r for r in ex.map(enroll,[x,x]) if r]
    assert len(winners)==1
    s=a.login(U,x['digest'])
    assert a.valid(s) and not a.admin_proof(None)
    reject(a.login,A,x['digest'])
    with mock.patch.object(a,'clock',return_value=winners[0]['expires']):
        assert not a.valid(s)
        reject(a.login,U,x['digest'])
    for n in range(4):a.enroll(enrollment())
    assert cmd('invite')['error']=='device_limit'
    cmd('remove_device',id=s[-1])
    assert not a.valid(s)
    for dev in next(r for r in cmd('status')['users'] if r['user']==U)['devices']:cmd('remove_device',id=dev['id'])
    print('PASS identity, least privilege, single-use race, invitation rotation/cancel/expiry, device limit/expiry/removal')
    with contextlib.closing(sqlite3.connect(tmp/'test.sqlite')) as db:
        db.row_factory=sqlite3.Row
        sh.schema(db)
        def query(who,op,**fields):
            with db:return sh.query(db,who,dict(op=op,**fields),who=='rdadmin')
        def publish(who):
            return query(who,'publish',name='example.md',kind='file',files={'example.md':'YWJj'},request=secrets.token_hex(16))['id']
        def edit(who):return query(who,'commit',id=oid,base=1,files={'example.md':'YWJk'},request=secrets.token_hex(16))
        def grant(role):return query('rdadmin','admin_grant',id=oid,member=U,role=role)
        reject(publish,U)
        oid=publish(A)
        assert not query(U,'list')['objects']
        reject(query,U,'get',id=oid)
        reject(query,U,'admin_grant',id=oid,member=B,role='read')
        grant('read')
        assert query(U,'get',id=oid)['files']['example.md']=='YWJj'
        reject(edit,U)
        grant('edit')
        assert edit(U)['ver']==2
        reject(query,U,'grant',id=oid,member=B,role='edit')
        grant('none')
        reject(query,U,'get',id=oid)
        cmd('capabilities',publish=True,delegate=False)
        own=publish(U)
        reject(query,U,'grant',id=own,member=B,role='read')
        cmd('capabilities',publish=True,delegate=True)
        query(U,'grant',id=own,member=B,role='read')
        assert query(B,'get',id=own)['role']=='read'
        grant('read')
        t=enrollment();a.enroll(t)
        fresh=a.login(U,t['digest'])
        old=enrollment()
        cmd('disable')
        assert not a.valid(fresh)
        reject(query,U,'list')
        cmd('enable',label='replacement')
        assert a.members()[U]['label']=='user1'
        reject(query,U,'get',id=oid)
        reject(a.enroll,old)
        reject(a.login,U,t['digest'])
        reject(publish,U)
        grant('read')
        assert query(U,'get',id=oid)['role']=='read'
        print('PASS object ACL none/read/edit/remove, publish/delegate separation, disabled session and stale grants after re-enable')
    old=a.login(A,None,True)
    reject(cmd,'retire_legacy',A)
    q=enrollment(A);a.enroll(q)
    live=a.login(A,q['digest'])
    cmd('retire_legacy',A)
    assert a.valid(live) and not a.valid(old)
    reject(a.login,A,None,True)
    cmd('disable',A)
    a.init()
    assert not a.valid(live) and not a.members()[A]['enabled']
    cmd('enable',A)
    reject(a.login,A,None,True)
    assert a.valid(a.login(B,None,True))
    print('PASS retire legacy, no silent reactivation on init, A/B independent')
if __name__=='__main__':
    with tempfile.TemporaryDirectory() as d,mock.patch('pwd.getpwnam',side_effect=pwd_entry):
        run(Path(d))
