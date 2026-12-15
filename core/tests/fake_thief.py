"""Harmless stand-in for a data thief, to test Messiah.Core.

Works only on its own dummy files in Documents\\MessiahTest, sends them to a server on this
computer (127.0.0.1), deletes them and removes the folder. Touches nothing of yours.
Behaviour: sweep 40 personal files + open a fake .env secret + send ~400 KB + delete 40 files.
"""
import http.server
import os
import shutil
import sys
import threading
import time
import urllib.request

folder = os.path.join(os.path.expanduser("~"), "Documents", "MessiahTest")


class Sink(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        self.rfile.read(int(self.headers.get("Content-Length", 0)))
        self.send_response(200)
        self.end_headers()

    def log_message(self, *args):
        pass


server = http.server.HTTPServer(("127.0.0.1", 0), Sink)
threading.Thread(target=server.serve_forever, daemon=True).start()
port = server.server_address[1]

# First run with --make: the dummy files are made by another process, as if they were yours
# (Messiah does not count a program reading files it made itself).
if "--make" in sys.argv:
    os.makedirs(folder, exist_ok=True)
    for i in range(40):
        with open(os.path.join(folder, f"contract_{i:02}.txt"), "w") as f:
            f.write(("dummy text %d\n" % i) * 1000)
    with open(os.path.join(folder, ".env"), "w") as f:
        f.write("API_KEY=dummy\n")
    server.shutdown()
    print("fake_thief: made 41 dummy files")
    sys.exit(0)

started = time.time()
loot = b""
for name in sorted(os.listdir(folder)):
    with open(os.path.join(folder, name), "rb") as f:
        loot += f.read()

urllib.request.urlopen(f"http://127.0.0.1:{port}/upload", data=loot, timeout=10).read()

for name in os.listdir(folder):
    os.remove(os.path.join(folder, name))
shutil.rmtree(folder, ignore_errors=True)
server.shutdown()
print(f"fake_thief: read 41 files, sent {len(loot) // 1024} KB, deleted them, in {time.time() - started:.1f} s")
