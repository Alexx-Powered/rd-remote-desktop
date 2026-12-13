"""RDV3 access policy. Only the TLS relay writes. No passwords or client secrets in this DB."""
import contextlib,datetime,hashlib,hmac,json,os,pwd,re,secrets,socket,sqlite3,ssl,subprocess,time
from pathlib import Path

ROOT=Path('/var/lib/rdv3-access')
DB=ROOT/'policy.sqlite'
ADMIN=Path('/etc/rdv3-access/rdadmin.crt')
SHARE='/run/rdv2-share/files.sock'
BOOT_MIB=2048
INVITE_SECONDS=600
DEVICE_SECONDS=30*86400
MAX_DEVICES=5
SCHEMA="""
PRAGMA synchronous=FULL;
CREATE TABLE IF NOT EXISTS users(
 user TEXT PRIMARY KEY, uid INTEGER UNIQUE NOT NULL, enabled INTEGER NOT NULL DEFAULT 0,
 epoch INTEGER NOT NULL DEFAULT 0, legacy INTEGER NOT NULL DEFAULT 0,
 publish INTEGER NOT NULL DEFAULT 0, delegate INTEGER NOT NULL DEFAULT 0, label TEXT NOT NULL DEFAULT '');
CREATE TABLE IF NOT EXISTS invites(user TEXT PRIMARY KEY REFERENCES users, hash TEXT UNIQUE NOT NULL, expires INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS devices(id TEXT PRIMARY KEY,user TEXT NOT NULL REFERENCES users,digest TEXT UNIQUE NOT NULL,
 name TEXT NOT NULL,expires INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS devices_by_user ON devices(user);
CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY, t INTEGER, actor TEXT, action TEXT, subject TEXT, detail TEXT);
"""
def allowed(ok):
    if not ok:raise PermissionError('denied')
def seat(u):
    return isinstance(u,str) and bool(re.fullmatch(r'rdseat(?:0[1-9]|[1-9][0-9])',u))
def identity(u):
    return u in ('rdusera','rduserb') or seat(u)
def clean(v,n=32):
    allowed(type(v)==str and 0<len(v)<=n and v.isprintable())
    return v
def digest(token,secret):
    allowed(all(type(t)==str and 20<=len(t)<=128 and '\0' not in t for t in (token,secret)))
    return hashlib.sha256((token+'\0'+secret).encode()).hexdigest()
def codehash(code):
    allowed(type(code)==str and bool(re.fullmatch('[a-f0-9]{64}',code)))
    return hashlib.sha256(code.encode()).hexdigest()
def clock():return int(time.time())
def event(db,actor,op,u,detail=''):
    db.execute('INSERT INTO events(t,actor,action,subject,detail) VALUES(?,?,?,?,?)',(clock(),actor,op,u,detail))
@contextlib.contextmanager
def policy(write=False):
    mode='rw' if write else 'ro'
    con=sqlite3.connect(f'file:{DB}?mode={mode}',uri=True,timeout=.25)
    con.row_factory=sqlite3.Row
    try:
        con.execute('PRAGMA foreign_keys=ON')
        con.execute('BEGIN IMMEDIATE' if write else 'BEGIN')
        yield con
        con.commit()
    finally:con.close()
def init():
    with contextlib.closing(sqlite3.connect(DB)) as db:
        db.executescript(SCHEMA)
        for u in ('rdusera','rduserb'):
            db.execute('INSERT OR IGNORE INTO users(user,uid,enabled,legacy,publish,delegate) VALUES(?,?,1,1,1,1)',(u,pwd.getpwnam(u).pw_uid))
        db.commit()
def user(db,u,active=True):
    allowed(identity(u))
    r=db.execute('SELECT * FROM users WHERE user=?',(u,)).fetchone()
    allowed(r and (not active or r['enabled']) and pwd.getpwnam(u).pw_uid==r['uid'])
    return r
def members():
    with policy() as db:
        return {r['user']:dict(r) for r in db.execute('SELECT * FROM users') if identity(r['user']) and pwd.getpwnam(r['user']).pw_uid==r['uid']}
def login(u,proof,legacy_ok=False):
    with policy() as db:
        row=user(db,u)
        if legacy_ok and row['legacy'] and u in ('rdusera','rduserb'):
            return (u,row['epoch'],'legacy')
        allowed(proof is not None)
        for dev in db.execute('SELECT id,digest FROM devices WHERE user=? AND expires>?',(u,clock())):
            if hmac.compare_digest(dev['digest'],proof):return (u,row['epoch'],dev['id'])
    raise PermissionError('denied')
def valid(session):
    u,generation,dev=session
    try:
        with policy() as db:
            r=user(db,u)
            if r['epoch']!=generation:return False
            if dev=='legacy':return bool(r['legacy'])
            return bool(db.execute('SELECT 1 FROM devices WHERE id=? AND user=? AND expires>?',(dev,u,clock())).fetchone())
    except Exception:return False
def available():
    with open('/proc/meminfo') as f:return next(int(line.split()[1])//1024 for line in f if line.startswith('MemAvailable:'))
def ready(u):
    if not seat(u):return True
    return subprocess.run(['/usr/bin/systemctl','is-active','--quiet','gnome-headless-session@'+u+'.service'],timeout=2,
          stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL).returncode==0
def enroll(q):
    code=codehash(q.get('code'))
    digest_hex=q.get('digest')
    allowed(type(digest_hex)==str and re.fullmatch('[a-f0-9]{64}',digest_hex))
    name=clean(q.get('device'))
    with policy(True) as db:
        now=clock()
        row=db.execute('SELECT user FROM invites WHERE hash=? AND expires>?',(code,now)).fetchone()
        allowed(row)
        u=row['user']
        user(db,u)
        db.execute('DELETE FROM devices WHERE expires<=?',(now,))
        allowed(db.execute('SELECT count(*) FROM devices WHERE user=?',(u,)).fetchone()[0]<MAX_DEVICES)
        dev=secrets.token_hex(12)
        expiry=now+DEVICE_SECONDS
        db.execute('DELETE FROM invites WHERE user=?',(u,))
        db.execute('INSERT INTO devices VALUES(?,?,?,?,?)',(dev,u,digest_hex,name,expiry))
        event(db,u,'enroll',u,dev)
        return dict(user=u,id=dev,expires=expiry)
def admin_proof(peer):
    if not peer:return False
    expected=ssl.PEM_cert_to_DER_cert(ADMIN.read_text())
    return hmac.compare_digest(peer,expected)
def share(op,**params):
    with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as s:
        s.settimeout(5)
        s.connect(SHARE)
        s.sendall(json.dumps(dict(op=op,**params)).encode()+b'\n')
        answer=json.loads(s.makefile('rb').readline(64000))
        allowed(answer.get('ok'))
        return answer
def manage(q):
    # Called only after TLS client certificate validation and exact pin match.
    op=q.get('op')
    if op=='status':
        with policy() as db:
            now=clock()
            result=[]
            page=q.get('page',0)
            allowed(type(page)==int and 0<=page<=10)
            rows=db.execute('SELECT * FROM users ORDER BY user LIMIT 11 OFFSET ?',(page*10,)).fetchall()
            for r in rows[:10]:
                d=dict(r)
                d['devices']=[dict(x) for x in db.execute('SELECT id,name,expires FROM devices WHERE user=? AND expires>? ORDER BY expires',(r['user'],now))]
                inv=db.execute('SELECT expires FROM invites WHERE user=? AND expires>?',(r['user'],now)).fetchone()
                d['invite_until']=inv[0] if inv else 0
                result.append(d)
            history=[dict(e) for e in db.execute('SELECT * FROM events ORDER BY id DESC LIMIT 30')]
        return dict(admin='rdadmin',users=result,more=len(rows)>10,audit=history,available_mib=available(),cold_start_mib=BOOT_MIB)
    if op=='objects':
        page=q.get('page',0)
        allowed(type(page)==int and 0<=page<=1000)
        return share('admin_list',page=page)
    u=q.get('user')
    if op=='acl':
        oid=q.get('id');role=q.get('role')
        allowed(identity(u) and isinstance(oid,str) and re.fullmatch('[a-f0-9]{32}',oid) and role in ('read','edit','none'))
        result=share('admin_grant',member=u,id=oid,role=role)
        with policy(True) as db:event(db,'rdadmin',op,u,oid+' '+role)
        return result
    with policy(True) as db:
        row=user(db,u,False)
        now=clock()
        detail=''
        result={}
        if op=='enable':
            # A disabled desktop is never recycled to another person.
            label=row['label'] or (clean(q['label']) if q.get('label') else '')
            db.execute('UPDATE users SET enabled=1,label=? WHERE user=?',(label,u))
        elif op=='disable':
            db.execute('UPDATE users SET enabled=0,epoch=epoch+1,legacy=0,publish=0,delegate=0 WHERE user=?',(u,))
            db.execute('DELETE FROM devices WHERE user=?',(u,))
            db.execute('DELETE FROM invites WHERE user=?',(u,))
        elif op=='capabilities':
            p=q.get('publish');d=q.get('delegate')
            allowed(row['enabled'] and type(p)==bool and type(d)==bool)
            db.execute('UPDATE users SET publish=?,delegate=? WHERE user=?',(p,d,u))
            detail='publish=%d delegate=%d'%(p,d)
        elif op=='invite':
            allowed(row['enabled'])
            if db.execute('SELECT count(*) FROM devices WHERE user=? AND expires>?',(u,now)).fetchone()[0]>=MAX_DEVICES:
                return dict(error='device_limit')
            code=secrets.token_hex(32)
            db.execute('INSERT OR REPLACE INTO invites VALUES(?,?,?)',(u,codehash(code),now+INVITE_SECONDS))
            result=dict(code=code,expires=now+INVITE_SECONDS)
        elif op=='cancel':
            db.execute('DELETE FROM invites WHERE user=?',(u,))
        elif op=='remove_device':
            detail=clean(q.get('id'),24)
            allowed(db.execute('DELETE FROM devices WHERE user=? AND id=?',(u,detail)).rowcount==1)
        elif op=='retire_legacy':
            allowed(row['legacy'] and db.execute('SELECT 1 FROM devices WHERE user=? AND expires>?',(u,now)).fetchone())
            db.execute('UPDATE users SET legacy=0 WHERE user=?',(u,))
        else:raise PermissionError('denied')
        event(db,'rdadmin',op,u,detail)
        return result
