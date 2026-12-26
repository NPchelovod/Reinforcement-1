"""AGO-S/M transfer. Limit topology changes to the original list of optional bars."""
from transfer import *

def select(d,p,r,threshold=1.0):
    out=p.copy()
    for g in d.groups:
        ids=np.flatnonzero((d.g==g)&(p>=0))
        if not len(ids):continue
        mask=(r['score'][ids][:,d.order]<=threshold)
        if d.limit==1:
            allowed=np.flatnonzero(mask.all(0))
            if len(allowed):out[ids]=d.order[allowed[0]]
            continue
        # Discard a profile if a lighter profile covers all the same bars.
        candidates=[]
        for i in np.flatnonzero(mask.any(0)):
            if not any(np.all(mask[:,j]|~mask[:,i]) for j in candidates):
                candidates.append(i)
        if not candidates:continue
        # Enumerate triples over the non-dominated catalogue. If fewer than three
        # profiles remain, use all of them. Assign the lightest allowed profile.
        sets=np.array(list(combinations(candidates,min(3,len(candidates)))))
        length=d.L[ids]
        unique,inv=np.unique(mask,axis=0,return_inverse=True)
        lengths=np.bincount(inv.ravel(),length)
        ok=unique[:,sets]
        profile=d.order[sets[np.arange(len(sets)),ok.argmax(2)]]
        cost=(np.where(ok.any(2),d.area[profile],1.e15)*lengths[:,None]).sum(0)
        if cost.min()<1.e15:out[ids]=profile[inv.ravel(),cost.argmin()]
    return out

def run(d,cap=64,seed=4253):
    rng=np.random.default_rng(seed)
    best=None
    seen={}
    history=[]
    def attempt(p,step,rounds):
        nonlocal best
        good=None
        for k in range(rounds):
            if d.count>=cap:break
            key=p.tobytes()
            if key in seen:break
            seen[key]=True
            r=d.analyze(p)
            if r is None:break
            if r['valid']:
                if good is None or good[1]['mass']>r['mass']:good=(p.copy(),r)
                if best is None or best[1]['mass']>r['mass']+1e-7:
                    best=good
                    history.append([d.count,step,r['mass'],(p>=0).sum()])
            p=select(d,p,r)
        return good
    base=attempt(d.start,'seed',1)
    if base is None:raise ValueError('No valid initial design '+d.tag)
    attempt(select(d,*base),'sizing',8)
    sizing=best[1]['mass']
    if len(d.groups)==1 and d.limit==1 and not d.mutable.any():
        for k in d.order:
            if d.area[k]>=d.area[best[0][0]]:break
            attempt(np.full_like(d.start,k),'one-group',1)
        return best,base,sizing,history
    # Preserve hard groups. Near singular limits a slightly different profile
    # in one level can allow the other groups to change.
    p,r=best
    for t in range(1,cap*6):
        if d.count>=cap:break
        v=p.copy()
        frac=d.count/cap
        if d.mutable.any() and t%3!=0:
            available=np.flatnonzero((p>=0)&d.mutable)
            if len(available)==0:continue
            z=(1.05-r['eta'])*np.maximum(r['rho'],.001)**.6
            i=available[(z[available]*rng.lognormal(0,.6,len(available))).argmax()]
            scale=2**(1+int(frac*4))
            quad=np.minimum((d.loc*scale).astype(int),scale-1)
            ids=available[np.all(quad[available]==quad[i],axis=1)]
            group=ids[np.argsort(-z[ids])[:max(1,3-int(4*frac))]] if t%2==0 else [i]
            v[group]=-1
            optional=np.flatnonzero(p<0)
            if optional.size and rng.random()<.25:
                j=rng.choice(optional)
                used=np.unique(p[(d.g==d.g[j])&(p>=0)])
                if len(used):v[j]=used[-1]
            step='block'
        elif t%5==0:
            v=select(d,p,r,rng.uniform(.92,1.10))
            step='reserve'
        else:
            g=rng.choice(d.groups)
            ids=np.flatnonzero((d.g==g)&(p>=0))
            if not len(ids):continue
            k=rng.choice(np.unique(p[ids]))
            pos=np.where(d.order==k)[0][0]
            shift=int(rng.choice([-1,1,-2,2,-3,3,-4,4]))
            if t>24:shift*=int(rng.integers(1,5))
            new=d.order[np.clip(pos+shift,0,len(d.order)-1)]
            v[ids[p[ids]==k]]=new
            step='profile'
        good=attempt(v,step,4)
        if good is not None:
            rise=good[1]['mass']/r['mass']-1
            if rise<=0 or rng.random()<np.exp(-rise/(.008*.02**frac)):p,r=good
        if t%13==0:p,r=best
    return best,base,sizing,history

def main():
    root=Path('.')
    out=Path('optimized');out.mkdir(exist_ok=True)
    rows=list(csv.DictReader(open('runs.csv',encoding='utf-8-sig'),delimiter=';'))
    with open(out/'refined.csv','w',newline='')as fh:
        w=csv.writer(fh,delimiter=';')
        w.writerow('case id count base_kg kg sizing_kg bars uz peak eta timing'.split())
        for line in rows:
            if line['method']!='HybridGraph' or line['rep']!='0' or line['case']=='R5x5x0x0':continue
            tag=line['case']
            reps=5 if tag.endswith('x0x0') else 3 if tag.startswith('R') else 1
            timings=[]
            for j in range(reps):
                start=time.perf_counter()
                d=Transfer(root,tag)
                (p,ev),base,sizing,history=run(d)
                timings.append(time.perf_counter()-start)
                assert abs(base[1]['mass']-float(line['kg']))<.0001
                assert abs(base[1]['uz']-float(line['uz']))<.0001 and abs(base[1]['peak']-float(line['peak']))<.0001
                assert abs(base[1]['eta'].max()-float(line['eta']))<.00001
                if j:assert np.array_equal(p,prev)
                prev=p.copy()
            label=tag+'-M'
            d.save(p,out,label)
            with open(out/(label+'.history.csv'),'w',newline='')as f:
                wr=csv.writer(f,delimiter=';');wr.writerow(['step','stage','kg','bars']);wr.writerows(history)
            with open(out/(label+'.time.csv'),'w')as f:
                f.write('seconds\n'+'\n'.join(map(str,timings))+'\n')
            entry=[tag,label,d.count,line['kg'],ev['mass'],sizing,int((p>=0).sum()),ev['uz'],ev['peak'],ev['eta'].max(),np.median(timings)]
            w.writerow(entry);fh.flush()
            print(tag,d.count,round(ev['mass'],2),round(entry[-1],4),flush=True)
if __name__=='__main__':main()
