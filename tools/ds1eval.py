#!/usr/bin/env python3
"""Send C# to the in-game DS1Mod.Eval REPL (127.0.0.1:47600) and print the result.

  python tools/ds1eval.py -e "Print(Base); 1+2"
  python tools/ds1eval.py -f script.csx
  echo "Read<float>(PosData+0x10)" | python tools/ds1eval.py

Variables persist between calls ('#reset' clears). Start the request with //render to run on the render thread.
Helpers: Print, Base, Read<T>, Write<T>, Bytes, Hex, Floats, Rel, PlayerChr, PosData, FindBytes, FindMatrices,
ForEachMemory, Watch/Unwatch (hits go to ds1mod.log), OnRender.
"""
import socket, sys, argparse

ap = argparse.ArgumentParser()
ap.add_argument('-e', '--eval'); ap.add_argument('-f', '--file'); ap.add_argument('--port', type=int, default=47600)
a = ap.parse_args()
code = a.eval if a.eval is not None else open(a.file, encoding='utf-8').read() if a.file else sys.stdin.read()
try:
    s = socket.create_connection(('127.0.0.1', a.port), timeout=5)
except OSError:
    sys.exit('cannot connect: is the game running with the DS1Mod.Eval mod loaded?')
s.settimeout(180)
s.sendall(code.encode('utf-8')); s.shutdown(socket.SHUT_WR)
out = b''
while True:
    d = s.recv(65536)
    if not d: break
    out += d
sys.stdout.buffer.write(out)
