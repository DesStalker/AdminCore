"""Use a loopback IPP protocol fixture; the independent Collector executable performs the actual HTTP poll."""
import argparse
import json
import os
import struct
import subprocess
import tempfile
import threading
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, status, body=b"", content_type="application/json"):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def payload(self):
        if self.headers.get("Transfer-Encoding") != "chunked":
            return self.rfile.read(int(self.headers.get("Content-Length", 0)))
        chunks = []
        while True:
            size = int(self.rfile.readline().strip().split(b";")[0], 16)
            if not size:
                self.rfile.readline()
                return b"".join(chunks)
            chunks.append(self.rfile.read(size))
            self.rfile.readline()


def attribute(tag, name, value):
    name = name.encode()
    if isinstance(value, str):
        value = value.encode()
    elif isinstance(value, int):
        value = struct.pack(">i", value)
    return bytes([tag]) + struct.pack(">H", len(name)) + name + struct.pack(">H", len(value)) + value


class Printer(Handler):
    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"]))
        if self.headers["Authorization"] is not None or body[:4] != b"\x01\x01\x00\x0b" or b"requested-attributes" not in body:
            return self.reply(400)
        if self.path == "/ipp/error":
            return self.reply(200, b"bad IPP", "application/ipp")
        if self.path != "/ipp/print":
            return self.reply(404)
        response = (
            b"\x01\x01\x00\x00" + body[4:8] + b"\x01"
            + attribute(0x47, "attributes-charset", "utf-8") + attribute(0x48, "attributes-natural-language", "en")
            + b"\x04" + attribute(0x42, "printer-name", "Protocol fixture")
            + attribute(0x41, "printer-make-and-model", "Fixture Model")
            + attribute(0x41, "printer-location", "Test bench")
            + attribute(0x23, "printer-state", 5) + attribute(0x44, "printer-state-reasons", "media-jam-error")
            + attribute(0x44, "", "toner-low-warning")
            + attribute(0x21, "printer-pages-completed", 412)
            + attribute(0x12, "printer-impressions-completed", b"")  # unknown
            + attribute(0x30, "printer-supply", "type=toner;unit=percent;level=-2;maxcapacity=100;")
            + attribute(0x41, "printer-supply-description", "Black toner") + b"\x03"
        )
        self.reply(200, response, "application/ipp")


class Platform(Handler):
    def do_GET(self):
        if self.path == "/api/modules" and self.headers["Authorization"] == "Bearer fixture-session":
            return self.reply(200, b'[{"id":"printers","apiVersion":2,"version":"2.0.0"}]')
        self.reply(404)

    def do_POST(self):
        body = self.payload()
        if self.headers["X-AdminCore-Api"] != "2":
            return self.reply(426)
        if self.path == "/api/auth/login" and json.loads(body)["username"] == "fixture-collector":
            return self.reply(200, b'{"token":"fixture-session","apiVersion":2,"isAdmin":false,"permissions":["printers.view","printers.ingest"]}')
        if self.headers["Authorization"] != "Bearer fixture-session":
            return self.reply(401)
        if self.path == "/api/auth/logout":
            return self.reply(204)
        if self.path == "/api/modules/printers/actions/ingest" and self.headers["X-AdminCore-Module-Version"] == "2.0.0":
            self.server.seen.append(json.loads(body))
            return self.reply(200, b'{"accepted":true}')
        self.reply(404)


@contextmanager
def endpoint(handler):
    with ThreadingHTTPServer(("127.0.0.1", 0), handler) as server:
        server.seen = []
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield server
        finally:
            server.shutdown()
            thread.join()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--collector", default="modules/Printers/collector/bin/Release/net10.0/AdminCore.PrinterCollector.dll")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as folder, endpoint(Platform) as api, endpoint(Printer) as printer:
        with endpoint(Printer) as closed:
            offline_port = closed.server_port
        config = {"server": f"http://127.0.0.1:{api.server_port}", "intervalSeconds": 60, "devices": [
            {"id":"protocol-fixture", "uri":f"ipp://127.0.0.1:{printer.server_port}/ipp/print"},
            {"id":"protocol-error", "uri":f"ipp://127.0.0.1:{printer.server_port}/ipp/error"},
            {"id":"closed-loopback", "uri":f"ipp://127.0.0.1:{offline_port}/ipp/print"}]}
        config_file = Path(folder) / "config.json"
        config_file.write_text(json.dumps(config), encoding="utf8")
        env = dict(os.environ, ADMINCORE_COLLECTOR_USER="fixture-collector", ADMINCORE_COLLECTOR_PASSWORD="fixture-only")
        subprocess.run(["dotnet", args.collector, "collect", str(config_file), "--once"], check=True, env=env, timeout=45)
        observed, invalid, unreachable = api.seen
        assert observed["source"] == "ipp" and observed["deviceId"] == "protocol-fixture" and observed["outcome"] == "observed"
        assert observed["deviceName"] == "Protocol fixture" and observed["printerState"] == "stopped"
        assert observed["pagesCompleted"] == 412 and "impressionsCompleted" not in observed
        assert observed["model"] == "Fixture Model" and observed["location"] == "Test bench"
        assert observed["reasons"] == ["media-jam-error", "toner-low-warning"]
        assert observed["supplies"] == [{"description":"Black toner","type":"toner","unit":"percent","maxCapacity":100}]
        assert invalid["outcome"] == "poll_error" and unreachable["outcome"] == "unreachable"
        assert "model" not in invalid and "model" not in unreachable
        print("PASS Read-only IPP transport, observed attributes, omission of unknown values, protocol and connection failures (loopback fixture)")


if __name__ == "__main__":
    main()
