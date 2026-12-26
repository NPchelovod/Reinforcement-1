"""Validate manifests against core checks. Summarize in kilograms and seconds."""
import csv,sys
from pathlib import Path
from statistics import median
from collections import defaultdict

def read(path):
    with Path(path).open(encoding='utf-8-sig') as f:return list(csv.DictReader(f,delimiter=';'))
def write(path,rows):
    with Path(path).open('w',encoding='utf-8-sig',newline='')as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0]),delimiter=';')
        w.writeheader();w.writerows(rows)
def audit(dir):
    p=Path(dir)
    out=read(p/'refined.csv')
    checks=read(p/'check.csv')
    checked={x['id']:x for x in checks}
    steps=defaultdict(list)
    for t in read(p/'trace.csv'):steps[t['id']].append(t)
    if not len(checked)==len(out)==len(checks)==len(steps)>0:raise ValueError('Missing check')
    for r in out:
        key=r['id']; c=checked[key];t=steps[key]
        if c['verified']!='True' or c['case']!=r['case'] or abs(float(c['kg'])-float(r['kg']))>1e-5:raise ValueError(key)
        losses=not (r['case'].startswith('R') and r['case'].endswith('x0') or '_3_0_' in r['case'])
        if int(c['failures'])!=(int(r['bars']) if losses else 0):raise ValueError('Loss count')
        if not int(t[-1]['eval'])==int(r['last'])<=int(r['count'])<=int(r['cap']):raise ValueError('Budget')
        if any(float(l['kg'])<=float(q['kg']) for l,q in zip(t,t[1:])) or t[-1]['kg']!=r['kg']:raise ValueError('History')
        if float(r['kg'])>float(r['best_seed_kg'])+.00001:raise ValueError('Lost seed')
        if r['case'].startswith('XMR'):
            bars=[line.split() for line in (p/(key+'.bars')).read_text().splitlines()]
            n=int(r['case'].split('_')[1])
            if sum(z[3]=='0' for z in bars)!=2*n*(n+1)+4*(n-1):raise ValueError('Roof')
        r['losses']=c['failures']
    return out
def data(root=Path('.')):
    for d in ['run/main','run/repeat','run/roof','tight/results']:
        for r in read(root/d/'refined.csv'):
            yield (r['case'],int(r['seed']),'split' if d=='tight/results' else r['mode']),r
def main():
    allrows=[]
    for d in ['run/main','run/repeat','run/roof','tight/results']:
        for r in audit(d):
            r['series']=d;allrows.append(r)
    write('all.csv',allrows)
    db=dict(data())
    cases=[t for t,j,m in db if j==4253 and m=='single']
    assert len(cases)==23 and len(db)==87
    summary=[]
    for t in cases:
        item={'case':t}
        for m in ['single','multi','split']:
            r=db.get((t,4253,m))
            for k in ['kg','init_s','stage_s','total_s','count','last','reach1','graphs','source','bars','eta']:
                item[m+'_'+k]=r[k] if r else ''
        a,b=[float(item[k+'_kg']) for k in ['single','multi']]
        item['saved_percent']=100*(1-b/a)
        item['time_ratio']=float(item['multi_total_s'])/float(item['single_total_s'])
        summary.append(item)
    write('comparison.csv',summary)
    samples=[]
    for t in cases:
        for m in ['single','multi']:
            sub=[r for (tag,j,mode),r in db.items() if tag==t and m==mode and j in (4253,12172,20091)]
            if len(sub)<3:continue
            assert len(sub)==3
            kg=[float(s['kg']) for s in sub]
            samples.append(dict(case=t,mode=m,min_kg=min(kg),median_kg=median(kg),max_kg=max(kg),
                median_stage_s=median(float(s['stage_s']) for s in sub),
                median_total_s=median(float(s['total_s']) for s in sub),
                median_last=median(int(s['last']) for s in sub),
                median_to_1pct=median(int(s['reach1']) for s in sub)))
    write('stability.csv',samples)
    print('Verified',len(allrows),'models,',sum(int(r['losses'])for r in allrows),'losses')
if __name__=='__main__':main()
