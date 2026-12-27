"""Offline login cancellation check for a locally built DayCarry broker. No cloud credentials."""
import hashlib
import http.client
import json
import os
import secrets
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
import time
from pathlib import Path

project = Path(__file__).resolve().parents[2]
sdk = project / ".tools/dotnet/dotnet.exe"
app = project / "NotionBroker/bin/Release/net10.0/NotionBroker.dll"
with socket.socket() as probe:
    probe.bind(("127.0.0.1", 0))
    port = probe.getsockname()[1]
tls = "--tls" in sys.argv
origin = ("https" if tls else "http") + f"://127.0.0.1:{port}"
env = {k:v for k,v in os.environ.items() if not k.upper().startswith(("NOTION_", "ASPNETCORE_", "KESTREL"))}
env.update(NOTION_CLIENT_ID="offline-fixture", NOTION_CLIENT_SECRET=secrets.token_hex(32),
           NOTION_BROKER_URL=origin, ASPNETCORE_URLS=origin)
# Local development certificate trusted only by this test client. No Windows certificate store changes.
def certificate(folder):
    import datetime
    import ipaddress
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import rsa
    from cryptography.hazmat.primitives.serialization.pkcs12 import serialize_key_and_certificates
    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    name = x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME, "DayCarry Loopback QA")])
    now = datetime.datetime.now(datetime.timezone.utc)
    san = x509.SubjectAlternativeName([x509.IPAddress(ipaddress.ip_address("127.0.0.1"))])
    cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name)
            .public_key(key.public_key()).serial_number(x509.random_serial_number())
            .not_valid_before(now-datetime.timedelta(minutes=1)).not_valid_after(now+datetime.timedelta(hours=1))
            .add_extension(san,critical=False)
            .add_extension(x509.ExtendedKeyUsage([x509.ExtendedKeyUsageOID.SERVER_AUTH]),critical=False)
            .sign(key,hashes.SHA256()))
    password = secrets.token_hex(24)
    path=Path(folder)/"qa.pfx"
    path.write_bytes(serialize_key_and_certificates(b"localhost",key,cert,None,
                     serialization.BestAvailableEncryption(password.encode())))
    env.update(ASPNETCORE_Kestrel__Certificates__Default__Path=str(path),
               ASPNETCORE_Kestrel__Certificates__Default__Password=password)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    ctx.load_verify_locations(cadata=cert.public_bytes(serialization.Encoding.PEM).decode())
    return ctx

def request(path, data=None):
    conn = (http.client.HTTPSConnection("127.0.0.1",port,timeout=5,context=context) if tls
            else http.client.HTTPConnection("127.0.0.1",port,timeout=5))
    try:
        if data is None:
            conn.request("GET",path)
        else:
            conn.request("POST",path,json.dumps(data),{"Content-Type":"application/json"})
        res = conn.getresponse()
        return res.status,res.read(),res.getheader("Cache-Control")
    finally:
        conn.close()
def check(ok, name):
    if not ok:
        raise RuntimeError(name)
    print("PASS",name)
with tempfile.TemporaryDirectory(prefix="daycarry-") as temp:
    context=certificate(temp) if tls else None
    server=subprocess.Popen([str(sdk) if sdk.exists() else shutil.which("dotnet"),str(app)],env=env,
                      cwd=app.parent,creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
    try:
        verifier = secrets.token_hex(32)
        start = {"challenge":hashlib.sha256(verifier.encode()).hexdigest()}
        for attempt in range(100):
            if server.poll() is not None:
                raise RuntimeError("Broker did not start")
            try:
                status,body,cache = request("/oauth/start", start)
                break
            except ConnectionRefusedError:
                time.sleep(0.1)
        else:
            raise RuntimeError("Broker timed out")
        check(status==200 and json.loads(body)["clientId"]=="offline-fixture","Local broker starts login")
        check(cache=="no-store","Login response disables storage")
        state=json.loads(body)["state"]
        poll={"state":state,"verifier":verifier}
        check(request("/oauth/poll",poll)[0]==202,"Pending login is visible")
        check(request("/oauth/callback?state="+state+"&error=access_denied")[0]==200,"Browser cancellation accepted")
        check(request("/oauth/poll",poll)[0]==403,"Application receives cancellation")
    finally:
        if server.poll() is None:
            server.terminate()
        server.wait(timeout=10)
