"""Static file server with HTTP Range support (like R2 public access), for headless streaming tests.
python3 -I rangeserve.py <root> <port> [delay_ms]   ; touch <root>/.offline to answer 503 for everything."""
import http.server, os, sys, time, re
root, port = sys.argv[1], int(sys.argv[2]); delay = (int(sys.argv[3]) if len(sys.argv) > 3 else 0) / 1000
class H(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def do_GET(self):
        time.sleep(delay)
        if os.path.exists(os.path.join(root, '.offline')): self.send_response(503); self.end_headers(); return
        p = os.path.normpath(os.path.join(root, self.path.lstrip('/').split('?')[0]))
        if not p.startswith(os.path.abspath(root)) or not os.path.isfile(p): self.send_response(404); self.end_headers(); return
        d = open(p, 'rb').read(); r = self.headers.get('Range'); m = re.match(r'bytes=(\d+)-(\d+)', r or '')
        if m:
            a, b = int(m[1]), min(int(m[2]), len(d) - 1); body = d[a:b + 1]
            self.send_response(206); self.send_header('Content-Range', f'bytes {a}-{b}/{len(d)}')
        else: body = d; self.send_response(200)
        self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)
http.server.ThreadingHTTPServer(('127.0.0.1', port), H).serve_forever()
