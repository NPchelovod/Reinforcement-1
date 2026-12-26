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


class Transfer:
    """Second stage of AGO-S/M using a verified existing topology, without assuming C4 symmetry."""
    def __init__(self,root,tag):
        key=tag+'_HybridGraph'
        self.tag=tag
        self.area,self.inertia=np.loadtxt(root/(tag+'.cat')).T
        self.plate=tag.startswith(('P','X'))
        if tag.startswith('R'):
            width,height,depth,loss=map(int,tag[1:].split('x'))
            self.span=width*1000
            self.loss=bool(loss)
            self.limit=3 if depth else 1
        elif tag.startswith('X'):
            self.span=18000
            self.loss=tag.split('_')[3]=='1'
            self.limit=3
        elif self.plate:
            self.span=25000 if tag=='P5' else 27000
            self.loss=True
            self.limit=1
        else:
            self.span=12000*np.sqrt(3)
            self.loss=True
            self.limit=3 if tag=='H6K' else 1
        self.uzmax=self.span/262.5 if self.plate else 50.
        self.ry=240. if self.plate else 200.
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
        self.start=abs(A[:,None]-self.area).argmin(1)
        assert np.allclose(A,self.area[self.start]) and np.allclose(I0,self.inertia[self.start])
        delta=self.x[self.b]-self.x[self.a]
        self.L=np.linalg.norm(delta,axis=1)
        B=np.zeros((len(g),len(self.x),3))
        ix=np.arange(len(g))
        B[ix,self.a]=-delta/self.L[:,None]
        B[ix,self.b]=delta/self.L[:,None]
        self.B=B.reshape(len(g),-1)[:,self.free]
        self.kg=self.L[:,None]*self.area*7850e-9
        self.base=np.where((role<3)|(self.fixed[self.a]!=self.fixed[self.b]),180.,210.)[:,None]
        self.lam=self.L[:,None]/np.sqrt(self.inertia/self.area)
        q=self.lam*np.sqrt(self.ry/206000)
        t=9.87*(.97+.06*q)+q*q
        phi=np.where(q<.6,1.,19.74/(t+np.sqrt(t*t-39.48*q*q)))
        self.capacity=self.area*self.ry*np.where(q>3.8,np.minimum(phi,7.6/q**2),phi)
        self.row=ix
        self.loads=self.nodes[:,5]-self.nodes[:,6]
        self.count=0
        self.groups=np.unique(self.g)
        self.order=self.area.argsort(kind='stable')
        self.mutable=np.zeros(len(self.g),bool)
        if tag.startswith('R') and depth>0:
            f=root/(tag+'.optional')
            if f.exists():self.mutable=np.isin(idx,[int(i) for i in f.read_text('utf-8-sig').split()])
        extent=np.ptp(self.c,axis=0)
        self.loc=(self.c-self.c.min(axis=0))/np.maximum(extent,1.)


    def mass(self,p):
        return np.where(p>=0,self.kg[self.row,p],0.).sum()
    def analyze(self,p):
        self.count+=1
        active=p>=0
        w=np.where(active,self.kg[self.row,p],0.)
        weight=(np.bincount(self.a,w,len(self.x))+np.bincount(self.b,w,len(self.x)))*(-9.80665/2)
        F=np.zeros((len(self.x)*3,3))
        F[2::3,0]=(1.05 if self.plate else 1.1)*self.loads+1.05*weight+(1.4 if self.plate else 1.3)*self.nodes[:,6]
        F[2::3,1]=self.loads+weight+(.5 if self.plate else 1.)*self.nodes[:,6]
        F[2::3,2]=self.loads+weight+(.5 if self.plate else .35)*self.nodes[:,6]
        B=self.B[active]
        k=206000*self.area[p[active]]/self.L[active]
        K=B.T@(k[:,None]*B)
        try:
            # A mechanism may be orthogonal to both applied loads. Residual alone cannot exclude it.
            pivots=np.linalg.cholesky(K).diagonal()
            if pivots.min()**2 <= 1.e-9*K.diagonal().max():return None
            S=np.linalg.solve(K,np.column_stack((F[self.free],B.T)) if self.loss else F[self.free])
        except np.linalg.LinAlgError:return None
        if np.max(abs(S[:,:3]))>5000 or np.max(abs(K@S[:,:3]-F[self.free]))>1.e-4:return None
        uz=np.max(abs(S[self.z,1]))
        N=k[:,None]*(B@S[:,:3])
        small=np.zeros(len(p));big=small.copy();rho=np.ones(len(p))
        small[active]=big[active]=N[:,0]
        peak=0.
        if self.loss:
            H=k[:,None]*(B@S[:,3:])
            den=1.-H.diagonal()
            if den.min()<1.e-9:return None
            rho[active]=den
            shift=N[:,2]/den
            peak=np.max(abs(S[self.z,2,None]+S[self.z,3:]*shift))
            H*=shift
            H+=N[:,2,None]
            # A removed member has no utilization or slenderness check in its own scenario.
            np.fill_diagonal(H,N[:,0])
            small[active]=np.minimum(H.min(axis=1),N[:,0])
            big[active]=np.maximum(H.max(axis=1),N[:,0])
        t=small[:,None];eps=self.ry*self.area*1.e-9
        r=np.maximum(0.,-t/self.capacity)
        compression=np.maximum(r,self.lam/(self.base-60*np.clip(r,.5,1)))
        tension=np.maximum(big[:,None]/(self.ry*self.area),self.lam/400.)
        score=np.maximum(np.where(t<=eps,compression,0.),np.where(big[:,None]>eps,tension,0.))
        eta=np.where(active,score[self.row,p],0.)
        return dict(score=score,eta=eta,rho=rho,peak=peak,uz=uz,mass=w.sum(),
                    valid=eta.max()<=1 and uz<=self.uzmax and peak<=self.span/30.)
    def save(self,p,root,label):
        assert all(len(set(p[(p>=0)&(self.g==g)]))<=self.limit for g in np.unique(self.g))
        bars=self.bars.copy();bars[:,4]=self.area[p];bars[:,5]=self.inertia[p]
        np.savetxt(root/(label+'.bars'),bars[p>=0],fmt='%d %d %d %d %.17g %.17g %d')
        np.savetxt(root/(label+'.nodes'),self.nodes,fmt='%d %.17g %.17g %.17g %d %.17g %.17g')

