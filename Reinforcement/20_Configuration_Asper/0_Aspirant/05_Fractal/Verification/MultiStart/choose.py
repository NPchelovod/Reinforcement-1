"""Optional incumbent preservation after shared generation and two verified refinement paths."""
from pathlib import Path
import sys,shutil
from collections import defaultdict
from report import audit,write

def choose(directory):
    p=Path(directory)
    groups=defaultdict(dict)
    for r in audit(p):
        groups[(r['case'],r['seed'])][r['mode']]=r
    selected=[]
    out=p/'selected'
    out.mkdir(exist_ok=True)
    for (case,seed),pair in groups.items():
        a,b=pair['single'],pair['multi']
        pick=b if float(b['kg'])<float(a['kg'])-1e-7 else a
        for ext in ['.nodes','.bars']:shutil.copy2(p/(pick['id']+ext),out)
        selected.append(dict(case=case,seed=seed,id=pick['id'],source=pick['source'],path=pick['mode'],kg=pick['kg'],
            loss_checks=pick['losses'],bars=pick['bars'],used=int(a['count'])+int(b['count']),
            cap=int(a['cap'])+int(b['cap']),sum_s=float(b['init_s'])+float(a['stage_s'])+float(b['stage_s'])))
    write(out/'winners.csv',selected)
    return selected
if __name__=='__main__':
    for p in sys.argv[1:]:
        for r in choose(p):print(r['case'],r['id'],r['kg'])
