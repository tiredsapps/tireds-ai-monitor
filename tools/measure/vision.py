import json, sys, time, base64, urllib.request
img = base64.b64encode(open(sys.argv[1],"rb").read()).decode()
body = {"model":"x","stream":False,"max_tokens":400,"temperature":0.2,"reasoning_effort":"off","chat_template_kwargs":{"enable_thinking":False},
  "messages":[{"role":"user","content":[{"type":"text","text":sys.argv[2]},{"type":"image_url","image_url":{"url":"data:image/png;base64,"+img}}]}]}
t=time.time()
r=json.load(urllib.request.urlopen(urllib.request.Request("http://127.0.0.1:8080/v1/chat/completions", json.dumps(body).encode(), {"Content-Type":"application/json"})))
print(f"{time.time()-t:.1f}s", r.get("usage")); print(r["choices"][0]["message"]["content"])
