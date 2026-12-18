import json, time, statistics
exec(open("lpspeed.py").read().split("ks=json.load")[0])
off=[];on=[];on1=[]
for i in range(6):
    off.append(run(False,0,f"o{i}")[0]); on.append(run(True,5,f"n{i}")[0]); on1.append(run(True,1,f"m{i}")[0])
for n,v in [("off",off),("on top5",on),("on top1",on1)]: print(n, [round(x) for x in v], "mean", round(statistics.mean(v)), "sd", round(statistics.stdev(v)))
