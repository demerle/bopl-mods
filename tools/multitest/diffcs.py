import sys,glob,collections
rows=collections.defaultdict(dict)
files=sorted(glob.glob(sys.argv[1]+'/cs_*.csv'))
for f in files:
    for line in open(f):
        p=line.rstrip('\n').split(',',5)
        if len(p)<6: continue
        seed,lvl,tick,cs,n,ab=p
        rows[(seed,lvl,int(tick))][f]=(cs,n,ab)
bad=0; good=0; partial=0
firstbad={}
for k in sorted(rows,key=lambda k:(k[0],k[2])):
    v=rows[k]
    if len(v)<2: partial+=1; continue
    if len(v)<len(files): partial+=1
    vals=set(x[0] for x in v.values())
    abil=set(x[2] for x in v.values())
    if len(vals)>1 or (len(abil)>1 and k[2]<=60):
        bad+=1
        if k[0] not in firstbad: firstbad[k[0]]=(k,v)
    else: good+=1
print(f"files={len(files)} matched={good} diverged={bad} partial={partial} seeds={len(set(k[0] for k in rows))}")
for s,(k,v) in list(firstbad.items())[:5]:
    print("first divergence seed",s,"lvl",k[1],"tick",k[2])
    for f,x in v.items(): print("   ",f.split('/')[-1],x[0],x[1],x[2][:150])
