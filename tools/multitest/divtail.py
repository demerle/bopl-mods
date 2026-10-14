import sys,glob,collections
rows=collections.defaultdict(dict); maxtick=collections.defaultdict(int)
files=sorted(glob.glob(sys.argv[1]+'/cs_*.csv'))
for f in files:
    for line in open(f):
        p=line.rstrip('\n').split(',',5)
        if len(p)<6: continue
        rows[(p[0],int(p[2]))][f]=p[3]; maxtick[p[0]]=max(maxtick[p[0]],int(p[2]))
for (seed,tick),v in sorted(rows.items(),key=lambda x:(x[0][0],x[0][1])):
    if len(v)>=2 and len(set(v.values()))>1:
        odd=[f.split('_')[-1][-6:-4] for f,c in v.items() if list(v.values()).count(c)==1]
        print(f"seed {seed} tick {tick}/{maxtick[seed]} odd-instances {odd}")
