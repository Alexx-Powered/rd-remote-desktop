"""Authenticated, encrypted one-to-one TCP relay. RDP/NLA remains end-to-end."""
import asyncio as aio, ssl, json, time, secrets, hashlib, hmac, re, datetime as dt
from pathlib import Path
import socket,sys
sys.path.insert(0,'/opt/rdv3/access')
import access
async def watch(session):
    while True:
        await aio.sleep(.5)
        if not await aio.to_thread(access.valid,session):return
CFG=Path('/etc/rdv2')
routes=json.loads((CFG/'routes.json').read_text())
assert {u:r['port'] for u,r in routes.items()}=={'rdusera':3391,'rduserb':3392}
busy=set()
def log(action,**fields):
    print(json.dumps(dict(time=dt.datetime.now(dt.timezone.utc).isoformat(timespec='milliseconds'),event=action,**fields)),flush=True)
async def pump(src,dst,stats,key):
    while chunk:=await src.read(65536):
        stats[key]+=len(chunk)
        dst.write(chunk)
        await dst.drain()
async def client(reader,writer):
    sid=secrets.token_hex(8)
    owner=None; up=None; tasks=[]
    rec={'transport':sid}; counters={'up':0,'down':0}
    started=time.monotonic()
    try:
        raw=await aio.wait_for(reader.readline(),5)
        if len(raw)>1024:raise ValueError()
        req=json.loads(raw)
        if not isinstance(req,dict):raise ValueError()
        name=req.get('user'); attempt=req.get('attempt')
        if not isinstance(name,str) or not isinstance(attempt,str) or not re.fullmatch('[0-9a-f]{16,32}',attempt):raise ValueError()
        rec['attempt']=attempt
        route=routes.get(name)
        token=req.get('token','')
        if not isinstance(token,str):raise ValueError()
        if not route or not hmac.compare_digest(route['digest'],hashlib.sha256(token.encode()).hexdigest()):
            log('gateway_denied',**rec)
            writer.write(b'DENIED\n');await writer.drain();return
        rec['account']=name
        try:session=await aio.to_thread(access.login,name,None,True)
        except Exception:
            log('gateway_disabled',**rec)
            writer.write(b'DENIED\n');await writer.drain();return
        if name in busy:
            log('busy',**rec);writer.write(b'BUSY\n');await writer.drain();return
        busy.add(name);owner=name
        s=writer.get_extra_info('socket')
        s.setsockopt(socket.SOL_SOCKET,socket.SO_KEEPALIVE,1)
        for k,v in [(socket.TCP_KEEPIDLE,4),(socket.TCP_KEEPINTVL,2),(socket.TCP_KEEPCNT,4),(socket.TCP_USER_TIMEOUT,12500)]:
            s.setsockopt(socket.IPPROTO_TCP,k,v)
        ur,up=await aio.wait_for(aio.open_connection('127.0.0.1',route['port']),4)
        log('gateway_ok',**rec)
        writer.write(('OK '+sid+'\n').encode());await writer.drain()
        tasks=[aio.create_task(pump(reader,up,counters,'up')),aio.create_task(pump(ur,writer,counters,'down')),aio.create_task(watch(session))]
        await aio.wait(tasks,return_when=aio.FIRST_COMPLETED)
    except Exception as e:log('gateway_error',code=type(e).__name__,**rec)
    finally:
        for task in tasks:task.cancel()
        if tasks:await aio.gather(*tasks,return_exceptions=True)
        if up:up.close()
        writer.close()
        if owner:
            busy.discard(owner)
            log('closed',ms=int((time.monotonic()-started)*1000),**rec,**counters)
async def main():
    ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version=ssl.TLSVersion.TLSv1_3
    ctx.load_cert_chain(CFG/'gateway.crt',CFG/'gateway.key')
    srv=await aio.start_server(client,'0.0.0.0',47831,ssl=ctx,ssl_handshake_timeout=6,limit=65536)
    log('listen',port=47831)
    async with srv:await srv.serve_forever()
if __name__=='__main__':aio.run(main())
