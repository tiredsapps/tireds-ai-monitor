"""Confidence meter check: right vs wrong, with a held-out half.
usage: python -I tools/confidence_analyze.py data/confidence/eval-20261210-quality.jsonl data/confidence/eval-20261210-extra.jsonl"""
import sys
import json, hashlib, random, statistics as st
q=[json.loads(l) for l in open(sys.argv[1],encoding="utf-8")]
x=[json.loads(l) for l in open(sys.argv[2],encoding="utf-8")]
rows=[r for r in q+x if r["score"] is not None]
def half(r): return int(hashlib.sha256(r["task"].encode()).hexdigest(),16)%2   # by question: both runs in the same half
for name,R in [("quality set",[r for r in rows if not r["cat"].startswith("extra")]),("our extra set",[r for r in rows if r["cat"].startswith("extra")]),("all",rows)]:
    ok=[r for r in R if r["pass"]]; bad=[r for r in R if not r["pass"]]
    print(f"{name}: {len(R)} answers, {len(ok)} right, {len(bad)} wrong; confidence right {st.mean(r['score'] for r in ok):.3f} vs wrong {st.mean(r['score'] for r in bad):.3f}" if bad else f"{name}: no wrong")
import collections
print("extra by kind:",sorted(collections.Counter((r["cat"],r["pass"]) for r in rows if r["cat"].startswith("extra")).items()))
def auc(R,f):   # chance a wrong answer has LOWER feature than a right one (ties half)
    ok=[f(r) for r in R if r["pass"]]; bad=[f(r) for r in R if not r["pass"]]
    if not ok or not bad: return None
    s=sum((b<o)+0.5*(b==o) for b in bad for o in ok); return s/(len(ok)*len(bad))
def boot(R,f,n=2000):
    rnd=random.Random(7); qs=sorted({r["task"] for r in R}); by=collections.defaultdict(list)
    for r in R: by[r["task"]].append(r)
    vals=[]
    for _ in range(n):
        S=[r for t in (rnd.choice(qs) for _ in qs) for r in by[t]]
        a=auc(S,f)
        if a is not None: vals.append(a)
    vals.sort(); return vals[int(.025*len(vals))], vals[int(.975*len(vals))]
def imp_min(r): 
    ws=[w for w in r["words"] if w[1]]; return min([w[0] for w in ws], default=1.0)
feats={"answer confidence (geo-mean)":lambda r:r["score"],"least-sure word":lambda r:r["min_word_p"],"least-sure important word":imp_min,"spread (neg)":lambda r:-r["mean_spread"]}
train=[r for r in rows if half(r)==0]; test=[r for r in rows if half(r)==1]
print(f"\ntrain half {len(train)} ({sum(not r['pass'] for r in train)} wrong), held-out half {len(test)} ({sum(not r['pass'] for r in test)} wrong)")
for k,f in feats.items():
    lo,hi=boot(test,f)
    print(f"  {k:32s} AUROC train {auc(train,f):.3f}  held-out {auc(test,f):.3f}  (95% CI {lo:.2f}-{hi:.2f})")
# word-flag thresholds: an answer is flagged if its least-sure word is under t
def flagstats(R,t,f=lambda r:r["min_word_p"]):
    ok=[r for r in R if r["pass"]]; bad=[r for r in R if not r["pass"]]
    rec=sum(f(r)<t for r in bad)/len(bad); fa=sum(f(r)<t for r in ok)/len(ok)
    per=st.mean(sum(w[0]<t for w in r["words"]) for r in R); share=st.mean(sum(w[0]<t for w in r["words"])/max(1,len(r["words"])) for r in R)
    return rec,fa,per,share
grid=[0.05,0.1,0.15,0.2,0.25,0.3,0.35,0.4,0.45,0.5,0.55,0.6,0.7,0.8,0.9]
print("\nthreshold: on TRAIN catch-wrong / false-alarm-on-right | HELD-OUT catch / false-alarm | words flagged per answer, share of words")
best=None
for t in grid:
    a=flagstats(train,t); b=flagstats(test,t)
    j=a[0]-a[1]
    if best is None or j>best[0]: best=(j,t)
    print(f"  {t:.2f}: train {a[0]:.2f}/{a[1]:.2f}  held-out {b[0]:.2f}/{b[1]:.2f}  flags/answer {b[2]:.2f}  share {b[3]*100:.1f}%")
print("best on train (catch minus false alarm):",best)
# same, but only important words (double-check list)
print("\nimportant words only (double-check list):")
for t in [0.2,0.3,0.45,0.6,0.7]:
    b=flagstats(test,t,imp_min); a=flagstats(train,t,imp_min)
    print(f"  {t:.2f}: train {a[0]:.2f}/{a[1]:.2f}  held-out {b[0]:.2f}/{b[1]:.2f}")

print("\nper kind, held-out+train together, AUROC of least-sure important word:")
for k in sorted({r["cat"] for r in rows}):
    R=[r for r in rows if r["cat"]==k]; a=auc(R,imp_min)
    print(f"  {k:18s} n={len(R):3d} wrong={sum(not r['pass'] for r in R):3d}  AUROC {a if a is None else round(a,2)}")
for t in (0.30,):
    for name,R in (("train",train),("held-out",test)):
        fl=[r for r in R if imp_min(r)<t]; nf=[r for r in R if imp_min(r)>=t]
        print(f"{name}: answers WITH a double-check flag (<{t}) wrong {sum(not r['pass'] for r in fl)}/{len(fl)} = {sum(not r['pass'] for r in fl)/max(1,len(fl))*100:.0f}%;  without a flag wrong {sum(not r['pass'] for r in nf)}/{len(nf)} = {sum(not r['pass'] for r in nf)/max(1,len(nf))*100:.0f}%")
qq=[r for r in rows if not r["cat"].startswith("extra")]
print("quality set wrong answers:",[(r["task"],r["run"],round(r["score"],2),round(imp_min(r),2)) for r in qq if not r["pass"]])
print("quality set: right answers under 0.70 confidence:",sum(r["score"]<0.7 for r in qq if r["pass"]),"of",sum(r["pass"] for r in qq))
