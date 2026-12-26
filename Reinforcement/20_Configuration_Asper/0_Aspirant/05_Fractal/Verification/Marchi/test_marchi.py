"""Smoke and regression checks. Pass a seed directory on the command line."""
from marchi import Pyramid,MarchiSolver,np,Path
import sys

def test(root):
    for key,kg in [('M_6_3_0_12000_H',4282.776652),('MR_6_3_1_24000_H',6418.252801),
                   ('M_10_3_0_12000_H',11066.479351),('MR_10_3_1_24000_H',12844.251541)]:
        d=Pyramid(root,key)
        seed=d.analyze(d.start)
        assert seed['valid'] and abs(seed['mass']-kg)<1.e-4
        p,r=MarchiSolver(d,4253,'size',12).solve()
        assert r['mass']<=seed['mass'] and r['valid'] and (p>=0).all()
        assert all(len(set(p[d.g==g]))<=3 for g in range(3))
        print(key,'seed and sizing OK')
    d=Pyramid(root,'M_6_3_0_12000_H')
    p=d.start.copy()
    p[[3,23,28,32,48,57,66,76,91,118,122,123,129,130,133,137,138,140,144,155,161,162,168,170,175,
       189,191,196,198,204,205,207,211,222,226,228,233,235,237,243,244,247,259,279]]=-1
    B=d.B[p>=0]
    assert np.linalg.matrix_rank(B)==B.shape[1]-1
    assert d.analyze(p) is None
    print('Mechanism independent of load rejected')
    d=Pyramid(root,'MR_6_3_1_24000_H')
    keep=d.g==0
    p,r=MarchiSolver(d,35929,'roof-tree',30).solve()
    assert (p[keep]>=0).all() and r['valid'] and r['peak']<=600. and d.count<=30
    print('Roof and trial budget OK')
if __name__=='__main__':test(Path(sys.argv[1]))
