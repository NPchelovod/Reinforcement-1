"""Standalone multi-start AGO-S/M. No registration or edits in the host solvers."""
import os
for k in ['OPENBLAS_NUM_THREADS','MKL_NUM_THREADS','OMP_NUM_THREADS']:
    os.environ[k]='1'
import numpy as np
import time, csv, argparse
from pathlib import Path
from refine import run as refine
from transfer import Transfer
from marchi import Pyramid, MarchiSolver

BASE='HybridGraph'
WARM='R5x5x0x0'
METHODS=[BASE,'AdaptiveGraph','Adjoint']

class Files:
    """Supply the unchanged loader with the selected start and shared case data."""
    def __init__(self,root,m):
        self.root,self.m=root,m
    def __truediv__(self,file):
        return self.root/file.replace('_HybridGraph.', '_'+self.m+'.')

def signature(d,p,full=False):
    return tuple(sorted((min(a,b),max(a,b),int(g),int(k) if full else 0)
        for a,b,g,k in zip(d.a,d.b,d.g,p) if k>=0))

def load(root,tag,m):
    if tag.startswith('XMR'):
        return Pyramid(root,tag+'_'+m)
    return Transfer(Files(root,m),tag)

def getrows(path):
    with open(path,encoding='utf-8-sig') as f:
        return list(csv.DictReader(f,delimiter=';'))

def solve(root,tag,rows,mode,seed,budget,out):
    start=time.perf_counter()
    methods=METHODS if mode=='multi' else [BASE]
    chosen=[r for r in rows if r['method'] in methods]
    if len({r['method'] for r in chosen})!=len(methods):raise ValueError('Missing generator log')
    init=sum(float(r['seconds']) for r in chosen)
    calls=sum(int(r['calls']) for r in chosen)
    options={}
    starts=set()
    graphs=set()
    nodes=None
    for r in chosen:
        if r['passed']!='True':continue
        m=r['method']
        d=load(root,tag,m)
        if nodes is None:nodes=d.nodes
        if not np.allclose(nodes,d.nodes,atol=1e-7,rtol=0):raise ValueError('Node or load mismatch')
        key=signature(d,d.start,True)
        if key in starts:continue
        graphs.add(signature(d,d.start))
        starts.add(key)
        options[m]=(d,float(r['kg']))
    if not options:raise ValueError('No feasible seed')
    trace=[]
    stages=[]
    explored=set()
    incumbent=None
    spent=0
    label=f'{tag}-{mode}-{seed}'
    def phase(m,cap,rng,step,p0=None):
        nonlocal incumbent,spent
        d,kg=options[m]
        if p0 is not None:
            d.start=p0.copy()
        d.count=0
        original=d.analyze
        def record(p):
            nonlocal incumbent
            ev=original(p)
            if d.count==1:
                if ev is None or not ev['valid']:raise ValueError('Failed initial state '+tag+' '+m)
                if p0 is None and abs(ev['mass']-kg)>1e-4:raise ValueError('Seed mass mismatch')
            if ev is not None and ev['valid'] and (incumbent is None or ev['mass']<incumbent[0]-1e-7):
                incumbent=(ev['mass'],m,d,p.copy(),ev)
                trace.append([label,spent+d.count,time.perf_counter()-start,step,m,ev['mass'],int((p>=0).sum())])
            return ev
        d.analyze=record
        t=time.perf_counter()
        try:
            if isinstance(d,Pyramid):
                obj=MarchiSolver(d,rng,'roof-tree',cap)
                p,ev=obj.solve()
                if not (p[d.g==0]>=0).all():raise ValueError('Roof')
            else:
                (p,ev),_,_,_=refine(d,cap,rng)
        finally:d.analyze=original
        spent+=d.count
        if d.count>cap:raise ValueError('Exceeded budget')
        explored.add(signature(d,p))
        stages.append([label,step,m,rng,cap,d.count,kg,ev['mass'],int((p>=0).sum()),time.perf_counter()-t])
        return p
    if len(options)==1:
        phase(next(iter(options)),budget,seed,'direct')
    else:
        # Spend up to one half exploring each distinct admissible start.
        trial=budget//(2*len(options))
        for j,m in enumerate(options):
            phase(m,trial,seed+104729*j,'screen')
        _,winner,d,p,_=incumbent
        if budget-spent>=8:
            # Restart the leader from its best valid layout. Removed members
            # retain their indices for admissible restoration during annealing.
            phase(winner,budget-spent,seed+314159,'focus',p)
    dt=time.perf_counter()-start
    kg,winner,d,p,ev=incumbent
    if kg>min(v[1] for v in options.values())+.0001 or spent>budget:raise ValueError('Incumbent lost')
    d.save(p,out,label)
    reach=next(row for row in trace if row[5]<=kg*1.01)
    line=[tag,label,spent,min(v[1] for v in options.values()),kg,winner,mode,seed,budget,len(graphs),len(starts),len(explored),int((p>=0).sum()),ev['uz'],ev['peak'],ev['eta'].max(),calls,init,dt,init+dt,reach[1],reach[2],trace[-1][1],trace[-1][2]]
    return line,trace,stages

def main():
    if not __debug__:raise SystemExit('Do not disable assertions')
    ap=argparse.ArgumentParser()
    ap.add_argument('output',type=Path)
    ap.add_argument('--root',type=Path,default=Path('.'))
    ap.add_argument('--cases',nargs='+')
    ap.add_argument('--mode',choices=['single','multi','both'],default='multi')
    ap.add_argument('--seeds',nargs='+',type=int,default=[4253])
    ap.add_argument('--budget',type=int)
    args=ap.parse_args()
    if args.budget is not None and args.budget<48:ap.error('minimum 48')
    if len(set(args.seeds))!=len(args.seeds):ap.error('duplicate seeds')
    rows=getrows(args.root/'seeds.csv')
    tags=list(dict.fromkeys(r['case'] for r in rows if r['case']!=WARM))
    if args.cases:
        if set(args.cases)-set(tags):ap.error('unknown case')
        tags=list(dict.fromkeys(args.cases))
    out=args.output
    out.mkdir(parents=True,exist_ok=False)
    with (out/'refined.csv').open('w',newline='') as f,(out/'trace.csv').open('w',newline='') as g,(out/'stages.csv').open('w',newline='') as h:
        a,b,c=[csv.writer(fp,delimiter=';') for fp in [f,g,h]]
        a.writerow('case id count best_seed_kg kg source mode seed cap graphs starts explored bars uz peak eta seed_calls init_s stage_s total_s reach1 reach1_s last last_s'.split())
        b.writerow('id eval seconds phase source kg bars'.split())
        c.writerow('id phase source rng cap used input_seed_kg final_kg bars seconds'.split())
        for i,tag in enumerate(tags):
            raw=[r for r in rows if r['case']==tag]
            for j,seed in enumerate(args.seeds):
                modes=['single','multi'] if args.mode=='both' else [args.mode]
                if (i+j)%2:modes.reverse()
                for mode in modes:
                    cap=args.budget or (128 if tag.startswith('XMR') else 64)
                    result,trace,log=solve(args.root,tag,raw,mode,seed,cap,out)
                    a.writerow(result);b.writerows(trace);c.writerows(log)
                    for fp in [f,g,h]:fp.flush()
                    print(tag,seed,mode,round(result[4],3),result[5],result[9:12],round(result[18],3),flush=True)
if __name__=='__main__':main()
