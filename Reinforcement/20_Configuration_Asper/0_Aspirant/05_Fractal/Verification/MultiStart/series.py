"""Comparative series. Run inside an isolated directory prepared by Run.ps1."""
from pathlib import Path
from multi import getrows
import subprocess,sys
def call(*args):
    subprocess.run([sys.executable,'multi.py',*args],check=True)
def verify(casefile,out):
    f=Path(out)/'check.csv'
    with f.open('wb') as s:
        subprocess.run([str(Path('Trial.exe').resolve()),casefile,out],stdout=s,check=True)
    checks=getrows(f)
    rows=getrows(Path(out)/'refined.csv')
    assert len(checks)==len(rows) and {r['id'] for r in checks}=={r['id'] for r in rows}
    assert all(r['verified']=='True' for r in checks)
if __name__=='__main__':
    assert len(getrows(Path('seeds.csv')))==72
    call('main','--mode','both')
    call('repeat','--mode','both','--cases','H1','H6','H6K','R10x15x2x1','R12x12x2x1','XMR_6_3_1_24000','XMR_10_3_1_24000','--seeds','12172','20091')
    call('roof','--mode','both','--cases','XMR_10_3_1_24000','--seeds','35929')
    for k in ['main','repeat','roof']:verify('cases.txt',k)
