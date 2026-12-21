import sqlite3,sys,hashlib,os,shutil,time,json
DATA=r'C:\sddata'
def con():
    c=sqlite3.connect(DATA+r'\deployment.db',timeout=30); c.row_factory=sqlite3.Row; return c
def insert(c,t,**v):
    for r in c.execute(f'PRAGMA table_info("{t}")'):
        if r['name'] in v or r['pk'] or not r['notnull']: continue
        v[r['name']]='2026-01-01 00:00:00' if r['name'].endswith('Utc') else (0 if 'INT' in r['type'] else '')
    ks=list(v); cur=c.execute(f'INSERT INTO "{t}" ('+','.join(f'"{k}"' for k in ks)+') VALUES ('+','.join('?'*len(ks))+')',[v[k] for k in ks]); return cur.lastrowid
def store(path):
    b=open(path,'rb').read(); n=os.urandom(16).hex(); open(DATA+r'\packages'+'\\'+n,'wb').write(b); return n,hashlib.sha256(b).hexdigest(),len(b)
cmd=sys.argv[1]; c=con()
if cmd=='key': print(c.execute('select EnrollmentKeyProtected from Settings').fetchone()[0])
elif cmd=='approve':
    c.execute('update Clients set Status=1'); c.execute('update Settings set PollIntervalSeconds=30')
elif cmd=='optional':
    open('p.cmd','w').write('@echo off\r\necho %USERNAME%>C:\\out\\installed.txt\r\n'); n,h,s=store('p.cmd')
    p=insert(c,'Packages',Name='TestApp',IsEnabled=1,IsOptional=1,ApprovalStatus=1)
    insert(c,'PackageVersions',PackageId=p,Version='1.0',InstallerType=2,CommandFileName='p.cmd',PayloadFileName='p.cmd',PayloadStoredName=n,PayloadSha256=h,PayloadSize=s,IsCurrent=1,SuccessExitCodes='0'); print(p)
elif cmd=='agent':
    n,h,s=store(sys.argv[3]); c.execute('update Settings set AgentUpdateEnabled=1,AgentUpdateVersion=?,AgentUpdatePayloadName=?,AgentUpdateSha256=?,AgentUpdateSize=?',(sys.argv[2],n,h,s))
elif cmd=='sql':
    for r in c.execute(sys.argv[2]): print(json.dumps(dict(r)))
c.commit()
