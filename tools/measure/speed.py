import json, sys, time, urllib.request
def run(i):
    body = {"model":"x","stream":True,"max_tokens":500,"temperature":0.7,"reasoning_effort":"off","chat_template_kwargs":{"enable_thinking":False},
            "stream_options":{"include_usage":True},
            "messages":[{"role":"user","content":f"[{i}-{time.time()}] Write a long story about a Cajun fisherman and a storm. Keep going until stopped."}]}
    req = urllib.request.Request("http://127.0.0.1:8080/v1/chat/completions", json.dumps(body).encode(), {"Content-Type":"application/json"})
    t0=time.time(); first=None; n=0; last=None; usage=None
    with urllib.request.urlopen(req) as r:
        for line in r:
            line=line.decode().strip()
            if not line.startswith("data:") or line.endswith("[DONE]"): continue
            d=json.loads(line[5:])
            if d.get("usage"): usage=d["usage"]
            for c in d.get("choices",[]):
                if c.get("delta",{}).get("content"):
                    first = first or time.time(); n+=1; last=time.time()
    out = usage["completion_tokens"] if usage else n
    return first-t0, (out-1)/(last-first), out
res=[run(i) for i in range(int(sys.argv[1]) if len(sys.argv)>1 else 3)]
for r in res: print(f"first word {r[0]:.2f}s  writing {r[1]:.0f} tok/s  out {r[2]}")
print("avg tok/s", round(sum(r[1] for r in res)/len(res)))
