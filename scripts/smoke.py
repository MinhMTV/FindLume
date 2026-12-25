"""Integration checks against a running Findlume host with the demo collection."""
import json, os, subprocess, time, urllib.error, urllib.request
from pathlib import Path
from statistics import median

base = "http://127.0.0.1:5187/api/v1/"
def call(path, body=None, headers=None):
    req = urllib.request.Request(base + path, headers={"X-Findlume":"1","Content-Type":"application/json"} if headers is None else headers,
                                 data=json.dumps(body).encode() if body is not None else None)
    with urllib.request.urlopen(req,timeout=30) as resp:
        return json.load(resp)

for headers in [{}, {"X-Findlume":"1","Origin":"https://example.org"}]:
    try:
        call("status",headers=headers)
        raise AssertionError("Unexpected API access")
    except urllib.error.HTTPError as ex:
        assert ex.code == 403
for _ in range(90):
    status=call("status")
    if any(job["collection"]=="demo" and job["state"]=="ready" for job in status["jobs"]):
        break
    time.sleep(1)
else:
    raise RuntimeError(status)
queries=[("remote work","Handbook.md"),("tomatoes","Garden.txt"),("SQL","Settings.cs"),("invoice","Invoice.pdf"),
         ("Arbeit von zu Hause","Handbook.md"),("Gemüse aus dem Garten","Garden.txt")]
for mode in (["keyword","semantic","hybrid"] if status["index"]["model"] else ["keyword"]):
    times, reciprocals=[],[]
    for text,expected in queries:
        start=time.perf_counter()
        response=call("search",{"query":text,"mode":mode,"collection":"demo"})
        times.append((time.perf_counter()-start)*1000)
        paths=[x["path"] for x in response["results"]]
        reciprocals.append(1/(paths.index(expected)+1) if expected in paths else 0)
    print(mode, "MRR@10",round(sum(reciprocals)/len(queries),3),"median_ms",round(median(times),2))
    if mode=="keyword": assert reciprocals[:4]==[1]*4
    if mode=="semantic": assert reciprocals[4:]==[1]*2
hit=call("search",{"query":"invoice","mode":"keyword","collection":"demo"})["results"][0]
assert hit["passages"][0]["location"]=="p. 2"
assert call("documents/"+hit["documentId"]+"/passages?collection=demo")
dll=Path("src/Findlume.Cli/bin")/os.getenv("CONFIGURATION","Debug")/"net10.0/Findlume.Cli.dll"
help_result=subprocess.run(["dotnet",str(dll),"--help"],capture_output=True,text=True,timeout=10)
assert help_result.returncode==0 and "status | collections" in help_result.stdout
invalid_top=subprocess.run(["dotnet",str(dll),"search","invoice","--top","100"],capture_output=True,text=True,timeout=10)
assert invalid_top.returncode==2 and "Usage:" in invalid_top.stderr
unknown_option=subprocess.run(["dotnet",str(dll),"search","invoice","--unknown","x"],capture_output=True,text=True,timeout=10)
assert unknown_option.returncode==2
with subprocess.Popen(["dotnet",str(dll),"mcp","demo"],text=True,stdin=subprocess.PIPE,stdout=subprocess.PIPE) as proc:
    def rpc(method,params,key):
        msg={"jsonrpc":"2.0","method":method,"params":params}
        if key: msg["id"]=key
        print(json.dumps(msg),file=proc.stdin,flush=True)
        if key:
            while True:
                line=proc.stdout.readline()
                if not line: raise AssertionError("MCP ended early")
                value=json.loads(line)
                if value.get("id")==key:
                    assert "error" not in value, value
                    return value["result"]
    rpc("initialize",{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}},1)
    rpc("notifications/initialized",{},None)
    names={x["name"] for x in rpc("tools/list",{},2)["tools"]}
    assert names=={"search_documents","get_document_passages","list_collections","get_index_status"},names
    for i,name in enumerate(sorted(names),3):
        arg={"search_documents":{"query":"invoice"},"get_document_passages":{"documentId":hit["documentId"]}}.get(name,{})
        result=rpc("tools/call",{"name":name,"arguments":arg},i)
        assert not result.get("isError") and result["content"],result
    print("MCP OK",sorted(names))
    proc.stdin.close()
    proc.wait(timeout=10)
