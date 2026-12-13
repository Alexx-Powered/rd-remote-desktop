"""Offline tests of the live relay's display policy, no SSH or credentials."""
from pathlib import Path
import math, time
from types import SimpleNamespace
src=(Path(__file__).resolve().parents[1]/'Server/relay.py').read_text(encoding='utf8')
access=SimpleNamespace(available=lambda:900)
exec(src[src.index('def cap(v):'):src.index('class PathState:')])
a=[0,2560,1440,30,8000,True,'h264']
b=[1,1920,1080,60,6000,False,'hevc']
assert display(a)==a
assert admit('a',a)==a
assert admit('b',a)[1:3]==[1920,1080]
assert fit_display(b,120)[1:3]==[1280,720]
assert fit_display(a,120,a)==a
assert fit_display(a,120,b)[1:3]==[1920,1080]
assert fit_display(b,120,a)==b
assert fit_display(a,385,b)==a
assert fit_display(a,385)[1:3]==[1920,1080]
assert admit('legacy',None) is None
for n,value in enumerate((-1,1,3345,120,777,1,'raw')):
    case=a.copy()
    case[n]=value
    try:display(case)
    except ValueError:pass
    else:raise AssertionError(n)
for x,y in [(2560,1600),(1440,2560),(3440,1440),(4096,320),(320,4096),(1366,768),(320,320)]:
    for mem,ceiling in [(0,921600),(350,2073600),(550,4096000)]:
        case=fit_display([1,x,y,*b[3:]],mem)
        assert case[1]*case[2]<=ceiling and display(case)==case
print('PASS display validation, concurrent admission, memory tiers, legacy and mode changes')
