import glob,re,sys,os
try:
    tot=0;per={}
    for f in sorted(glob.glob("logs/*.log")):
        n=sum(1 for l in open(f) if re.search(r"\bERROR\b",l)); per[os.path.basename(f)]=n; tot+=n
    assert open("answer.txt").read().strip()==str(tot) and re.fullmatch(r"\d+\s*",open("answer.txt").read())
    got={}
    for l in open("per_file.txt").read().strip().splitlines():
        k,v=l.split(":"); got[k.strip()]=int(v)
    assert got==per,(got,per)
    assert list(got)==sorted(got)
except Exception as ex:
    print("FAIL",repr(ex)[:300]);sys.exit(1)
print("PASS")
