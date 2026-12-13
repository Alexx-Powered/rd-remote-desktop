"""Desktop-side sharing. No service reads a path from the user's filesystem."""
from pathlib import Path
import base64,os,sys,socket,json,uuid,pwd,stat,tempfile,subprocess,contextlib
from datetime import datetime
def rpc(op,**fields):
    with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as s:
        s.settimeout(9);s.connect('/run/rdv2-share/files.sock')
        fields.setdefault('request',uuid.uuid4().hex)
        s.sendall(json.dumps(dict(op=op,**fields),separators=(',',':')).encode()+b'\n')
        data=json.loads(s.makefile('rb').readline(7*1024*1024))
        if not data['ok']:raise PermissionError(data['error'])
        return data
def pack(path):
    path=Path(path)
    if path.is_symlink():raise ValueError("Links are excluded")
    directory=path.is_dir();files={};used=0
    for f in sorted(path.rglob('*')) if directory else [path]:
        if f.is_symlink():raise ValueError('Remove symbolic links first')
        if f.is_dir():continue
        st=f.lstat()
        if not stat.S_ISREG(st.st_mode) or st.st_nlink!=1:raise ValueError('Only ordinary, unlinked files')
        used+=st.st_size
        if used>4*1024*1024 or len(files)>=100:raise ValueError('Limit: 100 files / 4 MiB')
        with os.fdopen(os.open(f,os.O_RDONLY|os.O_NOFOLLOW|os.O_NONBLOCK),'rb') as fd:
            st2=os.fstat(fd.fileno())
            if (st.st_ino,st.st_dev)!=(st2.st_ino,st2.st_dev):raise ValueError('File changed')
            files[f.relative_to(path).as_posix() if directory else f.name]=base64.b64encode(fd.read(st.st_size+1)).decode()
    if not files:raise ValueError('Empty folders are unsupported')
    return files
def publish(path):
    f=Path(path)
    return rpc('publish',name=f.name,kind='folder' if f.is_dir() else 'file',files=pack(f))
def checkout(obj):
    item=rpc('get',id=obj)
    home=Path.home()/'RD-Work'
    home.mkdir(mode=0o700,exist_ok=True)
    if home.is_symlink():raise ValueError('Invalid work folder')
    tmp=Path(tempfile.mkdtemp(prefix='v'+str(item['ver'])+'-',dir=home))
    output=tmp/item['name']
    for rel,data in item['files'].items():
        dest=output/rel if item['kind']=='folder' else tmp/rel
        if not dest.resolve().is_relative_to(tmp.resolve()):raise ValueError('Invalid path')
        dest.parent.mkdir(parents=True,exist_ok=True)
        with dest.open('xb') as w:w.write(base64.b64decode(data,validate=True))
    return (output,item['ver'])
def submit(obj,copy):
    return rpc('commit',id=obj,base=copy[1],files=pack(copy[0]))
if __name__!='__main__':pass
else:
    import gi
    gi.require_version('Gtk','3.0')
    from gi.repository import Gtk,GLib
    os.umask(0o077)
    user=pwd.getpwuid(os.getuid()).pw_name
    other=None
    title='Shared files   /   '+user
    win=Gtk.Window(title=title);win.set_default_size(870,490)
    win.set_border_width(22);win.connect('destroy',lambda _:Gtk.main_quit())
    box=Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=13);win.add(box)
    def row():
        r=Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL,spacing=8)
        box.pack_start(r,False,False,0);return r
    def text(r,value,markup=False):
        label=Gtk.Label(xalign=0)
        if markup:label.set_markup(value)
        else:label.set_text(value)
        label.set_line_wrap(True);r.pack_start(label,True,True,0);return label
    def call(f):
        try:f()
        except Exception as e:status.set_text('Operation refused  ·  '+str(e)[:135])
    def button(r,t,fn):
        b=Gtk.Button(label=t);b.connect('clicked',lambda _:call(fn));r.pack_start(b,False,False,0);return b
    top=row();text(top,'<big><b>Shared files</b></big>    /    '+user,True)
    button(top,'Refresh',lambda:refresh())
    publish_file=button(top,'Publish file',lambda:choose(False))
    publish_folder=button(top,'Publish folder',lambda:choose(True))
    text(row(),'New items start private. A folder includes all ordinary files under it, including hidden files.')
    model=Gtk.ListStore(str,str,str,str,str,str,str)
    tree=Gtk.TreeView(model=model)
    for i,k in enumerate(('Name','Owner','Type','Version','My access','Other user')):
        col=Gtk.TreeViewColumn(k,Gtk.CellRendererText(),text=i);col.set_expand(i==0);tree.append_column(col)
    pane=Gtk.ScrolledWindow();pane.add(tree);box.pack_start(pane,True,True,0)
    access=row();text(access,'Manage access for')
    picker=Gtk.ComboBoxText()
    access.pack_start(picker,False,False,0)
    def member_changed(*_):
        global other
        choice=picker.get_active_text()
        if choice and choice!=other:
            other=choice
            refresh()
    picker.connect('changed',member_changed)
    for r,k in [('read','Read only'),('edit','Can edit'),('none','Revoke')]:
        button(access,k,lambda role=r:grant(role))
    operations=row();button(operations,'Get new working copy',lambda:get())
    button(operations,'Open my copy',lambda:open_local())
    button(operations,'Submit changes',lambda:commit())
    text(row(),'Save in the editor, then submit. Your local copy is kept if versions conflict or access is revoked.')
    status=text(row(),'Ready')
    cache=Path.home()/'.local/state/rdv2-copies.json'
    cache.parent.mkdir(parents=True,exist_ok=True)
    copies=json.loads(cache.read_text()) if cache.is_file() else {}
    def store():
        tmp=cache.with_suffix('.tmp')
        tmp.write_text(json.dumps(copies));tmp.replace(cache)
    def selected():
        m,it=tree.get_selection().get_selected()
        if it is None:raise ValueError('Select an item first')
        return m[it][6]
    def refresh(active=None):
        global other
        result=rpc('list')
        data=result['objects'];model.clear()
        peers=result['peers']
        if other not in peers:other=peers[0] if peers else None
        picker.remove_all()
        for candidate in peers:picker.append_text(candidate)
        if other:picker.set_active(peers.index(other))
        access.set_sensitive(bool(other and result['delegate']))
        publish_file.set_sensitive(result['publish'])
        publish_folder.set_sensitive(result['publish'])
        for v in data:
            it=model.append([v['name'],v['owner'],v['kind'],str(v['ver']),v['role'],v.get('members',{}).get(other,'—'),v['id']])
            if active==v['id']:tree.get_selection().select_iter(it)
        status.set_text(f'{len(data)} items visible to this user')
    def choose(folder):
        chooser=Gtk.FileChooserDialog(title='Select private source',parent=win,action=Gtk.FileChooserAction.SELECT_FOLDER if folder else Gtk.FileChooserAction.OPEN)
        chooser.add_buttons('Cancel',Gtk.ResponseType.CANCEL,'Select',Gtk.ResponseType.OK)
        ok=chooser.run()==Gtk.ResponseType.OK;f=chooser.get_filename();chooser.destroy()
        if ok:
            data=publish(f);refresh(data['id'])
            status.set_text('Private snapshot created. Select a permission to share.')
    def grant(role):
        oid=selected();rpc('grant',id=oid,member=other,role=role);refresh(oid)
        status.set_text('Access updated  ·  '+other+'  /  '+role)
    def get():
        oid=selected();copy=checkout(oid);copies[oid]=[str(copy[0]),copy[1]];store();open_local()
    def open_local():
        oid=selected()
        if oid not in copies:raise ValueError('Get a working copy first')
        p=Path(copies[oid][0]);status.set_text(str(p))
        # Never execute a downloaded file. Text files open in the text editor.
        subprocess.Popen(['gnome-text-editor',str(p)] if p.suffix.lower() in ('.txt','.md','.csv','.log') and p.is_file() else ['nautilus',str(p if p.is_dir() else p.parent)])
    def commit():
        oid=selected()
        if oid not in copies:raise ValueError('Get a working copy first')
        d=submit(oid,copies[oid]);copies[oid][1]=d['ver'];store();refresh(oid)
        status.set_text('Submitted  ·  version '+str(d['ver']))
    call(refresh);win.show_all();win.present();Gtk.main()
