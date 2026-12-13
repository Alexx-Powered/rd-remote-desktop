"""Synthetic 1 s samples for the production controller. No desktop or network needed."""
import unittest as ut,sys,time,math,random
from pathlib import Path
root=Path(__file__).resolve().parents[1]/'Server'
sys.path.insert(0,str(root))
from adaptive_v1 import AdaptiveStream,levels
source=(root/'relay.py').read_text(encoding='utf8')
exec(source[source.index('def cap(v):'):source.index('class PathState:')])

class Sim:
    def __init__(self,flags=3,auto=True,fps=30,cap=8000):
        self.t=0
        self.cpu=30
        self.free=700
        self.idle=0
        self.a=AdaptiveStream(1280,720,fps,cap,auto,flags,lambda:self.t,self.host)
        self.steps=[]
    def host(self):
        self.idle+=100-self.cpu
        return 100*(self.t+1),self.idle,self.free
    def run(self,n=1,loss=0,rtt=32,rate=3100,dec=3,paint=2,drop=0,fps=25,jitter=2,low=0,hidden=0,enc=4,q=0,codec='h264',source=None):
        for _ in range(n):
            self.t+=1
            args=metrics([0,99,dec,paint,drop,fps,jitter,low,hidden])
            if self.a.update([loss,rtt,self.a.limit,rate],args,enc,fps,q,codec,source):
                self.steps.append((self.t,*self.a.mode,self.a.target,self.a.reason))
        return self.a

class Policy(ut.TestCase):
    def test_network_first(self):
        s=Sim()
        a=s.run(1,loss=9)
        self.assertLess(a.target,3800)
        self.assertFalse(s.steps)
        s.run(6,loss=9)
        self.assertEqual(s.steps[0][3],24)
        self.assertEqual(s.steps[1][1:4],(1280,720,15))
        s.run(4,loss=9)
        self.assertEqual(s.a.mode,(1280,720,15))
        s.run(15,loss=9)
        self.assertEqual(s.a.mode,(960,540,15))
        self.assertTrue(all(y[0]-x[0]>=4 for x,y in zip(s.steps,s.steps[1:])))
    def test_slow_and_measured_recovery(self):
        s=Sim()
        a=s.run(2,dec=60)
        self.assertEqual(a.mode,(960,540,30))
        self.assertEqual(a.reason,'client_decode')
        s.run(9)
        self.assertEqual(len(s.steps),1)
        s.run(1)
        self.assertEqual(a.mode,(1280,720,30))
        s.run(2,dec=60)
        s.run(2,dec=60)
        s.run(11)
        self.assertEqual(a.mode[1],540)
    def test_draw_and_decode_distinct(self):
        for kw in [dict(paint=46),dict(drop=30)]:
            s=Sim()
            self.assertEqual(s.run(3,**kw).reason,'client_present')
            self.assertEqual(len(s.steps),1)
    def test_server_compute(self):
        s=Sim()
        self.assertEqual(s.run(2,enc=28).mode,(1280,720,24))
        self.assertEqual(s.a.reason,'server_encode')
        s=Sim();s.cpu=99
        self.assertEqual(s.run(5,enc=22).reason,'server_cpu')
        self.assertTrue(s.steps)
    def test_hevc_gets_fallback_first(self):
        s=Sim();s.run(2,codec='hevc',enc=80)
        self.assertFalse(s.steps)
    def test_idle_and_sparse_idr(self):
        s=Sim()
        rate=s.a.target
        s.run(30,fps=1,rate=100,enc=140,dec=200,paint=48,drop=50)
        self.assertFalse(s.steps)
        self.assertEqual(s.a.target,rate)
        s.run(2,dec=55)
        s.run(8,fps=0,rate=0)
        self.assertEqual(s.a.mode,(1280,720,30))
        self.assertEqual(s.a.reason,'text')
    def test_client_minimized(self):
        s=Sim();s.run(20,hidden=1,paint=80,drop=75)
        self.assertFalse(s.steps)
    def test_slow_baseline_and_burst(self):
        s=Sim();s.run(10,rtt=220)
        self.assertFalse(s.steps)
        s.run(1,rtt=330)
        s.run(2,rtt=225)
        self.assertFalse(s.steps)
        self.assertEqual(s.run(5,rtt=350).reason,'network')
        self.assertTrue(s.steps)
    def test_backlog_and_jitter(self):
        for kw in [dict(q=300000),dict(jitter=50)]:
            s=Sim()
            self.assertEqual(s.run(4,**kw).reason,'network')
            self.assertTrue(s.steps)
    def test_budget_does_not_bounce(self):
        s=Sim(cap=1000,fps=60);a=s.run(45,rate=950,fps=60)
        self.assertLess(a.mode[2],60)
        self.assertTrue(all(x[-1]=='bit_budget' for x in s.steps))
        self.assertLessEqual(a.target,1000)
    def test_memory(self):
        s=Sim();s.free=92
        self.assertEqual(s.run(2).mode,(960,540,30))
        self.assertEqual(s.a.reason,'server_memory')
        s=Sim();self.assertEqual(s.run(2,low=1).reason,'client_memory')
    def test_pinned_settings(self):
        for mask in range(4):
            for adaptive in [False,True]:
                s=Sim(mask,adaptive,fps=45,cap=6000)
                a=s.run(28,loss=10)
                if not adaptive:self.assertEqual(a.target,6000)
                if not mask&1:self.assertEqual(a.mode[2],45)
                if not mask&2:self.assertEqual(a.mode[:2],(1280,720))
                if adaptive:self.assertLess(a.target,6000)
    def test_stale_and_invalid(self):
        for n,v in enumerate([-1,2**32,math.inf,math.nan,120,-1,70000,True,2]):
            x=[0,100,4,4,0,30,2,0,0];x[n]=v
            with self.assertRaises(ValueError):metrics(x)
        for v in (-1,4,'3',False,None):
            with self.assertRaises(ValueError):flags(v)
        s=Sim();s.run(1,enc=29);s.t+=7;s.run(1,enc=29)
        self.assertFalse(s.steps)
    def test_recovery_time_and_new_congestion(self):
        s=Sim()
        s.a=AdaptiveStream(1024,576,30,6000,True,3,lambda:s.t,s.host)
        s.run(2,dec=62,rate=2200,fps=24)
        s.run(11,rate=2200,fps=24)
        s.run(4,loss=3.5,rate=2200,fps=24)
        self.assertEqual(s.a.mode[2],24)
        last=s.t
        for _ in range(20):
            s.run(rate=2200,fps=24)
            if s.a.mode[2]==30:break
        self.assertLessEqual(s.t-last,16)
        s.run(1,loss=6,rate=1900)
        self.assertEqual(s.a.backoff,1)
        rate=s.a.target
        s.run(5)
        self.assertEqual(s.a.target,rate)
    def test_no_unsafe_upshift(self):
        s=Sim();s.run(2,dec=62)
        s.free=125;s.run(18)
        self.assertEqual(s.a.reason,'server_memory')
        self.assertEqual(s.a.mode,(960,540,30))
        s.free=500;s.run()
        self.assertEqual(s.a.mode,(1280,720,30))
    def test_one_fps_under_continuous_loss(self):
        s=Sim();a=s.run(16,loss=12,rtt=260,jitter=56,rate=310)
        self.assertEqual(a.mode,(960,540,15))
        self.assertEqual(a.target,600)
        s.run(1,loss=12,rtt=260,jitter=56,rate=310,fps=1)
        self.assertEqual(a.mode[0],960)
        s.run(1,loss=12,rtt=260,jitter=56,rate=310,fps=1)
        self.assertEqual(a.mode,(1280,720,15))
        self.assertTrue(a.still and a.just_still and a.freeze>s.t)
        s.run(10,loss=12,rtt=260,jitter=56,rate=310,fps=1)
        self.assertEqual(a.target,600)
        self.assertEqual(a.reason,'text')
        self.assertEqual(len(s.steps),4)
    def test_network_cannot_fake_stillness(self):
        s=Sim();a=s.run(14,loss=20)
        s.run(12,loss=20,fps=1,source=30)
        self.assertFalse(a.still)
        self.assertEqual(a.mode,(960,540,15))
        s.run(2,loss=20,fps=5,source=0)
        self.assertTrue(a.still)
        self.assertEqual(a.mode,(1280,720,15))
    def test_no_pixels_when_fps_locked_off(self):
        s=Sim(flags=2);a=s.run(12,loss=10)
        self.assertEqual(a.mode,(960,540,30))
        s.run(2,loss=10,fps=0)
        self.assertEqual(a.mode,(1280,720,30))
        s=Sim(flags=1);a=s.run(40,loss=17)
        self.assertEqual(a.mode,(1280,720,15))
    def test_text_with_memory_guard(self):
        s=Sim();a=s.run(14,loss=15)
        s.free=115;s.run(5,fps=1,loss=20)
        self.assertEqual(a.mode,(960,540,15))
        self.assertEqual(a.reason,'server_memory')
        s.free=300;s.run(3,fps=1,loss=20,hidden=1)
        self.assertEqual(a.mode,(960,540,15))
        s.run(2,fps=1,loss=20)
        self.assertEqual(a.mode,(1280,720,15))
    def test_very_slow_motion_two_gaps(self):
        s=Sim();a=s.run(14,loss=10)
        for _ in range(8):
            s.run(fps=0,loss=10);s.run(fps=24,loss=10)
        self.assertFalse(a.still)
        self.assertEqual(a.mode,(960,540,15))
    def test_multilevel_native_restore(self):
        s=Sim();a=s.run(12,dec=80)
        self.assertLess(a.mode[0],960)
        s.run(2,fps=1,loss=7,rate=100)
        self.assertEqual(a.mode[:2],(1280,720))
    def test_shapes(self):
        for w,h in ((1366,768),(1024,768),(3440,1080),(1080,1920),(320,4096),(2560,1600)):
            for x,y in levels(w,h):
                self.assertGreaterEqual(min(x,y),320)
                self.assertTrue(x%2==0 and y%2==0 and x<=w and y<=h)
                self.assertLess(abs(x/y*h/w-1),.005)
    def test_random_limits(self):
        rng=random.Random(221)
        for mask in range(4):
            for f in (15,24,30,45,60):
                s=Sim(mask,True,f,2000)
                for i in range(300):
                    a=s.run(loss=rng.choice([0,0,0,12]),fps=rng.choice([1,12,30]),dec=rng.randrange(50))
                    self.assertTrue(600<=a.target<=2000 and 15<=a.mode[2]<=f)
                    self.assertTrue(a.mode[0]<=1280 and a.mode[1]<=720)
                for x,y in zip(s.steps,s.steps[1:]):
                    if y[0]-x[0]<4:
                        self.assertEqual(y[-1],'text')
                        self.assertTrue(y[1]>x[1] and y[3]==x[3] and y[0]-x[0]>=2)

if __name__=='__main__':ut.main(verbosity=2)
