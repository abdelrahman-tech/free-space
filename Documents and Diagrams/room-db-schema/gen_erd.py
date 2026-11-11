import json, subprocess, sys
def q(sql):
    out = subprocess.run(["su","postgres","-c",f"psql -d roomdb -X -tA -c \"{sql}\""],capture_output=True,text=True,check=True).stdout.strip()
    return json.loads(out) if out else []

cols = q("""select json_agg(r) from (
 select c.relname t, a.attname col, a.attnum n, format_type(a.atttypid,a.atttypmod) ty, a.attnotnull nn
 from pg_attribute a join pg_class c on c.oid=a.attrelid join pg_namespace s on s.oid=c.relnamespace
 where s.nspname='public' and c.relkind='r' and a.attnum>0 and not a.attisdropped order by c.relname,a.attnum) r""")
cons = q("""select json_agg(r) from (
 select c.relname t, k.contype ty, k.conname name, k.conkey, k.confkey, f.relname ft,
   (select json_agg(a.attname order by x.ord) from unnest(k.conkey) with ordinality x(attnum,ord) join pg_attribute a on a.attrelid=k.conrelid and a.attnum=x.attnum) cols,
   (select json_agg(a.attname order by x.ord) from unnest(k.confkey) with ordinality x(attnum,ord) join pg_attribute a on a.attrelid=k.confrelid and a.attnum=x.attnum) fcols,
   k.confdeltype del
 from pg_constraint k join pg_class c on c.oid=k.conrelid join pg_namespace s on s.oid=c.relnamespace
 left join pg_class f on f.oid=k.confrelid where s.nspname='public' and k.contype in ('p','u','f')) r""")
uidx = q("""select json_agg(r) from (select c.relname t, i.indisunique u, i.indpred is not null partial, i.indexprs is not null expr,
  (select json_agg(a.attname) from unnest(i.indkey) x(attnum) join pg_attribute a on a.attrelid=i.indrelid and a.attnum=x.attnum) cols
  from pg_index i join pg_class c on c.oid=i.indrelid join pg_namespace s on s.oid=c.relnamespace where s.nspname='public' and i.indisunique and not i.indisprimary) r""")

short = {"character varying":"varchar","timestamp with time zone":"timestamptz","character":"char","smallint":"int2","integer":"int4","bigint":"int8","boolean":"bool","time without time zone":"time"}
def ty(t):
    base = t.split("(")[0]
    s = short.get(base, base)
    return s.replace(" ","_")

tables = sorted({c["t"] for c in cols})
pk = {t:set() for t in tables}; uq = {t:set() for t in tables}; fk = {t:set() for t in tables}
nn = {(c["t"],c["col"]):c["nn"] for c in cols}
fks = []
for k in cons:
    if k["ty"]=="p": pk[k["t"]] |= set(k["cols"])
    elif k["ty"]=="u" and len(k["cols"])==1: uq[k["t"]] |= set(k["cols"])
    elif k["ty"]=="f": fks.append(k); fk[k["t"]] |= set(k["cols"])
for i in uidx:  # unique indexes (non-partial, single plain column) count as unique too
    if not i["partial"] and not i["expr"] and i["cols"] and len(i["cols"])==1: uq[i["t"]].add(i["cols"][0])

out = ["---","config:","  layout: elk","---","erDiagram"]
for t in tables:
    out.append(f"  {t} {{")
    for c in [c for c in cols if c["t"]==t]:
        tags=[]
        if c["col"] in pk[t]: tags.append("PK")
        if c["col"] in fk[t]: tags.append("FK")
        if c["col"] in uq[t] and c["col"] not in pk[t]: tags.append("UK")
        out.append(f"    {ty(c['ty'])} {c['col']}" + (" "+",".join(tags) if tags else ""))
    out.append("  }")

seen=set(); rels=[]
for k in fks:
    child, parent, ccols = k["t"], k["ft"], k["cols"]
    # drop the redundant discriminator-composite FKs' second column when a plain PK FK already says it
    key=(child,parent,tuple(ccols))
    if key in seen: continue
    seen.add(key)
    ident = bool(pk[child]) and (set(pk[child]) <= set(ccols) or set(ccols) <= pk[child])
    one = set(pk[child]) <= set(ccols) or (len(ccols)==1 and ccols[0] in uq[child])
    nullable = not all(nn[(child,c)] for c in ccols)
    left = "|o" if nullable else "||"          # parent side: 0..1 or exactly 1
    right = "o|" if one else "o{"               # child side: 0..1 or 0..*
    if one and ident: right = "o|"
    line = "--" if ident else ".."
    label = "_".join(ccols) if len(ccols)==1 else "+".join(c for c in ccols if not c.endswith("_type")) or "+".join(ccols)
    rels.append(f'  {parent} {left}{line}{right} {child} : "{label}"')
out += sorted(set(rels))
open("erd.mmd","w").write("\n".join(out)+"\n")
print(len(tables),"tables;",len(rels),"relationships")
