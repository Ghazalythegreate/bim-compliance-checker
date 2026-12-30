#!/usr/bin/env python3
"""A made-up Revizto server for trying the search set check without a real project.
   python3 tools/revizto/mock_revizto.py [port]   then start the tool with REVIZTO_API_URL=http://127.0.0.1:<port>"""
import base64, hashlib, json, sys, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlencode, urlparse

FOLDERS = {"f1": ("Clash Detection", ""), "f2": ("01 Drainage", "f1"), "f3": ("02 Utilities", "f1"), "f4": ("Old", "")}
SETS = {"s1": ("Storm pipes", "f2", 1), "s2": ("Storm manholes", "f2", 1), "s3": ("Foul pipes DN300", "f2", 0),
        "s4": ("Street lighting ducts", "f3", 1), "s5": ("LV cables", "f3", 0), "s6": ("Clearance zones", "f3", None),
        "s7": ("Archive 2024", "f4", 0)}
challenges = {}

class H(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def send(self, obj, code=200):
        b = json.dumps(obj).encode()
        self.send_response(code); self.send_header("Content-Type", "application/json"); self.send_header("Content-Length", str(len(b))); self.end_headers(); self.wfile.write(b)
    def ok(self, data): self.send({"result": 0, "data": data, "message": "Success."})
    def authed(self):
        if self.headers.get("Authorization") == "Bearer good": return True
        self.send({"result": -206, "message": "expired"}); return False
    def do_GET(self):
        u = urlparse(self.path); q = {k: v[0] for k, v in parse_qs(u.query).items()}
        if u.path == "/v5/oauth2/authorize":
            challenges["code1"] = (q["code_challenge"], q["redirect_uri"])
            self.send_response(302); self.send_header("Location", q["redirect_uri"] + "?" + urlencode({"code": "code1", "state": q["state"]})); self.end_headers(); return
        if not self.authed(): return
        if u.path == "/v5/user/accounts": self.ok({"count": 1, "entities": [{"uuid": "a1", "title": "Demo company", "options": {"isApiAccessAllowed": True}}]})
        elif u.path == "/v5/accounts/a1/projects": self.ok({"data": [{"uuid": "p1", "title": "Demo rail station"}], "count": 1, "pages": 1, "limit": 100})
        elif u.path.endswith("/import-status"): self.ok({"objectTreeStatus": "SUCCESS", "objectTreeProgress": 100, "revision": 11, "completedAt": "2026-12-23T08:00:00+00:00"})
        elif u.path.endswith("/search-sets"):
            self.ok({"entities": [{"uuid": k, "title": t, "parentUuid": p, "nodeRole": 2, "visibility": 1} for k, (t, p) in FOLDERS.items()]
                     + [{"uuid": k, "title": t, "parentUuid": p, "nodeRole": 1, "visibility": 1} for k, (t, p, _) in SETS.items()], "limit": 200, "cursor": None})
        else: self.send({"result": -10, "message": "not found"})
    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"])).decode()
        if self.path == "/v5/oauth2/token":
            f = {k: v[0] for k, v in parse_qs(body).items()}
            if f.get("client_secret") != "demo-secret": return self.send({"error": "invalid_client", "message": "Client authentication failed"}, 401)
            if f["grant_type"] == "authorization_code":
                ch, uri = challenges.pop(f["code"], ("", ""))
                if uri != f["redirect_uri"] or ch != base64.urlsafe_b64encode(hashlib.sha256(f["code_verifier"].encode()).digest()).rstrip(b"=").decode():
                    return self.send({"error": "invalid_grant", "message": "Failed to verify code_verifier"}, 400)
                # the first token is already expired for the API, so the renewal is exercised too
                return self.send({"token_type": "Bearer", "expires_in": 3600, "access_token": "stale", "refresh_token": "r1"})
            return self.send({"token_type": "Bearer", "expires_in": 3600, "access_token": "good", "refresh_token": "r2"})
        if not self.authed(): return
        time.sleep(0.3)
        n = (json.loads(body).get("nodeFilters") or {}).get("uuid")
        found = 1 if n is None else SETS[n][2]
        if found is None: return self.send({"result": -1703, "message": "unsupported condition"})
        self.ok({"items": [{"objectReviztoId": 1}] * found, "limit": 1, "cursor": "more" if found and n else None})

ThreadingHTTPServer(("127.0.0.1", int(sys.argv[1]) if len(sys.argv) > 1 else 5077), H).serve_forever()
