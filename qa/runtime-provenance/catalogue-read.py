"""Read the Microsoft Update Catalog entry only. No package install or authentication."""
import html, json, re, urllib.parse, urllib.request, urllib.error
q="https://www.catalog.update.microsoft.com/"
def req(path,form=None,method=None):
    r=urllib.request.Request(q+path,headers={"User-Agent":"Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0","Accept":"text/html"},data=urllib.parse.urlencode(form).encode() if form else None,method=method)
    with urllib.request.urlopen(r,timeout=28) as db:return db.read(2*1024*1024).decode("utf-8","replace")
try:
    page=req("Search.aspx?q=KB5021233")
    rows=re.findall(r"<tr\b.*?</tr>",page,flags=re.I|re.S)
    data={}
    for row in rows:
        words=html.unescape(re.sub(r"\s+"," ",re.sub(r"<[^>]+>"," ",row)))
        if ("2022-12 Cumulative Update for Windows 10 Version 22H2 for x64-based Systems (KB5021233)" in words and "Dynamic" not in words):
            ids=re.findall(r"[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}",row)
            print("ORIGINAL_ROW",json.dumps({"title":words[:340].strip(),"ids":list(dict.fromkeys(ids))}))
            if ids:
                id=ids[0]
                val=json.dumps([{"size":0,"updateID":id,"uidInfo":id}])
                dlg=req("DownloadDialog.aspx",{"updateIDs":val},method="POST")
                urls=sorted(set(re.findall(r"https?://[a-z0-9._-]*\.windowsupdate\.com/[A-Za-z0-9/._-]+\.(?:msu|cab)",dlg,re.I)))
                meta=[re.sub(r"\s+"," ",html.unescape(m)) for m in re.findall(r"\.digest\s*=\s*'([^']+)'",dlg)]
                print("ORIGINAL_DIALOG",json.dumps({"id":id,"urls":urls,"catalogDigests":meta,"windowsFilename": "5021233" in dlg}))
                for u in urls:
                    if u.startswith("https://"):
                        try:
                            with urllib.request.urlopen(urllib.request.Request(u,method="HEAD"),timeout=30) as r:
                                print("ORIGINAL_HEAD",r.status,r.headers.get("Content-Length"))
                        except urllib.error.HTTPError as e: print("ORIGINAL_HEAD",e.code)
                break
    else: print("ORIGINAL_ROW_UNAVAILABLE")
except Exception as e: print("ORIGINAL_CATALOGUE_NOT_VERIFIED",type(e).__name__,str(e))
