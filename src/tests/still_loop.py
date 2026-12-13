"""Offline sender. Pair with the Windows StillLoop test decoder. No sockets or logins."""
import os,time,struct,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'Server'))
from capture import Capture,Gst
from adaptive_v1 import AdaptiveStream
folder=Path('work/windows/still')
picture=(folder/'source.bgrx').read_bytes()
assert len(picture)==1280*720*4

def exercise(codec):
    burst='--burst' in sys.argv
    now=0
    policy=AdaptiveStream(1280,720,30,6000,True,3,lambda:now,lambda:(1000+100*now,500+67*now,512))
    def sample(rate,decoded):
        nonlocal now
        now+=1
        return policy.update([12,280,6000,310],[0,1,3,3,0,decoded,56,0,0],5,rate,0,codec,rate)
    for i in range(16):sample(24,24)
    assert policy.mode==(960,540,15) and policy.target==600
    c=Capture.__new__(Capture)
    c.used=set();c.video=None;c.negotiated=True;c.key=os.urandom(30)
    c.width,c.height=1280,720
    c.latest=Gst.Buffer.new_wrapped(picture)
    c.held=set();c.last_idr=0
    def select():
        c.out_w,c.out_h,c.fps=policy.mode
        c.select(codec,policy.target)
        assert c.codec==codec
    def flush(fp,step,lose=False):
        packets=[]
        end=time.monotonic()+2
        while time.monotonic()<end:
            packet=c.pull(10000000)
            if packet:
                c.transmit(packet,packets.append)
                if packet[1]&128:break
        assert packets and packets[-1][1]&128,('missing RTP marker',step)
        if burst and step==6:
            wire=len(packets)
            assert wire>1 and packets[0]==packets[1]
            packets=[p for i,p in enumerate(packets) if i%8!=0]
            print(codec,'periodic drop',wire-len(packets),'of',wire,'datagrams')
        nbytes=sum(map(len,packets))
        print(codec,'step',step,'shape',policy.mode,'size',nbytes,'bytes','DROP' if lose else 'sent')
        fp.write(struct.pack('<HHIHB',c.out_w,c.out_h,c.ssrc,0 if lose else len(packets),step))
        if not lose:
            for packet in packets:fp.write(struct.pack('<H',len(packet))+packet)
    with (folder/(codec+('-burst' if burst else '')+'.bin')).open('wb') as fp:
        fp.write(c.key)
        try:
            select();c.ack(c.ssrc);flush(fp,0)
            for step in (1,2,3):
                time.sleep(.07)
                c.push();flush(fp,step)
            assert not sample(1,1)
            assert sample(1,1)
            assert policy.mode==(1280,720,15) and policy.target==600
            select();c.restore_feedback(policy,1,0,True,loss=12)
            c.ack(c.ssrc);flush(fp,4,True)
            # After the source goes fully idle the raw buffer is still valid.
            # Simulated feedback continues reporting a lossy, high RTT path.
            for step in range(5,9 if burst else 8):
                time.sleep(1.01)
                decoded=0 if step==5 or burst and step==6 else 1
                assert not sample(0,decoded)
                c.restore_feedback(policy,decoded,0,loss=12 if decoded else 0)
                flush(fp,step,burst and step==5)
            time.sleep(1.01)
            assert not sample(0,1)
            c.restore_feedback(policy,1,0)
            assert not c.pull(40000000)
            assert not sample(24,24)
            c.restore_feedback(policy,24,0)
            c.push();flush(fp,10)
            caps=c.enc.get_static_pad('sink').get_current_caps().get_structure(0)
            assert caps.get_fraction('framerate')[1]==15
            for step in (11,12):
                time.sleep(.072)
                c.push();flush(fp,step)
            print('PASS motion resumed',codec,'nominal',c.nominal)
            # Even without changing resolution the second quiet period must
            # give the text more bits and leave the same decoder usable.
            prior=c.ssrc
            assert not sample(1,1)
            assert not sample(1,1)
            c.restore_feedback(policy,1,0)
            if codec=='h264':
                assert c.nominal==2
                flush(fp,13)
            assert not sample(24,24)
            c.restore_feedback(policy,24,0)
            assert prior==c.ssrc and c.nominal==15
            time.sleep(.072)
            c.push();flush(fp,14)
            assert not (c.text_refills or c.restore_pending or c.repair_bytes)
            print('PASS native quiet / motion cycle',codec)
            print('PASS bounded still recovery',codec,'native',policy.mode,'target',policy.target)
        finally:c.stop_video()

for name in [n for n in sys.argv[1:] if n in ('h264','hevc')] or ['h264','hevc']:exercise(name)
