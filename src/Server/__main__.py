"""RD service manager for RHEL 10 and GNOME."""
from pathlib import Path
import sys,os,subprocess as sp,zipfile,hashlib,json,tempfile,pwd,ssl,time,fcntl
version="1.2.1"
base=Path('/opt/rdv3')
exe=Path(sys.argv[0]).resolve()
installed=base/'rd-server'
drop=Path('/etc/systemd/system/rdv3-relay.service.d/90-rd-server.conf')
unit=b'[Service]\nExecStart=\nExecStart=/opt/rdv3/rd-server serve\n'
svc='rdv3-relay.service'
deps=['rdv3-rdusera.socket','rdv3-rduserb.socket','rdv2-share.service']
def need(ok,message):
    if not ok:raise SystemExit('STOP '+str(message))
def digest(data):return hashlib.sha256(data).hexdigest()
def cmd(*args,strict=True):
    p=sp.run(args,text=True,capture_output=True,timeout=30)
    if strict and p.returncode:raise RuntimeError(str(args[0])+': '+p.stderr[:180])
    return p.stdout.strip()
def system(*args,**kw):return cmd('/usr/bin/systemctl',*args,**kw)
def active(n):return system('is-active',n,strict=False)=='active'
def connections():return len(cmd('/usr/sbin/ss','-Htn','state','established','sport = :47830').splitlines())
def idle():need(connections()==0,'47830 in use, wait for users to disconnect')
def trusted(p):
    need(p.resolve()==p and p.stat().st_uid==0 and not p.stat().st_mode&0o022,p)
def check():
    need(sys.version_info>=(3,11),'Python 3.11+ required')
    with zipfile.ZipFile(exe) as arc:
        need(arc.testzip() is None,'embedded archive')
        for n in arc.namelist():
            if n.endswith('.py'):compile(arc.read(n),n,'exec')
        return json.loads(arc.read('baseline.json'))
def configured_files():
    files=check()
    need(isinstance(files,dict) and len(files)==13 and
         all(isinstance(v,str) and len(v)==64 and all(c in '0123456789abcdef' for c in v)
             for v in files.values()),'configure baseline.local.json and rebuild rd-server')
    return files
def prepared(files):
    for p in (base,drop.parent,base/'managed'):trusted(p)
    need((base/'managed').read_text()=='rdv3' and (base/'access-backup/installed').is_file(),'RD service layout missing')
    for name,sha in files.items():
        p=Path(name)
        trusted(p)
        need(digest(p.read_bytes())==sha,'unexpected baseline '+name)
    for name in ('/opt/rdv3/routes.json','/etc/rdv2/gateway.key','/var/lib/rdv3-access/policy.sqlite'):
        need(Path(name).is_file() and not Path(name).is_symlink(),name)
    for path,sha in [('/etc/rdv2/gateway.crt','0000000000000000000000000000000000000000000000000000000000000000'),('/etc/rdv3-access/rdadmin.crt','1111111111111111111111111111111111111111111111111111111111111111')]:
        need(digest(ssl.PEM_cert_to_DER_cert(Path(path).read_text()))==sha,path)
        cmd('/usr/bin/openssl','x509','-in',path,'-noout','-checkend','0')
    need(system('show',svc,'-p','User','--value')=='rdv2gate','service user')
    for p in (drop,installed):
        if os.path.lexists(p):
            trusted(p)
            need(p.is_file(),p)
            need(p.read_bytes()==(unit if p==drop else exe.read_bytes()),'different installation '+str(p))
    print('PASS service layout, 13 pinned files, TLS identities, service account')
def write(p,b,mode):
    with tempfile.NamedTemporaryFile(dir=p.parent,delete=False) as f:
        f.write(b);f.flush();os.fchmod(f.fileno(),mode);os.fsync(f.fileno())
    os.replace(f.name,p)
    cmd('/usr/sbin/restorecon',str(p))
def health():
    for _ in range(30):
        if active(svc) and all(cmd('/usr/sbin/ss',k,'sport = :47830') for k in ('-Hlt','-Hlu')):
            print('PASS TCP+UDP 47830, main PID',system('show',svc,'-p','MainPID','--value'))
            return
        time.sleep(.22)
    raise RuntimeError('listener verification failed')
def status():
    print('RD',version,'systemd override active' if drop.is_file() else 'default unit')
    for n in [svc,*deps,'gnome-headless-session@rdusera','gnome-headless-session@rduserb']:
        print(n,system('is-active',n,strict=False))
    print('connections',connections())
def main():
    action=sys.argv[1] if len(sys.argv)>1 else 'status'
    if action in ('--help','help','-h'):
        print('rd-server [version | self-test | status | check | install | start | stop | restart | logs | rollback]')
        print('Requires RD services on RHEL x86-64. Accounts and TLS keys must be configured separately.')
        return
    if action in ('version','--version'):print('RD',version);return
    if action=='self-test':
        print('PASS RD',version,'Python',sys.version.split()[0],'archive and modules OK',len(check()))
        return
    if action=='serve':
        need(os.geteuid()==pwd.getpwnam('rdv2gate').pw_uid and exe==installed,'use systemd')
        with zipfile.ZipFile(exe) as arc:code=arc.read('relay.py')
        exec(compile(code,'rd-server/relay.py','exec'),{'__name__':'__main__'})
        return
    if action=='status':return status()
    if action=='logs':
        print(cmd('/usr/bin/journalctl','--no-pager','--utc','-o','short-iso-precise','-n','100','-u',svc))
        return
    need(action in ['check','install','start','stop','restart','rollback'],'unknown command, see --help')
    need(os.geteuid()==0,'requires sudo')
    files=configured_files()
    with open('/run/rdv3-service.lock','a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        prepared(files)
        if action=='check':
            status()
            need(drop.is_file() and installed.is_file(),'first run install')
            need(all(active(n) for n in deps),'dependency inactive')
            need(str(installed)+' serve' in system('show',svc,'-p','ExecStart','--value'),'unexpected service command')
            return health()
        if action=='install':
            if drop.exists() and installed.exists():
                print('already installed, no changes');return status()
            idle()
            original=active(svc)
            had_exe=installed.exists()
            need(not drop.exists(),'incomplete installation')
            try:
                write(installed,exe.read_bytes(),0o755)
                idle()
                write(drop,unit,0o644)
                system('daemon-reload')
                need(str(installed)+' serve' in system('show',svc,'-p','ExecStart','--value'),'service override')
                idle()
                system('restart',svc)
                return health()
            except BaseException:
                if drop.exists() and drop.read_bytes()==unit:drop.unlink()
                system('daemon-reload')
                if connections()==0:
                    system('restart' if original else 'stop',svc)
                    if not had_exe and installed.is_file() and installed.read_bytes()==exe.read_bytes():installed.unlink()
                raise
        need(installed.is_file() and drop.is_file(),'run install first')
        if action=='rollback':
            idle()
            drop.unlink()
            system('daemon-reload')
            idle()
            system('restart',svc)
            return health()
        if action in ('stop','restart'):idle()
        if action=='start':system('start',*deps)
        system(action,svc)
        if action=='stop':need(not active(svc),'stop failed');print('stopped gateway only')
        else:health()
if __name__=='__main__':main()
