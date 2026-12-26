from pathlib import Path
import os
os.environ['OPENBLAS_NUM_THREADS']='1'
import numpy as np,csv,json
def verify(key):
 nodes=np.loadtxt(key+'.nodes'); bars=np.loadtxt(key+'.bars')
 idx,a,b,g,A,I,role=bars.T
 a,b,idx=map(lambda t:t.astype(int),(a,b,idx))
 xyz=nodes[:,1:4];fixed=nodes[:,4]>0;free=np.repeat(~fixed,3)
 ry=240
 assert fixed.sum()==4
 assert len(set(tuple(sorted(pair)) for pair in zip(a,b)))==len(a)
 assert min(idx)>=0 and len(set(idx))==len(a)
 assert all(len(set(zip(A[g==i],I[g==i])))<=3 for i in set(g))
 x=xyz[b]-xyz[a];L=np.linalg.norm(x,axis=1)
 k=206000*A/L; kg=7850e-9*A*L
 B=np.zeros((len(a),len(xyz),3));rows=np.arange(len(a)); B[rows,a]=-x/L[:,None];B[rows,b]=x/L[:,None]
 B=B.reshape(len(a),-1)[:,free]
 K=B.T@(k[:,None]*B)
 W=np.zeros(len(xyz))
 for col in [a,b]:np.add.at(W,col,-kg*9.80665/2)
 Q=nodes[:,6];G=nodes[:,5]-Q
 size=xyz[:,0].max()/1000
 assert abs(Q.sum()+size**2*1500)<.001 and abs(G.sum()+size**2*1000*.1817/1.05)<.001
 assert {(x,y,z) for x,y,z in xyz[fixed]}=={(x,y,0) for x in (size*500-9000,size*500+9000)for y in (size*500-9000,size*500+9000)}
 F=np.zeros((len(xyz),3,3))
 F[:,2,0]=1.05*(G+W)+1.4*Q
 F[:,2,1]=F[:,2,2]=G+W+.5*Q
 Fr=F.reshape(-1,3)[free]
 S=np.linalg.solve(K,np.column_stack((Fr,B.T)));U=S[:,:3];Y=S[:,3:]
 N=k[:,None]*(B@U)
 vert=np.flatnonzero(free)%3==2
 den=1-k*np.einsum('ij,ji->i',B,Y)
 singular=den<1e-9
 assert den.min()>-1e-8
 # Independent geometric check by QR, using the unweighted compatibility matrix.
 C=np.linalg.qr(B,mode='reduced')[0]
 assert np.array_equal(singular,1-np.sum(C*C,axis=1)<1e-9)
 den[singular]=1.
 uu=U[:,2,None]+Y*(N[:,2]/den)
 R=k[:,None]*(B@uu);np.fill_diagonal(R,0)
 lam=L/np.sqrt(I/A);q=lam*np.sqrt(ry/206000);delta=9.87*(.97+.06*q)+q*q
 phi=np.where(q<.6,1,19.74/(delta+np.sqrt(delta*delta-39.48*q*q)))
 phi=np.where(q>3.8,np.minimum(phi,7.6/q**2),phi)
 base=np.where((role<3)|(fixed[a]!=fixed[b]),180.,210.)
 def util(N):
  N=np.where(abs(N)<=ry*1e-9*A[:,None],0,N)
  alpha=-N/(phi*ry*A)[:,None]
  return np.where(N>0,np.maximum(N/(ry*A)[:,None],lam[:,None]/400),np.maximum(alpha,lam[:,None]/(base[:,None]-60*np.clip(alpha,.5,1))))
 V=util(R);np.fill_diagonal(V,0)
 eta0=util(N[:,:1]).max();eta=max(eta0,V.max());uz=abs(U[vert,1]).max()
 mm=abs(uu[vert]).max(axis=0);peak=mm.max();res=abs(B.T@R-Fr[:,2,None]).max()
 V[:,singular]=0;mm[singular]=0
 z=mm.argmax();d=V.max(axis=0);zt=d.argmax()
 worst=0.
 for p in set([z,zt]):
  direct=np.linalg.solve(K-k[p]*np.outer(B[p],B[p]),Fr[:,2])
  delta=abs(direct-uu[:,p]).max()
  worst=max(worst,delta)
  if delta>=1e-5:
   print('Diagnostic',key,idx[p]+1,delta,abs(direct).max())
   assert '_3_0_' in key and mm[p]>600 and delta/abs(direct).max()<1e-8
 assert eta0<=1 and uz<18000/262.5
 err=abs((B.T@R-Fr[:,2,None])[:,~singular]).max()
 assert err<1e-4
 ok=(~singular)&(d<=1)&(mm<=600)
 if '_3_1_' in key:assert ok.all()
 print(key,len(a),round(kg.sum(),2),int(ok.sum()),int(singular.sum()),int((d>1).sum()),int((mm>600).sum()),round(mm.max(),2),round(d.max(),3))
 with open(key+'.loss.csv','w',newline='')as o:
  w=csv.writer(o,delimiter=';');w.writerow('removed;node1;node2;group;status;rho;uz_mm;eta;critical_bar;N_new;N_old'.split(';'))
  for j in range(len(a)):
   i=V[:,j].argmax()
   w.writerow([idx[j]+1,a[j]+1,b[j]+1,int(g[j]),'mechanism' if singular[j] else 'pass' if ok[j]else 'excess']+(['']*6 if singular[j] else [den[j],mm[j],d[j],idx[i]+1,R[i,j],N[i,2]]))
 return [key,len(xyz),len(a),kg.sum(),kg.sum()/size**2,uz,eta0,ok.sum(),singular.sum(),(~ok&~singular).sum(),mm.max(),d.max(),idx[z]+1,idx[zt]+1,err,worst]
