import sys,re
f,mx=sys.argv[1],int(sys.argv[2]); L=open(f,encoding='utf-8-sig').read().split('\n')
for n in sys.argv[3:]:
    for i,l in enumerate(L):
        if re.search(r'\b'+re.escape(n)+r'(<\w+>)?(\(|$| =>)',l) and re.match(r'\s{4,16}(public|private|protected|internal|static|void|override|virtual|async)',l) and not l.strip().endswith(';'):
            ind=len(l)-len(l.lstrip()); out=[l]
            for k in range(i+1,min(i+mx,len(L))):
                out.append(L[k])
                if L[k].startswith(' '*ind+'}') : break
            print(f'--- {f}:{i+1}'); print('\n'.join(x for x in out if 'Evidence:' not in x and 'Reimplemented' not in x and '[Token' not in x and '[Address' not in x))
