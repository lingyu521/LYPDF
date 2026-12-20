from __future__ import annotations
import hashlib
import json
import os
from pathlib import Path
from queue import Queue, Empty
import shutil
import subprocess
import sys
from threading import Thread
from time import monotonic, sleep

candidate = Path(sys.argv[1]).resolve()
evidence = Path(sys.argv[2]).resolve()
commit = sys.argv[3]
evidence.mkdir(parents=True, exist_ok=False)
workspace = evidence / "workspace"
workspace.mkdir()
outside = evidence / "outside.pdf"
source = workspace / "MCP 桌面验证.pdf"
cfg = evidence / "app-config.json"
desktop = candidate / "LYPDF.WinUI.exe"
bridge = candidate / "Automation/LYPDF.Mcp.exe"
proof = {"sourceCommit": commit, "passed": False, "checks": []}
report = evidence / "mcp-desktop-proof.json"
shell = sys.argv[4] if len(sys.argv) > 4 else shutil.which("pwsh")
no_window = subprocess.CREATE_NO_WINDOW
client = viewer = None
transcript = None
line_queue = Queue()
req = 0

def require(condition, message):
    if not condition:
        raise AssertionError(message)

def save():
    report.write_text(json.dumps(proof, ensure_ascii=False, indent=2), encoding="utf-8")

def digest(path):
    if not path.exists():
        return None
    with path.open("rb") as data:
        return hashlib.file_digest(data, "sha256").hexdigest()

def wait(f, seconds=20, message="condition timed out"):
    deadline = monotonic() + seconds
    while monotonic() < deadline:
        v = f()
        if v:
            return v
        sleep(0.2)
    raise TimeoutError(message)

def check(step, **extra):
    proof["checks"].append(dict(step=step, **extra))
    save()

def pdf(path):
    pages = ["MCP WINDOW PAGE ONE", "MCP WINDOW PAGE TWO", "MCP WINDOW PAGE THREE"]
    data = ["<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 3 /Kids [4 0 R 6 0 R 8 0 R] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]
    for i, page in enumerate(pages):
        stream = f"BT /F1 28 Tf 45 310 Td ({page}) Tj ET\n1 w 30 35 440 285 re S\n"
        data += [f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 360] /Resources << /Font << /F1 3 0 R >> >> /Contents {5+2*i} 0 R >>",
                 f"<< /Length {len(stream)} >>\nstream\n{stream}endstream"]
    document = "%PDF-1.4\n"
    offsets = []
    for i, item in enumerate(data, 1):
        offsets.append(len(document))
        document += f"{i} 0 obj\n{item}\nendobj\n"
    start = len(document)
    document += f"xref\n0 {len(data)+1}\n0000000000 65535 f \n"
    document += "".join(f"{off:010d} 00000 n \n" for off in offsets)
    document += f"trailer\n<< /Size {len(data)+1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n"
    path.write_bytes(document.encode("ascii"))

def ps(*args):
    p = subprocess.run([shell, "-NoProfile", *args], creationflags=no_window, capture_output=True, timeout=20)
    require(p.returncode == 0, f"Windows UIAutomation query failed ({p.returncode}): {p.stderr.decode('utf-8', errors='replace')}")
    return p.stdout.decode("utf-8-sig")

def state(viewer_pid):
    return json.loads(ps("-File", str(Path(__file__).with_name("lypdf-mcp-uia.ps1")), "-ProcessId", str(viewer_pid)))

def monitor(stream):
    try:
        for line in stream:
            line_queue.put(line)
    finally:
        line_queue.put(None)

def send(method, params=None, notification=False):
    global req
    request = {"jsonrpc": "2.0", "method": method}
    if params is not None:
        request["params"] = params
    if not notification:
        req += 1
        request["id"] = req
    assert transcript is not None
    transcript.write(json.dumps({"send": request}, ensure_ascii=False) + "\n")
    transcript.flush()
    client.stdin.write(json.dumps(request, ensure_ascii=False) + "\n")
    client.stdin.flush()
    if notification:
        return None
    deadline = monotonic() + 60
    while monotonic() < deadline:
        try:
            line = line_queue.get(timeout=max(0.1, deadline - monotonic()))
        except Empty as error:
            raise TimeoutError(method) from error
        if line is None:
            raise EOFError(method)
        response = json.loads(line)
        transcript.write(json.dumps({"receive": response}, ensure_ascii=False) + "\n")
        transcript.flush()
        if response.get("id") == req:
            return response
    raise TimeoutError(method)

def tool(name, arguments=None, expect_error=False):
    reply = send("tools/call", {"name": name, "arguments": arguments or {}})
    require("error" not in reply, f"Protocol error: {reply}")
    result = reply["result"]
    payload = result.get("structuredContent")
    if payload is None and result.get("content"):
        payload = json.loads(result["content"][0]["text"])
    require(bool(result.get("isError", False)) == expect_error, f"{name}: {payload}")
    return payload

identity_ignored = "--selftest-ui-themekeys"
profile = Path(os.environ["LOCALAPPDATA"]) / "LYPDF"
preserve_files = ["recent.json", "viewer-preferences.json", "toolbarlayout.json", "windowlayout.json", "ui-font.json", "overlaycompare.json", "annot-defaults.txt"]
before = {name: digest(profile / name) for name in preserve_files}
try:
    manifest = json.loads((candidate / "artifact.json").read_text(encoding="utf-8-sig"))
    proof.update(buildId=manifest["buildId"], artifactSha256=digest(candidate / "artifact.json"),
                 desktopExeSha256=digest(desktop), bridgeExeSha256=digest(bridge))
    require(proof["desktopExeSha256"].upper() == manifest["hostSha256"]["LYPDF.WinUI.exe"], "desktop hash mismatch")
    require(proof["bridgeExeSha256"].upper() == manifest["hostSha256"]["Automation/LYPDF.Mcp.exe"], "bridge hash mismatch")
    require(digest(candidate / "LYPDF.WinUI.dll").upper() == manifest["managedSha256"]["LYPDF.WinUI.dll"], "desktop managed hash mismatch")
    pdf(source)
    shutil.copyfile(source, outside)
    initial_pdf_hash = digest(source)
    configured = subprocess.run([bridge, "--configure", "--config", cfg, "--workspace", workspace, "--enable"],
                                creationflags=no_window, capture_output=True, timeout=18)
    require(configured.returncode == 0, f"temporary configure failed: {configured.stderr!r}")
    cfg_hash = digest(cfg)
    viewer = subprocess.Popen([desktop, "--new-window", identity_ignored, "--automation-config", cfg],
                              cwd=candidate, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    def endpoint_file():
        require(viewer.poll() is None, f"viewer exited early: {viewer.returncode}")
        files = list((evidence / "instances").glob("*.json"))
        return files[0] if len(files) == 1 else None
    endpoint_path = wait(endpoint_file, message="viewer did not publish an endpoint")
    def read_endpoint():
        try:
            return json.loads(endpoint_path.read_text(encoding="utf-8-sig"))
        except (FileNotFoundError, json.JSONDecodeError):
            return None

    endpoint = wait(read_endpoint, message="viewer endpoint was not readable")
    require(endpoint["processId"] == viewer.pid and Path(endpoint["executablePath"]).samefile(desktop), "wrong WinUI instance")
    require(Path(endpoint["configPath"]).samefile(cfg), "wrong temporary grant")
    check("live-endpoint", pid=viewer.pid, instance=endpoint["instanceId"], declaredVersion=endpoint["version"])
    with (evidence / "stdio.jsonl").open("w", encoding="utf-8") as transcript, (evidence / "mcp-stderr.log").open("w", encoding="utf-8") as stderr:
        client = subprocess.Popen([bridge, "--endpoint", endpoint_path], cwd=candidate,
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr, text=True, encoding="utf-8",
                                  bufsize=1, creationflags=no_window)
        Thread(target=monitor, args=(client.stdout,), daemon=True).start()
        init = send("initialize", {"protocolVersion": "2025-11-25", "capabilities": {}, "clientInfo": {"name": "LYPDF app acceptance", "version": "1.0"}})
        require("result" in init, f"initialize failed: {init}")
        send("notifications/initialized", notification=True)
        catalog = send("tools/list")["result"]["tools"]
        names = {row["name"] for row in catalog}
        rename_tools = {"lypdf_prepare_drawing_rename", "lypdf_commit_drawing_rename"}
        require(len(names) == 24 and rename_tools | {"lypdf_get_app_status", "lypdf_open_document", "lypdf_navigate_view", "lypdf_extract_text"} <= names,
                "unexpected product tool catalog")
        status = tool("lypdf_get_app_status")
        require(status["mode"] == "session" and status["processId"] == viewer.pid and status["instanceId"] == endpoint["instanceId"], "MCP endpoint is not the launched window")
        require("navigate_view" in status["capabilities"] and "session_read" in status["capabilities"] and not status["allowCreateOutputs"], "desktop capabilities or grant differ")
        require([Path(item["path"]).resolve() for item in status["workspaces"]] == [workspace], "unexpected grant")
        check("stdio-initialize-tools-and-live-instance", tools=sorted(names), capabilities=status["capabilities"], protocol=init["result"]["protocolVersion"])
        require(not tool("lypdf_list_documents")["documents"], "test window did not start empty")
        opened = tool("lypdf_open_document", {"path": str(source)})
        doc = opened["documentId"]
        require(opened["pageCount"] == 3 and opened["sourceKind"] == "session", "open did not reach live session")
        gui = wait(lambda: (value if (value := state(viewer.pid)).get("page") == "1" and source.name in value.get("title", "") else None),
                   message="WinUI did not show the opened PDF on page 1")
        check("opened-document-in-winui", documentId=doc, gui=gui)
        search = next(row for row in catalog if row["name"] == "lypdf_search_text")
        query = search["inputSchema"]["properties"]["query"]
        require(query["maxLength"] == 512 and "UTF-16" in query["description"], "search schema mismatch")
        for char in ("x", "高", chr(0x20000)):
            limit = 256 if ord(char) > 65535 else 512
            tool("lypdf_search_text", {"documentId": doc, "query": char * limit})
            rejected = tool("lypdf_search_text", {"documentId": doc, "query": char * (limit + 1)}, expect_error=True)
            require(rejected["error"]["code"] == "invalid_arguments", "desktop search exceeded UTF-16 limit")
        check("desktop-search-utf16-boundary", maxUnits=512, pairs=3)
        denied = tool("lypdf_open_document", {"path": str(outside)}, expect_error=True)
        require(denied["error"]["code"] == "PATH_NOT_AUTHORIZED", f"unexpected refusal: {denied}")
        check("out-of-workspace-denied", error=denied["error"]["code"])
        tool("lypdf_navigate_view", {"documentId": doc, "page": 2, "zoom": 1.25, "layout": "single"})
        gui = wait(lambda: (value if (value := state(viewer.pid)).get("page") == "2" and source.name in value.get("title", "") else None),
                   message="visible page did not follow MCP navigation")
        live = tool("lypdf_list_documents")["documents"]
        require(len(live) == 1 and live[0]["documentId"] == doc and live[0]["pageNumber"] == 2 and live[0]["isActive"], f"list does not report visible state: {live}")
        text = tool("lypdf_extract_text", {"documentId": doc, "page": 2, "strategy": "nativeOnly"})
        require("MCP WINDOW PAGE TWO" in json.dumps(text), "extracted text does not match the selected page")
        check("navigation-visible-and-text-readback", gui=gui, documentId=doc, extractedTextVerified=True)
        ps("-File", str(Path(__file__).with_name("lypdf-mcp-uia.ps1")), "-ProcessId", str(viewer.pid), "-Close")
        require(viewer.wait(timeout=35) == 0, "WinUI shutdown was not orderly")
        require(not endpoint_path.exists(), "endpoint still advertised after exit")
        try:
            stale = send("tools/call", {"name": "lypdf_get_app_status", "arguments": {}})
            require("error" in stale or stale.get("result", {}).get("isError"), f"dead app reported as connected: {stale}")
            disconnected = "call rejected"
        except (EOFError, BrokenPipeError):
            disconnected = "stdio ended"
        check("exit-detached-endpoint-and-session", result=disconnected)
    require(before == {name: digest(profile / name) for name in preserve_files}, "existing LYPDF preferences changed")
    require(digest(cfg) == cfg_hash and digest(source) == initial_pdf_hash and digest(outside) == initial_pdf_hash, "fixture or temporary grant unexpectedly changed")
    check("isolation", preferencesUnchanged=True, originalFixturesUnchanged=True, temporaryConfigurationUnchanged=True)
    proof["passed"] = True
except Exception as error:
    proof["error"] = repr(error)
    raise
finally:
    save()
    if client is not None:
        try:
            client.stdin.close()
            client.wait(timeout=5)
        except (OSError, subprocess.TimeoutExpired):
            if client.poll() is None:
                client.kill()
                client.wait(timeout=5)
    if viewer is not None and viewer.poll() is None:
        try:
            ps("-File", str(Path(__file__).with_name("lypdf-mcp-uia.ps1")), "-ProcessId", str(viewer.pid), "-Close")
            viewer.wait(timeout=10)
        except (subprocess.TimeoutExpired, AssertionError):
            viewer.kill()
            viewer.wait(timeout=5)
