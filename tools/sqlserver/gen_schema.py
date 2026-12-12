import sqlite3,re,sys
c=sqlite3.connect(sys.argv[1])
BIN="Latin1_General_100_BIN2"; CI="Latin1_General_100_CI_AS_SC"
tables=[r[0] for r in c.execute("select name from sqlite_master where type='table' and name not like 'sqlite_%' order by name")]
# FK order
deps={t:{r[2] for r in c.execute(f"pragma foreign_key_list('{t}')") if r[2]!=t} for t in tables}
order=[];seen=set()
def visit(t):
    if t in seen: return
    seen.add(t)
    for d in sorted(deps[t]): visit(d)
    order.append(t)
for t in tables: visit(t)
keycols={}
for t in tables:
    ks=set(r[5] and r[1] for r in c.execute(f"pragma table_info('{t}')") if r[5])
    for idx in c.execute(f"pragma index_list('{t}')").fetchall():
        for r in c.execute(f"pragma index_info('{idx[1]}')"): ks.add(r[2])
    keycols[t]=ks-{0,None}
def q(n): return f"[{n}]"
out=["-- Release Master: Schema für Microsoft SQL Server (entspricht SQLite-Schema "+str(c.execute('pragma user_version').fetchone()[0])+").",
     "-- Erzeugt aus dem SQLite-Schema mit tools/sqlserver/gen_schema.py, danach von Hand geprüft. Blöcke durch GO getrennt.",""]
for t in order:
    sql=c.execute("select sql from sqlite_master where name=?", (t,)).fetchone()[0]
    cols=c.execute(f"pragma table_info('{t}')").fetchall()
    pks=[r for r in sorted(cols,key=lambda r:r[5]) if r[5]]
    lines=[]
    for cid,name,typ,notnull,dflt,pk in cols:
        m=re.search(r'\b'+re.escape(name)+r'\b[^,]*', sql)
        decl=m.group(0) if m else ''
        nocase='NOCASE' in decl.upper()
        auto= 'AUTOINCREMENT' in decl.upper()
        if typ.upper()=='INTEGER':
            s=f"{q(name)} BIGINT"
            if auto: s+=" IDENTITY(1,1)"
        else:
            ln="400" if name in keycols[t] else "MAX"
            s=f"{q(name)} NVARCHAR({ln}) COLLATE {CI}"
        if notnull or pk: s+=" NOT NULL"
        if dflt is not None:
            d=dflt
            if d.startswith("'"): d="N"+d
            s+=f" CONSTRAINT {q('df_'+t+'_'+name)} DEFAULT ({d})"
        lines.append(s)
    if pks: lines.append(f"CONSTRAINT {q('pk_'+t)} PRIMARY KEY ({', '.join(q(r[1]) for r in pks)})")
    for idx in c.execute(f"pragma index_list('{t}')").fetchall():
        if idx[3]=='u':
            cs=[r[2] for r in c.execute(f"pragma index_info('{idx[1]}')")]
            lines.append(f"CONSTRAINT {q('uq_'+t+'_'+'_'.join(cs))} UNIQUE ({', '.join(q(x) for x in cs)})")
    fks={}
    for r in c.execute(f"pragma foreign_key_list('{t}')"):
        fks.setdefault(r[0],[]).append(r)
    for _,rs in fks.items():
        od=rs[0][6]
        s=f"CONSTRAINT {q('fk_'+t+'_'+rs[0][3])} FOREIGN KEY ({', '.join(q(r[3]) for r in rs)}) REFERENCES {q(rs[0][2])}({', '.join(q(r[4]) for r in rs)})"
        if od=='CASCADE': s+=" ON DELETE CASCADE"
        lines.append(s)
    out.append(f"CREATE TABLE {q(t)}(\n  "+",\n  ".join(lines)+"\n);")
    for idx in c.execute(f"pragma index_list('{t}')").fetchall():
        if idx[3]=='c':
            cs=[r[2] for r in c.execute(f"pragma index_info('{idx[1]}')")]
            out.append(f"CREATE INDEX {q(idx[1])} ON {q(t)}({', '.join(q(x) for x in cs)});")
    out.append("")
print("\n".join(out))
