"""Direct reassembly for MR6: same emergency load before/after removal, including dead weight."""
import os
for var in ['OPENBLAS_NUM_THREADS','MKL_NUM_THREADS','OMP_NUM_THREADS']:
    os.environ[var]='1'
import numpy as np
from pathlib import Path
from report import read,write

def analyze(path,label,expected):
    nodes=np.loadtxt(str(path)+'.nodes')
    bars=np.loadtxt(str(path)+'.bars')
    xyz=nodes[:,1:4]
    i,j=bars[:,1:3].astype(int).T
    delta=xyz[j]-xyz[i]
    L=np.linalg.norm(delta,axis=1)
    mass=L*bars[:,4]*7.85e-6
    f=np.zeros_like(xyz)
    f[:,2]=nodes[:,5]-.5*nodes[:,6]
    for idx in (i,j):np.add.at(f[:,2],idx,-.5*9.80665*mass)
    E=206000.
    k=E*bars[:,4]/L
    free=np.repeat(nodes[:,4]==0,3)
    z=np.flatnonzero(free)%3==2
    N=len(bars)
    B=np.zeros((N,len(nodes),3))
    B[np.arange(N),i]=-delta/L[:,None]
    B[np.arange(N),j]=delta/L[:,None]
    B=B.reshape((N,-1))[:,free]
    F=f.ravel()[free]
    rows=[]
    for cut in range(-1,N):
        valid=np.arange(N)!=cut
        b=B[valid]
        K=b.T@(k[valid,None]*b)
        np.linalg.cholesky(K)
        u=np.linalg.solve(K,F)
        assert np.max(abs(K@u-F))<1e-4
        force=k*(B@u)
        peak=abs(u[z]).max()
        if cut<0:
            old=force;intact=peak;continue
        amp=np.abs(force-old)
        amp[cut]=0
        q=amp.argmax()
        rows.append(dict(model=label,removed=int(bars[cut,0])+1,receiver=int(bars[q,0])+1,
            old_kN=old[q]/1000,new_kN=force[q]/1000,jump_kN=amp[q]/1000,uz_mm=peak,
            node=int(np.flatnonzero(free)[z][abs(u[z]).argmax()]//3)+1))
    write(Path('critical')/(label+'.csv'),rows)
    r=max(rows,key=lambda x:x['uz_mm'])
    d=max(rows,key=lambda x:x['jump_kN'])
    assert abs(r['uz_mm']-float(expected))<1e-4
    return dict(model=label,bars=N,kg=mass.sum(),intact= intact,peak=r['uz_mm'],loss_uz=r['removed'],node=r['node'],loss_force=d['removed'],receiver=d['receiver'],before=d['old_kN'],after=d['new_kN'],jump=d['jump_kN'])
if __name__=='__main__':
    Path('critical').mkdir(exist_ok=True)
    case='XMR_6_3_1_24000'
    rows=read('run/seeds.csv')
    start=next(r for r in rows if r['case']==case and r['method']=='HybridGraph')
    results=[analyze(Path('run')/(case+'_HybridGraph'),'initial',start['peak'])]
    for folder in ['run/main','tight/results']:
        for r in sorted(read(folder+'/refined.csv'),key=lambda r:r['mode']!='single'):
            if r['case']==case:
                results.append(analyze(Path(folder)/r['id'],r['mode'] if folder=='run/main' else 'split',r['peak']))
    write('critical/summary.csv',results)
