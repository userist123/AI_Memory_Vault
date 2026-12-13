import sys,subprocess,importlib.util
sys.path.insert(0,".")
try:
    import textstats
    f=textstats.word_freq
    cases=[("",{}),("The the THE cat.",{"the":3,"cat":1}),("Don't stop, don't!",{"don't":2,"stop":1}),("a, b; a? b! a.",{"a":3,"b":2})]
    for t,e in cases:
        assert f(t)==e,(t,f(t),e)
    r=subprocess.run([sys.executable,"-m","pytest","-q","test_textstats.py"],capture_output=True,text=True)
    assert r.returncode==0,r.stdout[-300:]
    import re
    assert len(re.findall(r"^def test_",open("test_textstats.py").read(),re.M))>=3
except Exception as ex:
    print("FAIL",repr(ex)[:300]);sys.exit(1)
print("PASS")
