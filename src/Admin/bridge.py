"""Use the WSL account key for mutual TLS. Keep secrets off the command line."""
import hashlib,hmac,ssl,socket,os,stat,json,sys
from pathlib import Path
BASE=Path.home()/'.config/rdv2'
ADMIN=BASE/'rdadmin'
def require(ok):
    if not ok:raise ValueError('invalid')
def safe_dir(p):
    p.mkdir(mode=0o700,parents=True,exist_ok=True)
    require(p.resolve()==p and p.stat().st_uid==os.getuid() and not p.stat().st_mode&0o077)
def protect(p):
    info=p.lstat()
    require(stat.S_ISREG(info.st_mode) and info.st_uid==os.getuid() and not info.st_mode&0o077)
    return p

def rpc(cfg,q,admin=False):
    ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    ctx.minimum_version=ssl.TLSVersion.TLSv1_3
    ctx.load_verify_locations(cadata=cfg['ca'])
    if admin:
        safe_dir(ADMIN)
        ctx.load_cert_chain(protect(ADMIN/'admin.crt'),protect(ADMIN/'admin.key'))
    body=json.dumps(q,separators=(',',':')).encode()+b'\n'
    require(len(body)<=1024)
    with socket.create_connection((cfg['host'],47830),timeout=8) as s,ctx.wrap_socket(s,server_hostname='rdv2.local') as tls:
        require(hmac.compare_digest(tls.getpeercert(True),ssl.PEM_cert_to_DER_cert(cfg['ca'])))
        tls.sendall(body)
        with tls.makefile('rb') as f:
            h=f.read(2)
            require(len(h)==2)
            n=int.from_bytes(h,'big')
            require(0<n<=65535)
            data=json.loads(f.read(n))
    require(type(data)==dict)
    return data

safe_dir(BASE);safe_dir(ADMIN)
cfg=json.loads(protect(ADMIN/'endpoint.json').read_text())
require(hashlib.sha256(ssl.PEM_cert_to_DER_cert(cfg['ca'])).hexdigest()=='0000000000000000000000000000000000000000000000000000000000000000')
q=json.loads(sys.stdin.buffer.readline(4100))
require(q.get('action')=='admin')
answer=rpc(cfg,q,True)
print(json.dumps(dict(endpoint=cfg['host'],ca=cfg['ca'],response=answer),ensure_ascii=True))
