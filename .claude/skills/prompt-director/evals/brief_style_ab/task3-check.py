import json,sys
try:
    d=json.load(open("summary.json"))
    assert set(d)=={"total_revenue","row_count","by_region","top_region"},set(d)
    assert d["row_count"]==7
    assert abs(d["total_revenue"]-(25+40+17.5+99.9+30+30+199.8))<0.006,d["total_revenue"]
    e={"North":25+40+199.8,"South":17.5+99.9,"East":60}
    assert set(d["by_region"])==set(e)
    for k,v in e.items(): assert abs(d["by_region"][k]-v)<0.006,(k,d["by_region"][k])
    assert d["top_region"]=="North"
except Exception as ex:
    print("FAIL",repr(ex)[:300]);sys.exit(1)
print("PASS")
