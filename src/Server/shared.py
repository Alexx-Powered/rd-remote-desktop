"""One request per local AF_UNIX connection. A version is one atomic, bounded snapshot."""
from pathlib import Path
import os,datetime,base64,json,re,socket,socketserver,sqlite3,struct,uuid,pwd,shutil,hashlib
DIR=Path('/var/lib/rdv2-share')
SOCK='/run/rdv2-share/files.sock'
import sys
sys.path.insert(0,'/opt/rdv3/access')
import access as authz
GATE=pwd.getpwnam('rdv2gate').pw_uid
def peers():
    return {r['uid']:r['user'] for r in authz.members().values()}
CAP=4*1024*1024
def check(ok,msg='INVALID'):
    if not ok:raise ValueError(msg)
def valid(s):
    check(isinstance(s,str) and 1<=len(s.encode())<=190 and s not in ('.','..') and '/' not in s and '\\' not in s and not any(ord(c)<32 for c in s))
    return s
def package(files,kind,title):
    check(isinstance(files,dict) and 0<len(files)<=100)
    if kind=='file':check(list(files)==[title])
    paths=set(files);size=0
    for rel,data in files.items():
        check(isinstance(rel,str) and len(rel)<=600 and isinstance(data,str))
        parts=rel.split('/')
        for i,part in enumerate(parts):
            valid(part);check('/'.join(parts[:i]) not in paths)
        size+=len(base64.b64decode(data,validate=True));check(size<=CAP,'TOO_LARGE')
    return json.dumps(files,sort_keys=True,separators=(',',':')).encode()
def query(db,user,q,admin=False):
    users=authz.members()
    enabled={name:r for name,r in users.items() if r['enabled']}
    op=q.get('op');oid=q.get('id')
    def grants(key):
        return {member:role for member,role,generation in db.execute(
            'SELECT a.member,a.role,coalesce(g.epoch,0) FROM acl a LEFT JOIN acl_epoch g ON a.obj=g.obj AND a.member=g.member WHERE a.obj=?',(key,)) if member in enabled and enabled[member]['epoch']==generation}
    def access(r):
        if not r:return None
        if r['owner']==user:return 'owner'
        return grants(r['id']).get(user)
    def describe(r,role):
        data=dict(r);data['role']=role
        if role=='owner':data['members']=grants(r['id'])
        return data
    def grant(r):
        target=q.get('member');role=q.get('role')
        check(target in enabled and target!=r['owner'] and role in ('read','edit','none'))
        if role=='none':db.execute('DELETE FROM acl WHERE obj=? AND member=?',(oid,target))
        else:db.execute('INSERT OR REPLACE INTO acl(obj,member,role) VALUES(?,?,?)',(oid,target,role))
        db.execute('INSERT OR REPLACE INTO acl_epoch(obj,member,epoch) VALUES(?,?,?)',(oid,target,enabled[target]['epoch']))
        return dict(id=oid,role=role)
    if admin:
        check(user=='rdadmin','DENIED')
        if op=='admin_list':
            page=q['page'];check(type(page)==int and page>=0)
            rows=db.execute('SELECT * FROM obj ORDER BY rowid DESC LIMIT 11 OFFSET ?',(page*10,)).fetchall()
            return dict(objects=[dict(**dict(r),members=grants(r['id'])) for r in rows[:10]],more=len(rows)>10)
        check(op=='admin_grant','DENIED')
        row=db.execute('SELECT * FROM obj WHERE id=?',(oid,)).fetchone()
        check(row,'DENIED')
        return grant(row)
    check(user in enabled,'DENIED')
    caps=enabled[user]
    if op=='list':
        return {'objects':[describe(r,role) for r in db.execute('SELECT * FROM obj ORDER BY rowid DESC') if (role:=access(r))],
                'peers':sorted(set(enabled)-{user}) if caps['delegate'] else [],
                'publish':bool(caps['publish']),'delegate':bool(caps['delegate'])}
    if op=='publish':
        check(caps['publish'],'DENIED')
        title=valid(q['name']);kind=q['kind'];check(kind in ('file','folder'))
        oid=uuid.uuid4().hex;v=1
        check(db.execute('SELECT count(*) FROM obj WHERE owner=?',(user,)).fetchone()[0]<100,'LIMIT')
        db.execute('INSERT INTO obj VALUES(?,?,?,?,1)',(oid,user,title,kind))
    else:
        row=db.execute('SELECT * FROM obj WHERE id=?',(oid,)).fetchone()
        role=access(row);check(role,'DENIED')
        if op=='get':
            raw=db.execute('SELECT payload FROM versions WHERE obj=? AND v=?',(oid,row['ver'])).fetchone()[0]
            return dict(**describe(row,role),files=json.loads(raw))
        if op=='grant':
            check(role=='owner' and caps['delegate'],'DENIED')
            return grant(row)
        check(op=='commit')
        check(role in ('owner','edit'),'DENIED')
        title=row['name'];kind=row['kind'];v=row['ver']+1
    rid=q['request'];check(re.fullmatch('[a-f0-9]{32}',rid))
    payload=package(q['files'],kind,title)
    signature=hashlib.sha256(json.dumps(q,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    seen=db.execute('SELECT * FROM requests WHERE actor=? AND req=?',(user,rid)).fetchone()
    if seen:
        check(signature==seen['sig'],'REPLAY_MISMATCH')
        if op=='publish':db.execute('DELETE FROM obj WHERE id=?',(oid,))
        return {'id':seen['obj'],'ver':seen['v'],'duplicate':True}
    if op=='commit':
        check(q.get('base')==v-1,'CONFLICT')
        db.execute('UPDATE obj SET ver=? WHERE id=?',(v,oid))
    used=db.execute('SELECT coalesce(sum(length(payload)),0) FROM versions').fetchone()[0]
    personal=db.execute('SELECT coalesce(sum(length(payload)),0) FROM versions WHERE actor=?',(user,)).fetchone()[0]
    check(used+len(payload)<=256*1024*1024 and personal+len(payload)<=96*1024*1024 and shutil.disk_usage(DIR).free>=2**30,'QUOTA')
    db.execute('INSERT INTO versions VALUES(?,?,?,?)',(oid,v,user,payload))
    db.execute('INSERT INTO requests VALUES(?,?,?,?,?)',(user,rid,oid,v,signature))
    return {'id':oid,'ver':v}
class Handler(socketserver.StreamRequestHandler):
    def handle(self):
        self.connection.settimeout(4)
        _,uid,_=struct.unpack('3i',self.connection.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
        admin=uid==GATE
        actor=None
        op='invalid';data={}
        try:
            actor='rdadmin' if admin else peers().get(uid)
            check(actor,'DENIED')
            raw=self.rfile.readline(6*1024*1024+1)
            check(raw.endswith(b'\n') and len(raw)<=6*1024*1024,'LIMIT')
            q=json.loads(raw);check(type(q)==dict)
            check(q.get('op') in (['admin_list','admin_grant'] if admin else ['get','list','grant','publish','commit']),'DENIED')
            op=q['op']
            db.execute('BEGIN IMMEDIATE')
            data=query(db,actor,q,admin)
            if op in ('grant','publish','commit','admin_grant'):
                db.execute('INSERT INTO events VALUES(datetime("now"),?,?,?,?)',(actor,op,data.get('id'),data.get('ver')))
            db.commit();data['ok']=True
        except Exception as e:
            db.rollback();msg=str(e)
            data={'ok':False,'error':msg if isinstance(e,ValueError) and msg in ('TOO_LARGE','QUOTA','CONFLICT','REPLAY_MISMATCH','DENIED','LIMIT','INVALID') else 'INVALID'}
        print(json.dumps({'actor':actor,'op':op,'result':data.get('error','ok'),'ver':data.get('ver')}),flush=True)
        try:self.wfile.write(json.dumps(data,separators=(',',':')).encode()+b'\n')
        except OSError:pass
class Server(socketserver.UnixStreamServer):
    def handle_error(self,request,client_address):print('request rejected',flush=True)
def schema(db):
    db.executescript("""
      PRAGMA synchronous=FULL;
      CREATE TABLE IF NOT EXISTS obj(id TEXT PRIMARY KEY,owner TEXT,name TEXT,kind TEXT,ver INTEGER);
      CREATE TABLE IF NOT EXISTS acl(obj TEXT,member TEXT,role TEXT,PRIMARY KEY(obj,member));
      CREATE TABLE IF NOT EXISTS versions(obj TEXT,v INTEGER,actor TEXT,payload BLOB,PRIMARY KEY(obj,v));
      CREATE TABLE IF NOT EXISTS requests(actor TEXT,req TEXT,obj TEXT,v INTEGER,sig TEXT,PRIMARY KEY(actor,req));
      CREATE TABLE IF NOT EXISTS events(t TEXT,actor TEXT,op TEXT,obj TEXT,v INTEGER);
    """)
    db.execute('CREATE TABLE IF NOT EXISTS acl_epoch(obj TEXT,member TEXT,epoch INTEGER NOT NULL,PRIMARY KEY(obj,member))')
    db.commit()
if __name__=='__main__':
    os.umask(0o077)
    db=sqlite3.connect(DIR/'objects.sqlite')
    db.row_factory=sqlite3.Row
    schema(db)
    Path(SOCK).unlink(missing_ok=True)
    with Server(SOCK,Handler) as srv:
        import subprocess
        # Explicit ACLs work even for already-running desktop sessions.
        subprocess.run(['/usr/bin/setfacl','-m',','.join('u:'+str(uid)+':rw' for uid in [*peers(),GATE]),SOCK],check=True)
        srv.serve_forever()
