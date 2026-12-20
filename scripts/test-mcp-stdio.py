# SPDX-License-Identifier: GPL-3.0-only
"""Run the published stdio bridge and worker against a synthetic local PDF only."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile
import threading


def fixture_pdf():
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Contents 4 0 R >>",
        b"<< /Length 0 >>\nstream\nendstream",
    ]
    pdf = b"%PDF-1.4\n"
    xref = b"xref\n0 5\n0000000000 65535 f \n"
    for i, body in enumerate(objects, 1):
        xref += f"{len(pdf):010d} 00000 n \n".encode()
        pdf += f"{i} 0 obj\n".encode() + body + b"\nendobj\n"
    return pdf + xref + f"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{len(pdf)}\n%%EOF\n".encode()


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def check(exe, work, evidence):
    source = work / "input"
    output = work / "output"
    source.mkdir()
    output.mkdir()
    document = source / "sample.pdf"
    outside = work / "outside.pdf"
    document.write_bytes(fixture_pdf())
    outside.write_bytes(document.read_bytes())
    config = work / "test-config.json"
    flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
    subprocess.run([exe, "--configure", "--config", config, "--enable", "--workspace", source,
                    "--allow-create", "--output", output], timeout=20, check=True,
                   stdout=subprocess.DEVNULL, creationflags=flags)
    with subprocess.Popen([exe, "--mode", "worker", "--config", config], cwd=exe.parent,
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, creationflags=flags) as proc:
        timer = threading.Timer(60, proc.kill)
        timer.start()
        request_id = 0

        def rpc(method, params, notify=False):
            nonlocal request_id
            request = dict(jsonrpc="2.0", method=method, params=params)
            if not notify:
                request_id += 1
                request["id"] = request_id
            proc.stdin.write((json.dumps(request) + "\n").encode("utf-8"))
            proc.stdin.flush()
            if notify:
                return
            for line in proc.stdout:
                reply = json.loads(line)
                if reply.get("id") == request_id:
                    require("result" in reply, "JSON-RPC failure in " + method)
                    return reply["result"]
            raise RuntimeError("Bridge ended before replying to " + method)

        def call(name, expected=None, **kwargs):
            result = rpc("tools/call", dict(name="lypdf_" + name, arguments=kwargs))
            payload = result["structuredContent"]
            code = (payload.get("error") or {}).get("code")
            evidence["calls"].append(dict(tool=name, code=code))
            require(code == expected and bool(result.get("isError")) == (expected is not None),
                    f"{name} expected {expected}, received {code}")
            return payload

        try:
            info = rpc("initialize", dict(protocolVersion="2025-06-18", capabilities={},
                                          clientInfo=dict(name="LYPDF-stdio-check", version="1")))
            evidence["version"] = info["serverInfo"]["version"]
            rpc("notifications/initialized", {}, True)
            tools = rpc("tools/list", {})["tools"]
            evidence["tools"] = len(tools)
            require(len({item["name"] for item in tools}) == 24, "Unexpected tool catalog")
            status = call("get_app_status")
            require(status.get("mode") == "backgroundFiles" and status.get("contractVersion") == 1
                    and status.get("allowsCreateOutputs") is True, "Unexpected worker or grant")
            call("open_document", "PATH_NOT_AUTHORIZED", path=str(outside))
            doc = call("open_document", path=str(document))["documentId"]
            search = next(item for item in tools if item["name"] == "lypdf_search_text")
            props = search["inputSchema"]["properties"]
            require(props["query"]["maxLength"] == 512 and "UTF-16" in props["query"]["description"]
                    and props["documentId"]["maxLength"] == 32768, "Search query schema mismatch")
            evidence["queryBoundary"] = []
            for kind, char in [("ascii", "x"), ("cjk", "高"), ("supplementary", chr(0x20000))]:
                limit = 256 if ord(char) > 65535 else 512
                for size in (limit, limit + 1):
                    call("search_text", "invalid_arguments" if size > limit else None, documentId=doc, query=char * size)
                    evidence["queryBoundary"].append(dict(kind=kind, size=size, accepted=size <= limit))
            page = dict(documentId=doc, page=1)
            denied = work / "unauthorized.png"
            target = output / "page.png"
            call("render_page", "PATH_NOT_AUTHORIZED", outputPath=str(denied), **page)
            require(not denied.exists(), "Created an unauthorized output")
            call("render_page", outputPath=str(target), **page)
            png = target.read_bytes()
            require(png.startswith(b"\x89PNG\r\n\x1a\n"), "Missing PNG header")
            call("render_page", "OUTPUT_EXISTS", outputPath=str(target), **page)
            require(target.read_bytes() == png, "Existing output changed")
            require(document.read_bytes() == outside.read_bytes() == fixture_pdf(), "Input changed")
            require(list(output.iterdir()) == [target], "Unexpected staged files")
        finally:
            try:
                proc.stdin.close()
                proc.wait(timeout=10)
            finally:
                timer.cancel()
                if proc.poll() is None:
                    proc.kill()
        require(proc.returncode == 0, "Bridge exited abnormally")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--candidate-directory", required=True, type=Path)
    parser.add_argument("--evidence-directory", required=True, type=Path)
    args = parser.parse_args()
    exe = args.candidate_directory.resolve() / "Automation" / "LYPDF.Mcp.exe"
    args.evidence_directory.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="stdio-", dir=args.evidence_directory.resolve()))
    evidence = dict(passed=False, calls=[])
    result = work / "result.json"
    try:
        check(exe, work, evidence)
        evidence["passed"] = True
    finally:
        result.write_text(json.dumps(evidence, indent=2), encoding="utf-8")
        print(result)


if __name__ == "__main__":
    main()
