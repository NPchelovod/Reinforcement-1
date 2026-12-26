"""Re-evaluate saved cases using the independent plate audit in the parent data folder."""
from pathlib import Path
import argparse,csv,sys,shutil,os
from marchi import Pyramid,np

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("original",type=Path,help="Original MARCHI data directory containing verify.py")
    parser.add_argument("output",type=Path,help="New directory for the recheck")
    parser.add_argument("series",type=Path,nargs='+')
    args=parser.parse_args()
    src=args.original.resolve()

    from plate_audit import verify
    folders=[x.resolve() for x in args.series]
    args.output.mkdir(parents=True,exist_ok=False)
    os.chdir(args.output)
    with open('independent.csv','w',newline='')as f:
        w=csv.writer(f,delimiter=';')
        w.writerow('key bars kg service_mm eta0 pass mechanism exceed peak_regular_mm eta_regular peak_loss eta_loss residual_N direct_diff_mm eta_G101 peak_G101 ok_G101'.split())
        for folder in folders:
            for row in csv.DictReader(open(folder/'summary.csv',encoding='utf-8-sig'),delimiter=';'):
                label=row['id']
                source=row['source']
                key=folder.name+'-'+label+'-'+source
                for suffix in ['.nodes','.bars']:
                    shutil.copyfile(folder/(label+suffix),key+suffix)
                assert np.allclose(np.loadtxt(src/(source+'.nodes')),np.loadtxt(key+'.nodes'))
                old=np.loadtxt(src/(source+'.bars'))
                new=np.loadtxt(key+'.bars')
                assert np.array_equal(old[new[:,0].astype(int)][:,[0,1,2,3,6]],new[:,[0,1,2,3,6]])
                if 'roof-' in label:assert (old[:,3]==0).sum()==(new[:,3]==0).sum()
                t=verify(key)
                assert len(t)==16
                assert abs(t[3]-float(row['kg']))<1e-5 and abs(t[5]-float(row['uz_mm']))<1e-5
                assert abs((max(t[6],t[11]) if '_3_1_' in key else t[6])-float(row['eta']))<1.e-6
                model=Pyramid(Path('.'),key)
                model.loads*=1.01
                rr=model.analyze(model.start)
                assert rr is not None
                w.writerow([key,t[2],t[3],t[5],t[6],*t[7:],rr['eta'].max(),rr['peak'],rr['valid']])
if __name__=='__main__':main()
