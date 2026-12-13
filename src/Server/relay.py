"""RDV3 media relay. No shell access. Trusted local systemd sockets are the only destinations."""
import asyncio as aio, ssl, socket, secrets, hashlib, hmac, struct, json, time, math
from pathlib import Path
import sys,datetime
def audit(event,sid,result,level='INFO',**meta):
    print(json.dumps(dict(time=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec='milliseconds'),
          level=level,sid=sid,event=event,result=result,**meta),separators=(',',':')),flush=True)
sys.path.insert(0,'/opt/rdv3/access')
import access
from collections import OrderedDict,deque
attempts=OrderedDict()
last_cold=0.
def limited(addr):
    now=time.monotonic()
    bucket=attempts.setdefault(addr,deque())
    attempts.move_to_end(addr)
    if len(attempts)>2048:attempts.popitem(last=False)
    while bucket and bucket[0]<now-60:bucket.popleft()
    return len(bucket)>=16
def failed(addr):
    limited(addr)
    if len(attempts[addr])<16:attempts[addr].append(time.monotonic())
async def watchdog(session,emit):
    while True:
        await aio.sleep(.5)
        if not await aio.to_thread(access.valid,session):
            emit(error='denied')
            return
async def capacity(u):
    global last_cold
    if not access.seat(u) or await aio.to_thread(access.ready,u):return True
    now=time.monotonic()
    if now-last_cold<35 or access.available()<access.BOOT_MIB:return False
    last_cold=now
    return True
cfg=Path('/etc/rdv2')
routes=json.loads(Path('/opt/rdv3/routes.json').read_text())
sessions={}
users=set()
def frame(data):return struct.pack('!H',len(data))+data
def encode(o):return json.dumps(o,separators=(',',':')).encode()
def cap(v):
    if type(v)!=int or v not in (1000,2000,4000,6000,8000,10000,12000,16000,20000,24000,32000):raise ValueError()
    return int(v)
def flags(v):
    if type(v)!=int or not 0<=v<=3:raise ValueError()
    return v
def metrics(v):
    if type(v)!=list or len(v)!=9:raise ValueError()
    bounds=((0,2**31-1),(1,2**32-1),(-1,5000),(-1,5000),(0,100),(0,240),(0,60000),(0,1),(0,1))
    for i,(x,(lo,hi)) in enumerate(zip(v,bounds)):
        if type(x) not in (int,float) or not lo<=x<=hi:raise ValueError()
        if i in (0,1,7,8) and type(x)!=int:raise ValueError()
    return v
def display(v):
    # Only validated integers and codec enum values can reach media caps.
    if type(v)!=list or len(v)!=7:raise ValueError()
    seq,w,h,fps,rate,adaptive,codec=v
    if any(type(i)!=int for i in (seq,w,h,fps)):raise ValueError()
    if not (0<=seq<2**31 and 320<=w<=4096 and 320<=h<=4096 and w%2==h%2==0 and w*h<=4096000):raise ValueError()
    if fps not in (15,24,30,45,60) or type(adaptive)!=bool or codec not in ('h264','hevc'):raise ValueError()
    return [seq,w,h,fps,cap(rate),adaptive,codec]
# Reserve the estimated initial working set while Mutter is still creating a
# screen. The relay owns this mapping on one asyncio loop, before any await.
reservations={}
def fit_display(view,free,prior=None):
    if not view:return view
    seq,w,h,*rest=view
    pixels=w*h
    # Resize replaces the old pipeline. Count part of the current allocation
    # once so that a single user can return to the initial resolution.
    if prior and free>=240:
        free+=min(190,80+prior[1]*prior[2]//10000)
    ceiling=4096000 if free>=550 else 2073600 if free>=350 else 921600
    if prior:
        ceiling=max(ceiling,prior[1]*prior[2])
    if pixels<=ceiling:return view
    factor=math.sqrt(ceiling/pixels)
    x,y=(max(320,int(size*factor+1e-8)&~1) for size in (w,h))
    if x*y>ceiling:
        if x>y:x=(ceiling//y)&~1
        else:y=(ceiling//x)&~1
    return [seq,x,y,*rest]

def admit(name,view,prior=None):
    now=time.monotonic()
    free=access.available()-sum(mib for u,(end,mib) in reservations.items() if u!=name and end>now)
    mode=fit_display(view,free,prior)
    pixels=mode[1]*mode[2] if mode else 921600
    if not prior or pixels>prior[1]*prior[2]:
        reservations[name]=(now+4,400 if pixels>2073600 else 270 if pixels>921600 else 180)
    return mode
class PathState:
    peer=None
    bound=False
    tcp=False
    def __init__(self):
        self.ticket=secrets.token_hex(16).encode()
        self.challenge=secrets.token_hex(16).encode()
        self.created=time.monotonic()
class Datagram(aio.DatagramProtocol):
    def connection_made(self,t):self.udp=t
    def datagram_received(self,d,addr):
        if len(d) not in (33,49):return
        path=sessions.get(d[1:33])
        if not path or path.tcp:return
        if d.startswith(b'U') and len(d)==33 and not path.bound and time.monotonic()-path.created<4:
            if path.peer is None:path.peer=addr
            if path.peer==addr:self.udp.sendto(b'V'+path.challenge,addr)
        elif d.startswith(b'P') and len(d)==49 and path.bound and path.peer==addr:
            self.udp.sendto(d,addr)
channel=Datagram()
async def client(reader,writer):
    sid=secrets.token_hex(6)
    owner=None
    path=None
    tasks=[]
    sink=None
    count=0
    sent_bytes=0
    def emit(**kw):writer.write(frame(encode(kw)))
    async def output(source):
        nonlocal count,sent_bytes
        while True:
            length=int.from_bytes(await source.readexactly(2),'big')
            if length<1 or length>4096:raise ValueError()
            data=await source.readexactly(length)
            if data[0]&128:
                count+=1
                sent_bytes+=length
                if path.bound and not path.tcp:
                    channel.udp.sendto(data,path.peer)
                    if count%48==0:await aio.sleep(.0006)
                    continue
            writer.write(frame(data))
            await writer.drain()
    async def control():
        last=0
        changed=-10
        configured=-10
        active=initial
        revision=initial[0] if initial else -1
        while True:
            line=await aio.wait_for(reader.readline(),7)
            if not line:break
            if len(line)>16384:raise ValueError()
            obj=json.loads(line)
            if 'ping' in obj:
                emit(pong=int(obj['ping']),sent=count,wire=sent_bytes,pending=channel.udp.get_write_buffer_size() if path.bound and not path.tcp else writer.transport.get_write_buffer_size())
                await writer.drain()
            cmd={}
            if obj.get('tcp') and not path.tcp:
                path.tcp=True
                audit('route',sid,'TCP',user=owner)
                emit(route='TCP')
                cmd['idr']=True
            if 'feedback' in obj and time.monotonic()-last>.16:
                loss,rtt,limit,delivered=obj['feedback']
                if not 0<=loss<=100 or not -1<=rtt<=60000:raise ValueError()
                if not 0<=delivered<=1000000:raise ValueError()
                cmd['feedback']=[loss,rtt,cap(limit),delivered]
                if tune is not None and 'client' in obj:
                    cmd['client']=metrics(obj['client'])
                    cmd['queued']=writer.transport.get_write_buffer_size() if path.tcp else channel.udp.get_write_buffer_size()
                last=time.monotonic()
            if negotiated:
                if 'display' in obj and initial:
                    update=display(obj['display'])
                    if update[0]>revision:
                        gap=.55-time.monotonic()+configured
                        if gap>0:await aio.sleep(gap)
                        configured=time.monotonic()
                        revision=update[0]
                        active=admit(owner,update,active)
                        cmd['display']=active
                        if tune is not None:cmd['tune']=flags(obj.get('tune',tune))
                if 'ackVideo' in obj:
                    ack=obj['ackVideo']
                    if type(ack)!=int or not 0<ack<2**32:raise ValueError()
                    cmd['ackVideo']=ack
                if obj.get('codec') in ('h264','hevc'):
                    cmd['codec']=obj['codec']
                    if obj['codec']=='hevc':
                        gap=.6-time.monotonic()+changed
                        if gap>0:await aio.sleep(gap)
                        changed=time.monotonic()
                    if obj['codec']=='h264' and obj.get('fallback') in ('client_slow','client_error','client_missing','client_timeout'):
                        cmd['fallback']=obj['fallback']
            if 'a' in obj:
                if type(obj['a'])!=list or len(obj['a'])>384:raise ValueError()
                cmd['a']=obj['a']
            if obj.get('idr'):cmd['idr']=True
            if cmd:
                sink.write(encode(cmd)+b'\n')
                await sink.drain()
    try:
        raw=await aio.wait_for(reader.readline(),4)
        if len(raw)>1024:raise ValueError()
        obj=json.loads(raw)
        if type(obj)!=dict:raise ValueError()
        addr=writer.get_extra_info('peername')[0]
        try:
            if obj.get('action')=='admin':
                if not access.admin_proof(writer.get_extra_info('ssl_object').getpeercert(True)):
                    raise PermissionError()
                result=await aio.to_thread(access.manage,obj)
                emit(**result)
                await writer.drain()
                return
            if limited(addr):raise PermissionError()
            if obj.get('action')=='enroll':
                result=await aio.to_thread(access.enroll,obj)
                emit(**result)
                await writer.drain()
                return
            if 'action' in obj:raise PermissionError()
            name=obj.get('user')
            if not access.identity(name):raise PermissionError()
            route=routes.get(name)
            proof=access.digest(obj.get('token'),obj.get('secret'))
            legacy=bool(route and hmac.compare_digest(route['digest'],proof))
            session=await aio.to_thread(access.login,name,proof,legacy)
            path_local=route['path'] if route else '/run/rdv3-'+name+'.sock'
        except Exception as exc:
            failed(addr)
            audit('auth',sid,'denied','WARN',reason=type(exc).__name__)
            emit(error='denied',sid=sid)
            await writer.drain()
            return
        audit('auth',sid,'accepted',user=name)
        if not await capacity(name):
            audit("session",sid,"capacity","WARN",user=name)
            emit(error='capacity',sid=sid)
            await writer.drain()
            return
        if name in users:
            audit("session",sid,"busy","WARN",user=name)
            emit(error='busy',sid=sid)
            await writer.drain()
            return
        owner=name
        users.add(name)
        s=writer.get_extra_info('socket')
        s.setsockopt(socket.IPPROTO_TCP,socket.TCP_USER_TIMEOUT,8000)
        path=PathState()
        sessions[path.ticket]=path
        key=secrets.token_hex(30)
        negotiated=obj.get('video')==1
        initial=display(obj['display']) if negotiated and 'display' in obj else None
        tune=flags(obj['tune']) if initial and 'tune' in obj else None
        emit(sid=sid,ticket=path.ticket.decode(),key=key,video=1,displayVersion=1,tuneVersion=1)
        await writer.drain()
        hello=json.loads(await aio.wait_for(reader.readline(),4))
        if hello.get('tcp'):path.tcp=True
        elif path.peer and hmac.compare_digest(hello['bind'].encode(),path.challenge):path.bound=True
        else:raise ValueError()
        if not await aio.to_thread(access.valid,session):raise PermissionError()
        source,sink=await aio.wait_for(aio.open_unix_connection(path_local),3)
        initial=admit(owner,initial)
        sink.write(encode(dict(key=key,cap=cap(obj['cap']),video=negotiated,display=initial,tune=tune,
                               codec='hevc' if negotiated and obj.get('codec')=='hevc' else 'h264'))+b'\n')
        await sink.drain()
        emit(route='TCP' if path.tcp else 'UDP')
        await writer.drain()
        audit("session",sid,"connected",user=name,transport="TCP" if path.tcp else "UDP",screen=initial[1:4] if initial else None)
        tasks=[aio.create_task(output(source)),aio.create_task(control()),aio.create_task(watchdog(session,emit))]
        done,_=await aio.wait(tasks,return_when=aio.FIRST_COMPLETED)
        for task in done:
            if not task.cancelled() and task.exception() is not None:
                problem=task.exception()
                if not isinstance(problem,(aio.IncompleteReadError,ConnectionResetError,BrokenPipeError)):
                    audit("channel",sid,"exception","WARN",reason=type(problem).__name__)
    except Exception as err:
        audit("session",sid,"exception","WARN",reason=type(err).__name__)
    finally:
        if path:sessions.pop(path.ticket,None)
        for t in tasks:t.cancel()
        if tasks:await aio.gather(*tasks,return_exceptions=True)
        if sink:sink.close()
        writer.close()
        if owner:
            reservations.pop(owner,None)
            users.discard(owner)
            audit("session",sid,"end",user=owner,packets=count)
async def main():
    context=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.minimum_version=ssl.TLSVersion.TLSv1_3
    context.load_cert_chain(cfg/'gateway.crt',cfg/'gateway.key')
    context.load_verify_locations(cafile=str(access.ADMIN))
    context.verify_flags|=ssl.VERIFY_X509_PARTIAL_CHAIN
    context.verify_mode=ssl.CERT_OPTIONAL
    context.num_tickets=0
    trans,_=await aio.get_running_loop().create_datagram_endpoint(lambda:channel,local_addr=('0.0.0.0',47830))
    try:
        server=await aio.start_server(client,'0.0.0.0',47830,ssl=context,ssl_handshake_timeout=5,limit=16384)
        audit("service","-","ready",version="1.2.1",port=47830)
        async with server:await server.serve_forever()
    finally:trans.close()
if __name__=='__main__':aio.run(main())
