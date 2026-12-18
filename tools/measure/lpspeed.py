import json, time, urllib.request
def metrics(): return json.load(urllib.request.urlopen("http://127.0.0.1:8080/metrics"))["requests"]
def run(lp, k, i):
    body={"model":"x","stream":True,"max_tokens":400,"temperature":0.7,"reasoning_effort":"off","chat_template_kwargs":{"enable_thinking":False},
          "stream_options":{"include_usage":True},"messages":[{"role":"user","content":f"[{i}-{time.time()}] Write a long story about a Cajun fisherman and a storm. Keep going until stopped."}]}
    if lp: body["logprobs"]=True; body["top_logprobs"]=k
    t0=time.time(); r=urllib.request.urlopen(urllib.request.Request("http://127.0.0.1:8080/v1/chat/completions",json.dumps(body).encode(),{"Content-Type":"application/json"}))
    ntok=0; topn=0
    for l in r:
        l=l.decode().strip()
        if not l.startswith("data:") or l.endswith("[DONE]"): continue
        d=json.loads(l[5:])
        for c in d.get("choices",[]):
            if c.get("logprobs"): 
                for e in c["logprobs"]["content"]: ntok+=1; topn=max(topn,len(e.get("top_logprobs",[])))
    time.sleep(0.5)
    m=max(metrics(), key=lambda x:x["time"])
    return m.get("decode_tok_s") or m.get("tok_s"), m.get("drafts_offered"), m.get("drafts_accepted"), ntok, topn
ks=json.load(urllib.request.urlopen("http://127.0.0.1:8080/metrics"))["requests"][0].keys(); print(sorted(ks))
for label,lp,k in [("off",False,0),("on top3",True,3),("on top10",True,10),("off",False,0),("on top3",True,3),("on top10",True,10),("on top20",True,20)]:
    print(label, run(lp,k,label))
