"""Per-session interactive stream control. Uses 1 s samples, no OS configuration."""
import time
from collections import deque

def read_host():
    try:
        with open('/proc/stat') as f:
            v=list(map(int,f.readline().split()[1:9]))
        with open('/proc/meminfo') as f:
            free=next(int(l.split()[1])//1024 for l in f if l.startswith('MemAvailable:'))
        return sum(v),v[3]+v[4],free
    except (OSError,ValueError,StopIteration,IndexError):
        return 0,0,-1

def levels(w,h):
    # Keep text as sharp as possible. Retain the desktop's aspect and orientation.
    result=[(w,h)]
    for short in (1440,1080,900,720,540,450,360):
        if short>min(result[-1])*.9:continue
        scale=short/min(w,h)
        result.append(tuple(round(v*scale/2)*2 for v in (w,h)))
        if len(result)==4:break
    return result

class AdaptiveStream:
    def __init__(self,w,h,fps,cap,adaptive,flags,clock=time.monotonic,host=read_host):
        self.clock,self.host=clock,host
        self.base=host()
        self.sizes=levels(w,h)
        self.rates=[f for f in (60,45,30,24,15) if f<=fps]
        self.flags=flags
        self.adaptive,self.limit=adaptive,cap
        self.i=self.j=0
        self.target=min(4000,self.budget()) if adaptive else cap
        self.reason='start' if adaptive or flags else 'manual'
        self.history=deque(maxlen=45)
        self.prev=clock()-1
        self.next_change=self.prev+2
        self.freeze=0
        self.last_cut=-100
        self.backoff=0
        self.good=self.bad=self.delay=self.idle=0
        self.busy=0
        self.net_limit=cap
        self.cause=''
        self.failures=0
        self.restored=-100
        self.last_cpu=-1
        self.last_free=-1
        self.samples=0
        self.quiet=0
        self.quiet_time=0.
        self.floor_pressure=0
        self.still=False
        self.just_still=False

    @property
    def mode(self):
        return (*self.sizes[self.i],self.rates[self.j])

    def budget(self):
        # This is a content budget, never an estimate of available wire rate.
        w,h,fps=self.mode
        return min(self.limit,max(1400,round((w*h*fps*.155/1000+450)/100)*100))

    def capacity(self):
        a,b,free=self.host()
        start,idle,_=self.base
        self.base=(a,b,free)
        cpu=max(0,min(100,100*(1-(b-idle)/(a-start)))) if a>start>0 else -1
        self.last_cpu=round(cpu)
        self.last_free=free
        return cpu,free

    def restore_text(self,now,w,h,free,client_low):
        # Restore as many levels as can fit. This is a spatial refresh only:
        # the network's reduced FPS, rate, probe holdoff and caps survive it.
        if not self.i or not self.flags&2:return False
        if client_low or free<0:
            self.reason='client_memory' if client_low else 'server_memory'
            return False
        for idx,(x,y) in enumerate(self.sizes[:self.i]):
            reserve=110+(x*y-w*h)*48/(1024*1024)
            if free<=reserve:continue
            self.i=idx
            self.next_change=now+4
            self.restored=now
            self.bad=self.good=self.floor_pressure=0
            self.reason='text'
            return True
        self.reason='server_memory'
        return False

    def change(self,down,why,now,prefer_size=False,allow_size=True):
        can_size=bool(self.flags&2) and (self.i<len(self.sizes)-1 if down else self.i>0 and allow_size)
        can_time=bool(self.flags&1) and (self.j<len(self.rates)-1 if down else self.j>0)
        if not (can_size or can_time):return False
        # For ordinary pressure spend temporal resolution first, then pixels.
        if can_size and (not can_time or prefer_size or not down):
            self.i+=1 if down else -1
        else:
            self.j+=1 if down else -1
        if down:
            if now-self.restored<9:self.failures=min(3,self.failures+1)
        else:self.restored=now
        self.next_change=now+4
        self.good=self.bad=self.idle=self.floor_pressure=0
        self.reason=why
        if self.adaptive:self.target=min(self.target,self.budget())
        return True

    def update(self,feedback,sample,encode,produced,queued,codec,source_fps=None):
        """Ignore untrusted timing, distinguish an idle screen from overload."""
        now=self.clock()
        if now-self.prev<.72:return False
        if now-self.prev>4:
            self.good=self.bad=self.delay=self.busy=self.idle=0
            self.history.clear()
            self.still=False
            self.quiet=self.quiet_time=self.floor_pressure=0
        elapsed=min(1.1,now-self.prev)
        self.prev=now
        self.samples+=1
        cpu,free=self.capacity()
        loss,rtt,_,wire=feedback
        _,_,decode,paint,drops,decoded,jitter,client_low,hidden=sample
        w,h,fps=self.mode
        period=1000/fps
        # Only fresh capture samples count here, never IDR requests, retries
        # or a receiver that decoded just 1 fps while the source stayed busy.
        activity=max(produced,decoded) if source_fps is None else source_fps
        if not hidden and 0<=activity<=2.2:
            self.quiet+=1
            self.quiet_time+=elapsed
        else:
            self.quiet=self.quiet_time=0
        self.just_still=not self.still and self.quiet>=2 and self.quiet_time>=1.7
        self.still=self.quiet>=2 and self.quiet_time>=1.7
        busy=not self.quiet and (max(activity,produced,decoded)>=5 or
                                max(encode,decode)>150 and max(activity,produced,decoded)>=2)
        # Only compare RTT with recent path samples. High base latency alone
        # is normal on distant paths. Never ramp up on an idle clock/cursor.
        if rtt>0:self.history.append(rtt)
        floor=min(self.history,default=0)
        growing=rtt>0 and rtt>floor+max(36,.42*floor)
        self.delay=self.delay+1 if growing or jitter>32 or queued>max(32768,self.target*18) else 0
        limited=loss>=2 or self.delay>=2
        severe=loss>=6 or self.delay>=3 or queued>max(65536,self.target*45)
        cost=max(encode,decode,paint)
        pressure=busy and cpu>=94 and (encode>.48*period or produced<fps*.78 and wire>self.target*.66)
        self.busy=self.busy+1 if pressure else 0
        low=0<=free<110
        client=busy and not hidden and (decode>.79*period or paint>.92*period or drops>=15)
        server=busy and (encode>.79*period or self.busy>=3)
        # A low user ceiling or a recent bottleneck can leave insufficient
        # bits per moving frame even after the transport has become clean.
        density=.032 if codec=='hevc' else .044
        need=w*h*min(fps,max(decoded,produced))*density/1000
        sparse=busy and wire>.62*self.target and min(self.limit,self.net_limit)<need
        if limited:why='network'
        elif low:why='server_memory'
        elif client_low and not hidden:why='client_memory'
        elif client:why='client_present' if paint>.92*period or drops>=15 else 'client_decode'
        elif server:why='server_encode' if encode>.79*period else 'server_cpu'
        elif sparse:why='bit_budget'
        else:why=''
        self.idle=self.idle+1 if not busy and not hidden and not why else 0
        clean=busy and not hidden and why in ('','bit_budget') and loss<.6 and not self.delay and rtt>0
        self.good=self.good+1 if clean else 0
        self.bad=self.bad+1 if why and why==self.cause else (1 if why else 0)
        self.cause=why
        if not self.flags and not self.adaptive:self.reason='manual'
        elif why:self.reason=why
        elif hidden:self.reason='hidden'
        elif self.idle>=2:self.reason='idle'
        elif self.good>=2:
            self.reason='probing' if (self.i or self.j) or self.net_limit<self.budget() else 'stable'
        if self.adaptive:
            if limited and (busy or wire>120 or queued>32768):
                new=self.target*(.62 if severe else .82)
                if severe and wire>300 and busy:new=min(new,wire*.9)
                self.target=max(600,int(new//50)*50)
                self.net_limit=self.target
                # A fresh capacity drop during a probe calls for extra
                # caution. Consecutive samples of one burst count only once.
                if 3<=now-self.last_cut<25:self.backoff=min(3,self.backoff+1)
                if now-self.last_cut>=25:self.backoff=0
                self.last_cut=now
                self.freeze=now+4+2*self.backoff
            elif clean and now>=self.freeze and self.good%(2+self.backoff)==0:
                if now-self.last_cut>30:self.backoff=0
                step=min(650,max(200,int(self.target*.20)) if not self.backoff else max(120,int(self.target*.10)))
                self.net_limit=min(self.limit,self.net_limit+step)
                if wire>=.48*self.target or self.i or self.j:
                    self.target=min(self.budget(),self.net_limit,self.target+step)
            if why and why not in ('network','bit_budget') and self.bad>=2 and busy:
                self.target=max(600,int(self.target*.9//50)*50)
        # Bad RTT, packet loss and a rate freeze must NOT veto a still frame.
        # Keep low-memory protection and do not upgrade a hidden window.
        if self.still and self.flags&2 and not low and not client_low:
            self.reason='text' if not self.i else 'idle'
            self.bad=self.good=self.floor_pressure=0
            return self.restore_text(now,w,h,free,client_low)
        if self.still and (low or client_low):
            why='server_memory' if low else 'client_memory'
            self.reason=why
        # Even in motion lower FPS before geometry. A network-only reduction
        # is limited to one level, after five bad intervals at the FPS floor.
        at_floor=not self.flags&1 or self.j==len(self.rates)-1
        network=why in ('network','bit_budget')
        exhaust=severe or sparse or self.adaptive and self.target<=700
        self.floor_pressure=self.floor_pressure+1 if busy and at_floor and network and exhaust else 0
        if now<self.next_change or not self.flags:return False
        # HEVC slow-encoder and slow-decoder fallback own the first two
        # overload intervals. Never accidentally force HEVC back on.
        if codec=='hevc' and max(encode,decode)>1.35*period and self.bad<=2:return False
        if why and self.bad>=(4 if why=='bit_budget' else 3 if why=='network' else 2):
            if not busy and not why.endswith('_memory'):return False
            if network and at_floor and (self.i or self.floor_pressure<5):return False
            return self.change(True,why,now,not network and (why.endswith('_memory') or cost>period*1.25))
        if not (self.i or self.j) or now<self.freeze:return False
        if self.good>=45:self.failures=0
        # Only the video pipeline grows on a step up. Keep a base reserve
        # plus 48 bytes per additional pixel for conversion and codec buffers.
        up_w,up_h=self.sizes[max(0,self.i-1)]
        reserve=125+(up_w*up_h-w*h)*48/(1024*1024)
        room=(free<0 or free>reserve) and not client_low
        if not room and not why:self.reason='client_memory' if client_low else 'server_memory'
        if self.good<10+6*self.failures or cpu>=88 or not room:return False
        if self.i:
            next_w,next_h=self.sizes[self.i-1]
            factor=next_w*next_h/(w*h)
            enough=self.net_limit>=min(self.limit,self.budget()*.85*factor)
        else:
            factor=self.rates[self.j-1]/fps
            enough=self.net_limit>=min(self.limit,self.budget()*.8*factor)
        # Do not probe a mode that the configured ceiling cannot sustain.
        if min(self.net_limit,self.limit)<need*factor*1.08:return False
        if not why and cost*factor<period*.78 and drops<5 and enough:
            return self.change(False,'recover',now)
        return False
