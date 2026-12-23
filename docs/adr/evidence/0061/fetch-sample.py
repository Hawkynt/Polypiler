import sys, json, urllib.request, urllib.parse, concurrent.futures as cf, os
repo, sha, outdir, names, n = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4].split(','), int(sys.argv[5])
def head(name):
    url=f"https://raw.githubusercontent.com/{repo}/{sha}/v1/"+urllib.parse.quote(name)
    req=urllib.request.Request(url, headers={"Range":"bytes=0-%d"%(n-1),"User-Agent":"research"})
    data=urllib.request.urlopen(req, timeout=60).read().decode()
    # cut to complete objects: find top-level '{' entries
    cases=[]; depth=0; start=None; instr=False; esc=False
    for i,ch in enumerate(data):
        if instr:
            if esc: esc=False
            elif ch=='\\': esc=True
            elif ch=='"': instr=False
            continue
        if ch=='"': instr=True
        elif ch=='{':
            if depth==1 or (depth==0): pass
            if depth==1: start=i
            depth+=1
        elif ch=='}':
            depth-=1
            if depth==1 and start is not None:
                cases.append(json.loads(data[start:i+1])); start=None
        elif ch=='[' and depth==0: depth=1
    json.dump(cases, open(os.path.join(outdir,name),'w'))
    return name,len(cases)
with cf.ThreadPoolExecutor(16) as ex:
    for r in ex.map(head,names): pass
print("done",len(names))
