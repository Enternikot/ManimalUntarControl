# read game objects, transforms and box colliders straight from the bytes of a level file (no typetrees in a build)
import sys,struct,re,json,collections
sys.path.insert(0,'E:/ManimalMagDropSound/tools'); import up6, UnityPy
import numpy as np
def q2m(q):
    x,y,z,w=q; return np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],[2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],[2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])
class Scene:
    def __init__(s,path):
        env=UnityPy.load(path); s.f=[a for a in env.assets][0]; s.o=s.f.objects; s.go={}; s.tr={}; s.cache={}
        s.kind={k:o.type.value for k,o in s.o.items()}
        for k,o in s.o.items():
            c=s.kind[k]
            if c==1: s.go[k]=s.gameobj(o.get_raw_data())
            elif c in(4,224): s.tr[k]=s.trans(o.get_raw_data())
        s.goof={g['t']:k for k,g in s.go.items()}
    def gameobj(s,b):
        n,=struct.unpack_from('<i',b,0); p=4; comps=[]
        for _ in range(n): fid,pid=struct.unpack_from('<iq',b,p); comps.append(pid); p+=12
        layer,ln=struct.unpack_from('<iI',b,p); p+=8; name=b[p:p+ln].decode('utf8','replace'); p+=ln; p=(p+3)&~3; tag,act=struct.unpack_from('<H?',b,p)
        return {'c':comps,'layer':layer,'name':name,'active':act,'t':comps[0] if comps else None}
    def trans(s,b):
        v=struct.unpack_from('<iq4f3f3f',b,0); n,=struct.unpack_from('<i',b,52); fa=struct.unpack_from('<iq',b,56+12*n)[1]
        return {'go':v[1],'q':v[2:6],'p':np.array(v[6:9]),'s':np.array(v[9:12]),'f':fa}
    def world(s,t):
        if t in s.cache: return s.cache[t]
        a=s.tr[t]; m=np.eye(4); m[:3,:3]=q2m(a['q'])*a['s']; m[:3,3]=a['p']
        if a['f'] and a['f'] in s.tr: m=s.world(a['f'])@m
        s.cache[t]=m; return m
    def path(s,t):
        r=[]
        while t and t in s.tr: r.append(s.go.get(s.tr[t]['go'],{}).get('name','?')); t=s.tr[t]['f']
        return '/'.join(reversed(r))
if __name__=='__main__':
    pat=re.compile(sys.argv[2],re.I); sc=Scene(sys.argv[1]); print(sys.argv[1].split('/')[-1],len(sc.o),'objects',sc.f.unity_version)
    for k,g in sc.go.items():
        if pat.search(g['name']):
            t=g['t']; m=sc.world(t); comps=[]
            for c in g['c'][1:]:
                raw=sc.o[c].get_raw_data() if c in sc.o else b''; comps.append((sc.kind.get(c),len(raw),raw))
            print(sc.path(t)[-110:],'| layer',g['layer'],'on' if g['active'] else 'OFF','pos',np.round(m[:3,3],2).tolist(),'scale',np.round(np.linalg.norm(m[:3,:3],axis=0),2).tolist())
            for kd,n,raw in comps:
                if kd==65: print('     box',n,[round(x,3) for x in struct.unpack('<6f',raw[-24:])],'trigger',raw[24:].hex()[:60])
                elif kd==114: print('     mono',n,struct.unpack_from('<iq',raw,16),[x.decode('latin1') for x in re.findall(rb'[ -~]{4,}',raw)][:8])
                else: print('     ',kd,n)
