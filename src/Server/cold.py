"""Wait for the GNOME session on a new, socket-activated desktop."""
import os, time, gi
from gi.repository import Gio,GLib
deadline=time.monotonic()+17
while True:
    try:
        bus=Gio.bus_get_sync(Gio.BusType.SESSION,None)
        if all(bus.call_sync('org.freedesktop.DBus','/org/freedesktop/DBus','org.freedesktop.DBus',
               'NameHasOwner',GLib.Variant('(s)',('org.gnome.Mutter.'+name,)),None,
               Gio.DBusCallFlags.NONE,1000,None).unpack()[0] for name in ('RemoteDesktop','ScreenCast','DisplayConfig')):break
    except GLib.Error:pass
    if time.monotonic()>deadline:raise TimeoutError('desktop startup')
    time.sleep(.2)
os.execv('/usr/bin/python3',['python3','-I','-B','-u','/opt/rdv3/capture.py'])
