import re,sys
try:
    t=open("README.md",encoding="utf-8").read()
    h=re.findall(r"^#+\s*(.+?)\s*$",t,re.M)
    assert h==["Tiny Tool 2","Install","Usage","Options","License"],h
    assert "outdated" not in t
    o=t.split("## Options")[1].split("## License")[0]
    b=[l for l in o.splitlines() if l.strip().startswith(("-","*"))]
    assert len(b)==2 and "--out" in b[0] and "--quiet" in b[1],b
    assert "pip install tinytool" in t and "tinytool input.txt" in t and "MIT" in t and "Tiny Tool converts files." in t
except Exception as ex:
    print("FAIL",repr(ex)[:300]);sys.exit(1)
print("PASS")
