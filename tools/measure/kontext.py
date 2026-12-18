import json, base64, time, urllib.request, urllib.parse, sys
def post(path, body):
    r = urllib.request.urlopen(urllib.request.Request("http://127.0.0.1:7801"+path, json.dumps(body).encode(), {"Content-Type":"application/json"}), timeout=900)
    return json.load(r)
sid = post("/API/GetNewSession", {})["session_id"]
while True:
    b = post("/API/ListBackends", {"session_id": sid})
    if any(v.get("status")=="running" for v in b.values()): break
    time.sleep(2)
src = sys.argv[1]
img = "data:image/png;base64," + base64.b64encode(open(src,"rb").read()).decode()
t = time.time()
r = post("/API/GenerateText2Image", {"session_id": sid, "images": 1, "prompt": sys.argv[2], "model": "flux1-dev-kontext_fp8_scaled.safetensors",
    "promptimages": [img], "width": 1536, "height": 864, "steps": 24, "cfgscale": 1, "fluxguidancescale": 2.5, "seed": -1})
print(round(time.time()-t,1), "s", str(r)[:300])
if "images" in r:
    p = r["images"][0]
    data = urllib.request.urlopen("http://127.0.0.1:7801/" + urllib.parse.quote(p)).read() if not p.startswith("data:") else base64.b64decode(p.split(",",1)[1])
    open(sys.argv[3],"wb").write(data); print("saved", sys.argv[3])
post("/API/FreeBackendMemory", {"session_id": sid, "system_ram": False, "backend": "all"})
