"""One trusted, local OS provisioning operation. Never invoked by network inputs."""
from pathlib import Path
import os,sys,pwd,subprocess as sp,re,stat
sys.path.insert(0,'/opt/rdv3/access')
import access

def run(*args,**opts):
    return sp.run(args,check=True,capture_output=True,text=True,timeout=35,**opts).stdout
unitdir=Path('/etc/systemd/system')
def add(name):
    if os.geteuid()!=0 or not access.seat(name):raise SystemExit('usage: prepare_seat.py rdseat01')
    if Path('/opt/rdv3/managed').read_text()!='rdv3':raise SystemExit('unmanaged server')
    if not access.ADMIN.is_file():raise SystemExit('install access control first')
    marker=access.ADMIN.parent/(name+'.uid')
    home=Path('/home')/name
    socket='rdv3-'+name+'.socket'
    service='rdv3-'+name+'@.service'
    a=pwd.getpwnam('rdusera')
    base=(unitdir/'rdv3-rdusera@.service').read_text()
    sock=(unitdir/'rdv3-rdusera.socket').read_text()
    assert 'User=rdusera\n' in base and 'SocketUser=rdv2gate\n' in sock
    if not marker.exists():
        if any(os.path.lexists(p) for p in [home,unitdir/socket,unitdir/service,Path('/run/rdv3-'+name+'.sock')]):
            raise SystemExit('seat already in use')
        try:pwd.getpwnam(name)
        except KeyError:pass
        else:raise SystemExit('OS name already exists')
        run('/usr/sbin/useradd','-m','-U','-s','/bin/bash','-c','RDV3 dedicated desktop '+name,name)
        uid=pwd.getpwnam(name).pw_uid
        with marker.open('x') as f:f.write(str(uid))
    row=pwd.getpwnam(name)
    assert int(marker.read_text())==row.pw_uid and row.pw_dir==str(home)
    assert home.resolve()==home and home.stat().st_uid==row.pw_uid and row.pw_uid>=1000
    assert run('id','-nG',name).strip()==name
    assert run('passwd','-S',name).split()[1] in ('L','LK')
    as_user=['runuser','-u',name,'--']
    run(*as_user,'chmod','700',str(home))
    app=home/'.local/share/applications'
    run(*as_user,'mkdir','-p',str(app),str(home/'.config'))
    run(*as_user,'touch',str(home/'.config/gnome-initial-setup-done'))
    run(*as_user,'tee',str(app/'rdv2-files.desktop'),input='[Desktop Entry]\nName=RD Shared Files\nExec=/opt/rdv2/files\nType=Application\nIcon=folder-publicshare\nCategories=Utility;\n')
    unit=base.replace('rdusera',name).replace('/run/user/'+str(a.pw_uid),'/run/user/'+str(row.pw_uid))
    unit=unit.replace('[Service]',f'Requires=gnome-headless-session@{name}.service\nAfter=gnome-headless-session@{name}.service\n[Service]')
    unit=unit.replace('/opt/rdv3/capture.py','/opt/rdv3/access/cold.py').replace('ReadWritePaths=/run/user/','ReadWritePaths=-/run/user/')
    for dest,body in [(unitdir/service,unit),(unitdir/socket,sock.replace('rdusera',name))]:
        if dest.exists():assert not dest.is_symlink() and dest.read_text()==body
        else:
            with dest.open('x') as f:f.write(body)
            dest.chmod(0o644)
        run('restorecon',str(dest))
    run('systemctl','daemon-reload')
    run('systemctl','enable','--now',socket)
    # Add the identity as the unprivileged DB owner. This operation does not
    # authorize it and never changes an existing registration.
    run('runuser','-u','rdv2gate','--','/usr/bin/python3','-I','-B','-c',
        "import sys;sys.path.insert(0,'/opt/rdv3/access');import access,pwd\n"
        "u=sys.argv[1]\nwith access.policy(True) as db:\n"
        " db.execute('INSERT OR IGNORE INTO users(user,uid) VALUES(?,?)',(u,pwd.getpwnam(u).pw_uid))\n"
        " access.user(db,u,False)\n",name)
    run('runuser','-u','rdv2share','--','setfacl','-m','u:'+str(row.pw_uid)+':rw',access.SHARE)
    print('Dedicated seat',name,'UID',row.pw_uid,'policy preserved, no desktop started')
if __name__=='__main__':add(sys.argv[1] if len(sys.argv)==2 else '')
