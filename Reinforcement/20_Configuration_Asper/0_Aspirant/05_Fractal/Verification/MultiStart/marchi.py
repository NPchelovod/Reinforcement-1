"""AGO-S/M. Multiscale post-optimization of square-pyramid grids.
Lengths mm, forces N, areas mm². Original hybrid C# solutions are feasible seeds.
"""
import os
for var in ['OPENBLAS_NUM_THREADS','MKL_NUM_THREADS','OMP_NUM_THREADS']:
    os.environ[var]='1'
from pathlib import Path
from itertools import combinations
import argparse, time, csv
import numpy as np

PIPES=np.array([(60,3),(70,3),(76,3),(83,2.5),(89,2.5),(102,3),(108,3),(114,3),
                (133,3),(159,4),(193.7,4),(219,5),(244.5,5),(273,6),(325,6),(377,8),(426,9)])
D,T=PIPES.T
AREA=np.pi*T*(D-T)
I=np.pi*(D**4-(D-2*T)**4)/64
ORDER=np.argsort(AREA)
TRIPLETS=ORDER[np.array(list(combinations(range(len(D)),3)))]
RY=240.
class Pyramid:
    def __init__(self,root,key):
        self.key=key
        self.loss='_3_1_' in key
        self.nodes=np.loadtxt(root/(key+'.nodes'))
        self.bars=np.loadtxt(root/(key+'.bars'))
        idx,a,b,g,A,I0,role=self.bars.T
        self.a,self.b,self.g=a.astype(int),b.astype(int),g.astype(int)
        self.x=self.nodes[:,1:4]
        self.c=(self.x[self.a,:2]+self.x[self.b,:2])/2
        self.side=self.x.max()
        self.fixed=self.nodes[:,4]>0
        self.free=np.repeat(~self.fixed,3)
        self.z=np.flatnonzero(self.free)%3==2
        self.start=abs(A[:,None]-AREA).argmin(1)
        assert np.allclose(A,AREA[self.start]) and np.allclose(I0,I[self.start])
        delta=self.x[self.b]-self.x[self.a]
        self.L=np.linalg.norm(delta,axis=1)
        B=np.zeros((len(g),len(self.x),3))
        ix=np.arange(len(g))
        B[ix,self.a]=-delta/self.L[:,None]
        B[ix,self.b]=delta/self.L[:,None]
        self.B=B.reshape(len(g),-1)[:,self.free]
        self.kg=self.L[:,None]*AREA*7850e-9
        self.base=np.where((role<3)|(self.fixed[self.a]!=self.fixed[self.b]),180.,210.)[:,None]
        self.lam=self.L[:,None]/np.sqrt(I/AREA)
        q=self.lam*np.sqrt(RY/206000)
        t=9.87*(.97+.06*q)+q*q
        phi=np.where(q<.6,1.,19.74/(t+np.sqrt(t*t-39.48*q*q)))
        self.capacity=AREA*RY*np.where(q>3.8,np.minimum(phi,7.6/q**2),phi)
        self.row=ix
        self.loads=self.nodes[:,5]-self.nodes[:,6]
        self.count=0

    def mass(self,p):
        return np.where(p>=0,self.kg[self.row,p],0.).sum()
    def analyze(self,p):
        self.count+=1
        active=p>=0
        w=np.where(active,self.kg[self.row,p],0.)
        weight=(np.bincount(self.a,w,len(self.x))+np.bincount(self.b,w,len(self.x)))*(-9.80665/2)
        F=np.zeros((len(self.x)*3,2))
        F[2::3,0]=1.05*(self.loads+weight)+1.4*self.nodes[:,6]
        F[2::3,1]=self.loads+weight+.5*self.nodes[:,6]
        B=self.B[active]
        k=206000*AREA[p[active]]/self.L[active]
        K=B.T@(k[:,None]*B)
        try:
            # A mechanism may be orthogonal to both applied loads. Residual alone cannot exclude it.
            pivots=np.linalg.cholesky(K).diagonal()
            if pivots.min()**2 <= 1.e-9*K.diagonal().max():return None
            S=np.linalg.solve(K,np.column_stack((F[self.free],B.T)) if self.loss else F[self.free])
        except np.linalg.LinAlgError:return None
        if np.max(abs(S[:,:2]))>5000 or np.max(abs(K@S[:,:2]-F[self.free]))>1.e-4:return None
        uz=np.max(abs(S[self.z,1]))
        N=k[:,None]*(B@S[:,:2])
        small=np.zeros(len(p));big=small.copy();rho=np.ones(len(p))
        small[active]=big[active]=N[:,0]
        peak=0.
        if self.loss:
            H=k[:,None]*(B@S[:,2:])
            den=1.-H.diagonal()
            if den.min()<1.e-9:return None
            rho[active]=den
            shift=N[:,1]/den
            peak=np.max(abs(S[self.z,1,None]+S[self.z,2:]*shift))
            H*=shift
            H+=N[:,1,None]
            # A removed member has no utilization or slenderness check in its own scenario.
            np.fill_diagonal(H,N[:,0])
            small[active]=np.minimum(H.min(axis=1),N[:,0])
            big[active]=np.maximum(H.max(axis=1),N[:,0])
        t=small[:,None];eps=RY*AREA*1.e-9
        r=np.maximum(0.,-t/self.capacity)
        compression=np.maximum(r,self.lam/(self.base-60*np.clip(r,.5,1)))
        tension=np.maximum(big[:,None]/(RY*AREA),self.lam/400.)
        score=np.maximum(np.where(t<=eps,compression,0.),np.where(big[:,None]>eps,tension,0.))
        eta=np.where(active,score[self.row,p],0.)
        return dict(score=score,eta=eta,rho=rho,peak=peak,uz=uz,mass=w.sum(),
                    valid=eta.max()<=1 and uz<=18000/262.5 and peak<=600.)
    def project(self,p,run,margin=1.):
        # Minimize mass for the current force envelope over each 3-profile catalogue.
        out=p.copy()
        accept=run['score']<=margin
        for g in range(3):
            i=np.flatnonzero((self.g==g)&(p>=0))
            # Compress identical feasibility masks; the best tube per mask is independent of length.
            u,inv=np.unique(accept[i],axis=0,return_inverse=True)
            lengths=np.bincount(inv.ravel(),self.L[i])
            ok=u[:,TRIPLETS]
            take=TRIPLETS[np.arange(len(TRIPLETS)),ok.argmax(2)]
            totals=(np.where(ok.any(2),AREA[take],1e15)*lengths[:,None]).sum(0)
            if totals.min()<1e15:out[i]=take[inv.ravel(),totals.argmin()]
        return out
    def save(self,p,root,label):
        assert all(len(set(p[(p>=0)&(self.g==g)]))<=3 for g in range(3))
        bars=self.bars.copy();bars[:,4]=AREA[p];bars[:,5]=I[p]
        np.savetxt(root/(label+'.bars'),bars[p>=0],fmt='%d %d %d %d %.17g %.17g %d')
        np.savetxt(root/(label+'.nodes'),self.nodes,fmt='%d %.17g %.17g %.17g %d %.17g %.17g')

class MarchiSolver:
    """C4-symmetric moves. A hierarchy changes proposal size, never topology constraints."""
    def __init__(self,grid,seed,mode,budget):
        self.d=grid
        self.rng=np.random.default_rng(seed)
        self.mode=mode
        self.budget=budget
        self.trace=[]
        self.orbits=self.make_orbits()
        self.seen=set()
        self.minimum=4 if grid.loss else 3
        self.blocks={}
        centers=grid.c[self.orbits[:,0]]
        for depth in range(1,5):
            # Quad-tree of member midpoints; clip outer boundary into the last child.
            cell=np.minimum(2**depth-1,(centers/grid.side*(2**depth)).astype(int))
            self.blocks[depth]=cell[:,0]+2**depth*cell[:,1]

    def make_orbits(self):
        d=self.d
        node={tuple(pos):i for i,pos in enumerate(d.x)}
        rot=np.array([node[d.side-y,x,z] for x,y,z in d.x])
        edges={tuple(sorted(pair)):j for j,pair in enumerate(zip(d.a,d.b))}
        turn=np.array([edges[tuple(sorted((rot[i],rot[j])))] for i,j in zip(d.a,d.b)])
        orbits=[]
        for i in range(len(turn)):
            o=[i]
            for _ in range(3):o.append(turn[o[-1]])
            if min(o)==i:orbits.append(o)
        q=np.array(orbits)
        assert sorted(q.flat)==list(range(len(turn)))
        return q

    def feasible_degrees(self,p):
        d=self.d
        keep=p>=0
        freed=~d.fixed
        deg=np.bincount(np.r_[d.a[keep],d.b[keep]],minlength=len(freed))
        return deg[freed].min()>=self.minimum and keep.sum()>=freed.sum()*3+int(d.loss)

    def record(self,p,r,move):
        if r is not None and r['valid'] and (self.best is None or r['mass']<self.best[1]['mass']-1.e-7):
            self.best=(p.copy(),r)
            self.trace.append((self.d.count,time.perf_counter()-self.start,move,int((p>=0).sum()),r['mass'],r['uz'],r['peak'],r['eta'].max()))
    def size(self,p,move,rounds):
        found=None
        tried=set()
        for j in range(rounds):
            if self.d.count>=self.budget or p.tobytes() in tried:break
            tried.add(p.tobytes())
            r=self.d.analyze(p)
            if r is None:break
            self.record(p,r,move)
            if r['valid'] and (found is None or r['mass']<found[1]['mass']):found=(p,r)
            p=self.d.project(p,r)
        return found

    def solve(self):
        self.start=time.perf_counter()
        self.best=None
        d=self.d
        base=self.size(d.start.copy(),'baseline',1)
        if base is None:raise ValueError('Invalid seed')
        if self.mode=='base':return self.best
        self.size(d.project(*base),'catalog',7)
        if self.mode=='size':return self.best
        p,r=self.best
        full=p.copy()
        O=self.orbits
        rng=self.rng
        since=0
        no_move=0
        while d.count<self.budget and no_move<450:
            no_move+=1
            fraction=d.count/self.budget
            if since>16:p,r=self.best;since=0
            enabled=p[O[:,0]]>=0
            # Redundancy (1-leverage), utilization and relative steel mass guide removals.
            rank=(1.03-r['eta'][O].max(1))*(.08+r['rho'][O].min(1))**.6
            rank*=np.sqrt(d.kg[O,p[O]].mean(1))
            score=rank*rng.lognormal(0,.35,len(O))
            allowed=enabled.copy()
            if self.mode.startswith('roof'):
                allowed &= d.g[O[:,0]]!=0
            if not allowed.any():break
            score[~allowed]=-1.
            trial=p.copy()
            # Reinsert a previously removed orbit on some moves.
            restore=not enabled.all() and rng.random()<.15
            if restore:
                back=rng.choice(np.flatnonzero(~enabled))
                trial[O[back]]=full[O[back]]
                for g in range(3):
                    ids=np.flatnonzero(d.g==g)
                    used=np.unique(p[ids][p[ids]>=0])
                    if not len(used):continue
                    for t in O[back]:
                        if d.g[t]==g:trial[t]=used[np.argmin(abs(AREA[used]-AREA[trial[t]]))]
            order=np.argsort(-score)
            center=order[0]
            if self.mode in ('tree','roof-tree') and fraction<.75:
                level=min(4,1+int(fraction*5))
                block=self.blocks[level]
                selected=order[(block[order]==block[center])&allowed[order]]
                selected=selected[:max(1,6-level)]
                # Refine rejected coarse moves instead of repeating them.
                n=1+int(rng.integers(len(selected)))
            else:
                level=0
                selected=order[:1];n=1
            for count in range(n,0,-1):
                cand=trial.copy()
                cand[O[selected[:count]]]=-1
                tag=(cand>=0).tobytes()
                if tag not in self.seen and self.feasible_degrees(cand):break
            else:continue
            self.seen.add(tag)
            no_move=0
            result=self.size(cand,('exchange' if restore else 'remove')+f'-L{level}-x{count}',4)
            since+=1
            if result is None:continue
            new,ev=result
            rise=ev['mass']/r['mass']-1
            if rise<=0 or rng.random()<np.exp(-rise/(.008*.02**fraction)):
                p,r=new,ev
                if abs(self.best[1]['mass']-r['mass'])<1e-6:since=0
        if self.mode.startswith('roof'):
            assert (self.best[0][d.g==0]>=0).all()
        return self.best

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('input',type=Path)
    ap.add_argument('output',type=Path)
    ap.add_argument('--budget',type=int,default=100)
    ap.add_argument('--seeds',type=int,nargs='+',default=[4253])
    ap.add_argument('--cases',nargs='+',default=['MR10','M10','MR6','M6'])
    ap.add_argument('--modes',nargs='+',choices=['base','size','flat','tree','roof-flat','roof-tree'],default=['base','size','flat','tree'])
    args=ap.parse_args()
    if args.budget<8:ap.error('Minimum budget is 8')
    out=args.output
    out.mkdir(exist_ok=False,parents=True)
    with open(out/'summary.csv','w',newline='') as fp:
        w=csv.writer(fp,delimiter=';')
        w.writerow('id source mode seed evaluations bars kg uz_mm peak_mm eta seconds'.split())
        for case in args.cases:
            n=int(case.lstrip('MR'))
            prefix='MR' if case.startswith('MR') else 'M'
            if n not in (6,10) or case!=prefix+str(n):raise ValueError(case)
            key=f'{prefix}_{n}_3_'+('1_24000_H' if prefix=='MR' else '0_12000_H')
            for j,seed in enumerate(args.seeds):
                modes=args.modes if j%2==0 else args.modes[::-1]
                for mode in modes:
                    if j and mode in ('base','size'):continue
                    start=time.perf_counter()
                    d=Pyramid(args.input,key)
                    runner=MarchiSolver(d,seed,mode,args.budget)
                    p,r=runner.solve()
                    secs=time.perf_counter()-start
                    label=case+'-'+mode+'-'+str(seed)
                    d.save(p,out,label)
                    with open(out/(label+'.trace.csv'),'w',newline='') as trace:
                        writer=csv.writer(trace,delimiter=';')
                        writer.writerow('step time move bars kg uz peak eta'.split())
                        writer.writerows(runner.trace)
                    row=[label,key,mode,seed,d.count,int((p>=0).sum()),r['mass'],r['uz'],r['peak'],r['eta'].max(),secs]
                    w.writerow(row);fp.flush()
                    print(label,d.count,row[5],round(r['mass'],3),round(secs,2),flush=True)
if __name__=='__main__':main()
