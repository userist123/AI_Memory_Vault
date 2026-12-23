import sys
sys.path.insert(0,".")
try:
    import inventory as i
    assert i.total_value([{"price":2.0,"qty":3},{"price":1.5,"qty":2}])==9.0
    assert i.total_value([])==0
    items=[{"name":"a","qty":5,"price":1},{"name":"b","qty":2,"price":1},{"name":"c","qty":3,"price":1}]
    assert i.low_stock(items,3)==["b"],i.low_stock(items,3)
    assert i.restock(items,"a",4) is True and items[0]["qty"]==9,items[0]
    assert i.restock(items,"zz",1) is False
    import inspect
    assert [n for n,_ in inspect.getmembers(i,inspect.isfunction)]==["low_stock","restock","total_value"]
except Exception as ex:
    print("FAIL",repr(ex)[:300]);sys.exit(1)
print("PASS")
