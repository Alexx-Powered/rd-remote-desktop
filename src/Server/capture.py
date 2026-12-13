"""Single-login media worker. All D-Bus calls use this login's session bus."""
import time, gi, os, secrets, stat
from collections import deque
import sys
sys.path.insert(0,os.path.dirname(os.path.realpath(__file__)))
from adaptive_v1 import AdaptiveStream
gi.require_version("Gst","1.0")
gi.require_version("GstVideo","1.0")
from gi.repository import Gio,GLib,Gst,GstVideo
Gst.init(None)
RD='org.gnome.Mutter.RemoteDesktop'
SC='org.gnome.Mutter.ScreenCast'
DC='org.gnome.Mutter.DisplayConfig'
V=GLib.Variant
def path(api):return '/'+api.replace('.','/')

class Capture:
    rd=pipe=None
    def __init__(self):
        self.bus=Gio.bus_get_sync(Gio.BusType.SESSION,None)
        self.held=set()
        self.used=set()
        self.video=self.latest=None
        self.probes=[]
        self.last_idr=0
    def call(self,api,obj,iface,method,args=None):
        v=self.bus.call_sync(api,obj,iface,method,args,None,Gio.DBusCallFlags.NONE,3000,None)
        return v.unpack()
    def start(self,key,rate,negotiated,codec,mode):
        self.source_frames=0
        self.last_source=0.
        self.source_sample=time.monotonic()
        self.width,self.height,self.fps=mode
        self.out_w,self.out_h,self.refresh=mode
        self.next_frame=0.0
        self.waiting=False
        self.checked=False
        until=time.monotonic()+1.3
        while self.call(DC,path(DC),DC,'GetCurrentState')[2]:
            if time.monotonic()>=until:raise RuntimeError('display occupied')
            time.sleep(.04)
        self.rd,=self.call(RD,path(RD),RD,'CreateSession')
        sid,=self.call(RD,self.rd,'org.freedesktop.DBus.Properties','Get',V('(ss)',(RD+'.Session','SessionId')))
        sc,=self.call(SC,path(SC),SC,'CreateSession',V('(a{sv})',({'remote-desktop-session-id':V('s',sid)},)))
        self.stream,=self.call(SC,sc,SC+'.Session','RecordVirtual',V('(a{sv})',({'cursor-mode':V('u',0)},)))
        nodes=[]
        sub=self.bus.signal_subscribe(SC,SC+'.Stream','PipeWireStreamAdded',self.stream,None,
            Gio.DBusSignalFlags.NONE,lambda c,s,p,i,m,a:nodes.append(a.unpack()[0]))
        try:
            self.call(RD,self.rd,RD+'.Session','Start')
            t=time.monotonic()
            while not nodes:
                if time.monotonic()-t>3:raise TimeoutError('no capture node')
                GLib.MainContext.default().iteration(False)
                time.sleep(.003)
        finally:self.bus.signal_unsubscribe(sub)
        # Mutter 49.4 creates a virtual keyboard lazily. KEY_RESERVED instantiates
        # the device, and the native seat filters it out before routing events to apps.
        self.call(RD,self.rd,RD+'.Session','NotifyKeyboardKeycode',V('(ub)',(0,True)))
        self.call(RD,self.rd,RD+'.Session','NotifyPointerMotionRelative',V('(dd)',(0.,0.)))
        self.pipe=Gst.parse_launch(f'pipewiresrc name=raw path={nodes[0]} do-timestamp=true always-copy=true ! '
            f'video/x-raw,width={self.width},height={self.height},format=BGRx,max-framerate={self.fps}/1 ! '
            'queue max-size-buffers=1 leaky=downstream ! '
            'appsink name=frames sync=false max-buffers=1 drop=true')
        self.raw=self.pipe.get_by_name('frames')
        self.events=self.pipe.get_bus()
        if self.pipe.set_state(Gst.State.PLAYING)==Gst.StateChangeReturn.FAILURE:
            raise RuntimeError('capture start failed')
        self.negotiated=negotiated
        self.key=key
        self.select(codec,rate)

    def stop_video(self):
        if self.video is not None:
            self.video.set_state(Gst.State.NULL)
            if self.probes:
                for pad,token in self.probes:pad.remove_probe(token)
        self.probes=[]
        self.video=self.feed=self.sink=self.enc=None

    def select(self,codec,rate,why=''):
        # Each reconfiguration gets a fresh SSRC. Never reuse an SRTP
        # sequence-number space under the same master key.
        self.stop_video()
        self.codec=codec
        self.fallback=why
        self.ssrc=secrets.randbelow(0xfffffffe)+1
        while self.ssrc in self.used:self.ssrc=secrets.randbelow(0xfffffffe)+1
        self.used.add(self.ssrc)
        self.ready=not self.negotiated
        self.since=time.monotonic()
        self.first_push=self.last_encoded=self.started_frame=0.
        self.times=deque(maxlen=256)
        self.window=self.since
        self.slow=0
        self.mean=-1
        self.nominal=self.fps
        self.repair_bytes=0
        self.repair_until=0.
        self.restore_pending=0
        self.restore_loss=0
        self.restore_next=0.
        self.text_refills=0
        self.frames_sent=self.measured=0
        self.measure_start=self.since
        self.delay=0
        if not why:self.failed_ms=-1
        hevc=codec=='hevc'
        if hevc:
            encoder=(f'x265enc name=encode bitrate={rate} '
                'tune=zerolatency speed-preset=ultrafast key-int-max=48 '
                'option-string=pools=none:frame-threads=1:bframes=0:rc-lookahead=0:repeat-headers=1 ! '
                'video/x-h265,profile=main,alignment=au,stream-format=byte-stream ! rtph265pay pt=98 ')
        else:
            encoder=(f'x264enc name=encode bitrate={rate} '
                'tune=zerolatency speed-preset=ultrafast key-int-max=48 '
                'threads=2 bframes=0 vbv-buf-capacity=110 byte-stream=true ! '
                'video/x-h264,profile=constrained-baseline,alignment=au,stream-format=byte-stream ! rtph264pay pt=96 ')
        try:
            # Pace first. Scale only outgoing frames and leave the virtual screen
            # and its absolute input coordinate system in place.
            scale=''
            if (self.out_w,self.out_h)!=(self.width,self.height):
                scale=('videoscale method=bilinear add-borders=false ! '
                       f'video/x-raw,width={self.out_w},height={self.out_h},pixel-aspect-ratio=1/1 ! ')
            self.video=Gst.parse_launch(
                'appsrc name=feed is-live=true format=time do-timestamp=true max-buffers=1 leaky-type=downstream '
                f'caps=video/x-raw,format=BGRx,width={self.width},height={self.height},framerate={self.fps}/1,pixel-aspect-ratio=1/1 ! '
                'identity name=cost silent=true ! '+scale+'videoconvert ! video/x-raw,format=I420 ! '+encoder+
                f'ssrc={self.ssrc} config-interval=-1 mtu=1140 ! srtpenc name=protect ! '
                'appsink name=out sync=false max-buffers=128')
            self.video.get_by_name('protect').props.key=Gst.Buffer.new_wrapped(self.key)
            self.feed=self.video.get_by_name('feed')
            self.enc=self.video.get_by_name('encode')
            self.cost=self.video.get_by_name('cost')
            self.sink=self.video.get_by_name('out')
            self.bus_video=self.video.get_bus()
            for element,padname,callback in [(self.cost,'sink',self.before_encode),(self.enc,'src',self.after_encode)]:
                pad=element.get_static_pad(padname)
                self.probes.append((pad,pad.add_probe(Gst.PadProbeType.BUFFER,callback)))
            if self.video.set_state(Gst.State.PLAYING)==Gst.StateChangeReturn.FAILURE:
                raise RuntimeError('encoder start failed')
        except (GLib.Error,RuntimeError,TypeError) as exc:
            if not hevc:raise
            print('HEVC unavailable:',type(exc).__name__,flush=True)
            self.select('h264',rate,'server_error')

    # The two encoders use zero lookahead, no B frames and no frame
    # parallelism. Measure synchronous work, excluding capture cadence.
    def before_encode(self,pad,info):
        self.started_frame=time.monotonic()
        return Gst.PadProbeReturn.OK
    def after_encode(self,pad,info):
        t=time.monotonic()
        self.last_encoded=t
        self.frames_sent+=1
        if self.started_frame and self.frames_sent>2:
            self.times.append((t-self.started_frame)*1000)
        self.started_frame=0.
        return Gst.PadProbeReturn.OK

    def push(self):
        if not self.ready or self.latest is None:return
        buf=self.latest.copy()
        buf.pts=buf.dts=Gst.CLOCK_TIME_NONE
        buf.duration=Gst.SECOND//self.nominal
        if not self.first_push:self.first_push=time.monotonic()
        if self.feed.emit('push-buffer',buf)!=Gst.FlowReturn.OK:
            raise RuntimeError('encoder input ended')

    def ack(self,ssrc):
        if self.ready or ssrc!=self.ssrc:return
        self.ready=True
        self.window=time.monotonic()
        self.push()

    def pump(self):
        sample=self.raw.emit('try-pull-sample',0)
        if sample:
            if not self.checked:
                caps=sample.get_caps().get_structure(0)
                if (caps.get_value('width'),caps.get_value('height'))!=(self.width,self.height):
                    raise RuntimeError('unexpected virtual output size')
                self.checked=True
            arrival=time.monotonic()
            if self.nominal!=self.fps and arrival-self.last_source<.45:
                self.text_budget(False,0)
                self.restore_pending=self.text_refills=0
            self.last_source=arrival
            self.source_frames+=1
            self.latest=sample.get_buffer()
            self.waiting=True
        now=time.monotonic()
        if self.waiting and now>=self.next_frame:
            self.waiting=False
            self.next_frame=max(now,self.next_frame+1/self.fps)
            if self.next_frame==now:self.next_frame=now+1/self.fps
            self.push()

    def check(self):
        err=self.events.pop_filtered(Gst.MessageType.ERROR|Gst.MessageType.EOS)
        if err:
            if err.type==Gst.MessageType.ERROR:raise RuntimeError(err.parse_error()[0].message)
            raise EOFError('end capture')
        t=time.monotonic()
        if not self.ready and t-self.since>5:raise TimeoutError('video acknowledgement')
        if self.bus_video.pop_filtered(Gst.MessageType.ERROR|Gst.MessageType.EOS):
            if self.codec=='hevc':return 'server_error'
            raise RuntimeError('H.264 encoder ended')
        if self.codec=='hevc':
            # Test-only delay: local root-owned short-lived marker for this
            # worker UID. There is deliberately no network command for it.
            try:
                st=os.stat('/run/rdv3-hevc-delay-'+str(os.getuid()),follow_symlinks=False)
                active=st.st_uid==0 and stat.S_ISREG(st.st_mode) and 0<=time.time()-st.st_mtime<90
            except OSError:active=False
            delay=95000 if active else 0
            if delay!=self.delay:
                self.cost.props.sleep_time=delay
                self.delay=delay
            if self.first_push and not self.last_encoded and t-self.first_push>2.5:return 'server_timeout'
            if self.started_frame and t-self.started_frame>2.5:return 'server_timeout'
        if t-self.window>=1:
            self.window=t
            values=[self.times.popleft() for _ in range(len(self.times))]
            self.mean=round(sum(values)/len(values),2) if values else -1
            # One isolated expensive IDR or a low static desktop FPS is not
            # evidence of sustained overload. Require two busy windows.
            deadline=1000/self.fps
            over=len(values)>=4 and self.mean>deadline*1.35 and sum(v>deadline*1.2 for v in values)*2>=len(values)
            very_slow=bool(values) and min(values)>200
            self.slow=self.slow+1 if over or very_slow else 0
            if self.codec=='hevc' and self.slow>=2:
                self.failed_ms=self.mean
                return 'server_slow'

    def capture_fps(self):
        # Count only fresh PipeWire buffers, independent of video pacing,
        # decoder backpressure and forced keyframes.
        t=time.monotonic()
        fps=self.source_frames/max(.5,t-self.source_sample)
        self.source_frames=0
        self.source_sample=t
        return fps

    def text_budget(self,enable,rate):
        # x264's nominal framerate and very short interactive VBV otherwise
        # starve an isolated IDR. Keep the same kbit/s target and SRTP stream.
        if self.codec!='h264':return False
        nominal=self.fps
        if enable and rate<self.out_w*self.out_h*self.fps*.105/1000:
            nominal=min(self.fps,max(2,(rate+299)//300))
        if self.nominal==nominal:return False
        self.nominal=nominal
        self.enc.props.vbv_buf_capacity=min(600,max(110,450000//rate)) if nominal!=self.fps else 110
        self.feed.props.caps=Gst.Caps.from_string(
            f'video/x-raw,format=BGRx,width={self.width},height={self.height},'
            f'framerate={nominal}/1,pixel-aspect-ratio=1/1')
        return True

    def restore_feedback(self,control,received,queued,new_video=False,loss=0):
        # The encoder ACK already pushes the newest *native* raw buffer.
        # If that IDR was lost and no fresh screen damage is coming, issue
        # a bounded retry. Never spin on a motionless screen or a full queue.
        now=time.monotonic()
        if not control.still or control.reason!='text':
            self.restore_pending=self.text_refills=0
            self.text_budget(False,0)
            return
        if new_video:
            # A completely lost IDR can yield zero received packets and
            # therefore zero measurable sequence gaps on the new SSRC.
            self.restore_loss=loss
            self.text_budget(True,control.target)
            self.restore_pending=3
            self.restore_next=now+.85
            self.text_refills=2
            return
        if control.just_still and queued<=32768:
            self.text_refills=2
            if self.text_budget(True,control.target):
                self.restore_loss=loss
                self.restore_pending=3
                self.restore_next=now+.85
                self.push()
                return
        if received>0 and self.restore_pending:
            self.restore_pending=0
            self.restore_next=0.
        if queued>32768 or now<self.restore_next or not self.ready:return
        if self.restore_pending:
            if now-self.last_idr<.85:return
            # One bounded redundant keyframe only after a failed retry.
            # Repeat the identical protected packet, never re-encrypt a
            # sequence number. Suppress redundancy behind a send backlog.
            if self.restore_pending==2 and max(loss,self.restore_loss)>=5 and queued==0 and control.adaptive:
                self.repair_bytes=min(48000,control.target*80)
                self.repair_until=now+.35
            self.restore_pending-=1
            self.restore_next=now+(1 if self.restore_pending>1 else 2)
            self.idr()
        elif self.text_refills and now-self.last_encoded>.88:
            self.text_refills-=1
            self.restore_next=now+.9
            self.push()

    def transmit(self,pkt,send):
        send(pkt)
        if self.repair_bytes:
            if time.monotonic()<=self.repair_until and len(pkt)<=self.repair_bytes:
                self.repair_bytes-=len(pkt)
                send(pkt)
            else:self.repair_bytes=0
            if pkt[1]&128:self.repair_bytes=0

    def encoded_fps(self):
        now=time.monotonic()
        result=(self.frames_sent-self.measured)/max(.5,now-self.measure_start)
        self.measured=self.frames_sent
        self.measure_start=now
        return result

    def pull(self,ns=0):
        sample=self.sink.emit('try-pull-sample',ns)
        if sample:
            buf=sample.get_buffer()
            return buf.extract_dup(0,buf.get_size())
    def idr(self):
        t=time.monotonic()
        if t-self.last_idr<.18:return
        self.last_idr=t
        evt=GstVideo.video_event_new_upstream_force_key_unit(Gst.CLOCK_TIME_NONE,True,0)
        self.enc.get_static_pad('src').send_event(evt)
        self.push()
    def close(self):
        self.stop_video()
        if self.pipe:self.pipe.set_state(Gst.State.NULL)
        if self.rd:
            try:
                for method,fmt,key in self.held:
                    self.call(RD,self.rd,RD+'.Session',method,V(fmt,(key,False)))
            finally:self.call(RD,self.rd,RD+'.Session','Stop')

    def input(self,kind,f,x,y):
        if not all(type(i)==int and -65535<=i<=65535 for i in (f,x,y)):raise ValueError()
        if kind in ('k','u'):
            pressed=not f&0x8000
            if kind=='k':
                method='NotifyKeyboardKeycode'
                special={28:96,29:97,53:98,55:99,56:100,71:102,72:103,73:104,75:105,77:106,
                         79:107,80:108,81:109,82:110,83:111,91:125,92:126,93:127}
                key=special.get(x,0) if f&0x100 else x
                if not 0<key<=127:return
            else:
                if not 32<=x<=126:return
                key=x
                method='NotifyKeyboardKeysym'
            fmt='(ub)'
        elif kind=='m' and f==0x800:
            if 0<=x<self.width and 0<=y<self.height:
                self.call(RD,self.rd,RD+'.Session','NotifyPointerMotionAbsolute',V('(sdd)',(self.stream,x,y)))
            return
        elif kind=='m' and f&0x600:
            wheel=(f&255)-(f&256)
            axis=1 if f&0x400 else 0
            self.wheels[axis]+=wheel if axis else -wheel
            steps=int(self.wheels[axis]/120)
            if steps:
                self.wheels[axis]-=steps*120
                self.call(RD,self.rd,RD+'.Session','NotifyPointerAxisDiscrete',V('(ui)',(axis,steps)))
            return
        elif kind in ('m','x'):
            pressed=bool(f&0x8000)
            key=({1:275,2:276} if kind=='x' else {4096:272,8192:273,16384:274}).get(f&0x7fff)
            if not key:return
            method='NotifyPointerButton'
            fmt='(ib)'
        else:return
        item=(method,fmt,key)
        if pressed:
            if item in self.held:return
            self.held.add(item)
        else:self.held.discard(item)
        self.call(RD,self.rd,RD+'.Session',method,V(fmt,(key,pressed)))

class Rate:
    """AIMD. One independent instance per authenticated worker."""
    def __init__(self,limit,adaptive=True):
        self.adaptive=adaptive
        self.limit=limit
        self.target=min(4000,limit) if adaptive else limit
        self.minimum=None
        self.stable=0
        self.slow=0
        self.cautious=0
        self.ceiling=32000
        self.reason='start' if adaptive else 'manual'
    def configure(self,limit,adaptive):
        if self.adaptive!=adaptive:
            self.__init__(limit,adaptive)
        else:
            self.limit=limit
            self.target=min(limit,self.target) if adaptive else limit
            self.reason='cap' if adaptive else 'manual'
    def adapt(self,loss,rtt,limit,delivered):
        if not self.adaptive:return self.limit
        if rtt>0:self.minimum=min(self.minimum or rtt,rtt)
        self.slow=self.slow+1 if rtt>max(110,(self.minimum or rtt)+65) else 0
        if loss>=2 or self.slow>=2:
            self.reason='loss' if loss>=2 else 'delay'
            candidate=self.target*(.60 if loss>=6 else .80)
            if loss>=6 and delivered>0:
                candidate=min(candidate,.82*delivered)
                # Keep headroom when probing a bottleneck again, even if the
                # receiver has been loss-free at the lower setting for seconds.
                observed=max(900,int(min(self.target*.88,delivered*.90)//50)*50)
                self.ceiling=min(self.ceiling,observed) if self.cautious else observed
            self.target=max(800,int(candidate//50)*50)
            self.cautious=20
            self.stable=0
            self.slow=0
        elif loss<.6 and not self.slow:
            self.stable+=1
            if self.cautious:self.cautious-=1
            if not self.cautious:self.ceiling=32000
            if self.stable>=3 and self.target<limit:
                step=200 if self.cautious else 500
                if self.cautious and self.target>=self.ceiling:
                    step=50
                self.target+=step
                self.reason='recover'
                self.stable=0
        else:self.stable=0
        if self.target>=limit:
            self.target=limit
            self.reason='cap'
        return self.target

def serve():
    import socket,select,struct,json
    sock=socket.socket(fileno=0)
    sock.settimeout(3)
    def send(data):sock.sendall(struct.pack('!H',len(data))+data)
    def info():
        send(json.dumps(dict(target=c.enc.props.bitrate,reason=abr.reason,codec=c.codec,
            display=[rev,c.width,c.height,c.fps,abr.limit,abr.adaptive],
            stream=[c.out_w,c.out_h,flags,abr.reason] if flags is not None else None,
            ssrc=c.ssrc,fallback=c.fallback,encoderMs=c.mean,failedEncoderMs=c.failed_ms,
            testEncoderDelayMs=c.delay//1000)).encode())
    init=sock.makefile('rb',buffering=0).readline(1024)
    obj=json.loads(init)
    key=bytes.fromhex(obj['key'])
    assert len(key)==30
    prefs=obj.get('display')
    rev,w,h,fps,limit,adaptive,desired=prefs or [0,1280,720,30,obj['cap'],True,obj.get('codec','h264')]
    flags=obj.get('tune') if prefs else None
    def controller():
        if flags is None:return Rate(limit,adaptive)
        return AdaptiveStream(w,h,fps,limit,adaptive,flags)
    abr=controller()
    c=Capture()
    c.wheels=[0,0]
    try:
        c.start(key,abr.target,obj.get('video',False),desired,(w,h,fps))
        info()
        pending=b''
        last=time.monotonic()
        while True:
            if select.select([sock],[],[],0)[0]:
                data=sock.recv(32768)
                if not data:break
                pending+=data
                while b'\n' in pending:
                    line,pending=pending.split(b'\n',1)
                    msg=json.loads(line)
                    for ev in msg.get('a',[]):c.input(*ev)
                    if 'display' in msg:
                        rev,w,h,fps,limit,adaptive,requested=msg['display']
                        if flags is None:abr.configure(limit,adaptive)
                        else:
                            flags=msg['tune']
                            abr=controller()
                        if (w,h)!=(c.width,c.height) or fps>c.refresh:
                            # Keep TLS, identity, and the user's running GNOME session. Only
                            # the worker-owned Mutter virtual output is rebound.
                            seen=c.used
                            c.close()
                            c=Capture()
                            c.used=seen
                            c.wheels=[0,0]
                            c.start(key,abr.target,True,requested,(w,h,fps))
                        elif requested!=c.codec or (w,h,fps)!=(c.out_w,c.out_h,c.fps):
                            c.out_w,c.out_h,c.fps=w,h,fps
                            c.select(requested,abr.target)
                        elif c.enc.props.bitrate!=abr.target:
                            c.enc.props.bitrate=abr.target
                        info()
                    if 'codec' in msg:
                        if msg['codec']!=c.codec:
                            c.select(msg['codec'],abr.target,msg.get('fallback',''))
                        elif 'fallback' not in msg:c.fallback=''
                        info()
                    if 'ackVideo' in msg:c.ack(msg['ackVideo'])
                    if 'feedback' in msg:
                        loss,rtt,current_limit,delivered=msg['feedback']
                        if flags is None:
                            abr.adapt(loss,rtt,abr.limit if prefs else current_limit,delivered)
                        else:
                            sample=msg.get('client')
                            if c.ready and sample and sample[:2]==[rev,c.ssrc]:
                                changed=abr.update(msg['feedback'],sample,c.mean,c.encoded_fps(),msg['queued'],c.codec,c.capture_fps())
                                if changed:
                                    c.out_w,c.out_h,c.fps=abr.mode
                                    c.next_frame=0.
                                    c.select(c.codec,abr.target,c.fallback)
                                c.restore_feedback(abr,sample[5],msg['queued'],changed,loss)
                        if c.enc.props.bitrate!=abr.target:c.enc.props.bitrate=abr.target
                        info()
                    if msg.get('idr'):c.idr()
                if len(pending)>16384:break
            try:c.pump()
            except RuntimeError:
                if c.codec!='hevc':raise
                c.select('h264',abr.target,'server_error')
                info()
            pkt=c.pull(2500000)
            for _ in range(256):
                if not pkt:break
                c.transmit(pkt,send)
                pkt=None if _==255 else c.pull()
            if time.monotonic()-last>.25:
                last=time.monotonic()
                why=c.check()
                if why:
                    c.select('h264',abr.target,why)
                    info()
                elif c.negotiated:info()
    finally:c.close()
if __name__=='__main__':serve()
