"""The survey of ADR 0601: foreign declarations and I3 interop features in the pinned corpus.

usage: survey.py <hits.json> <trees dir>
<trees dir>/<checkout>/ holds the source files of each pin as extract.sh writes them. Prints one line per
repository with <feature>=<lines>/<files>; hits.json lists every hit as [path, line, text]. A line that
starts as a comment is skipped; patterns are per language (case-insensitive for BASIC only).
"""
import re, sys, json, os
repos=[("Hawkynt/PB-Compiler","PB-Compiler.Hawkynt","0d73acbea185a2597357d53f7ce9acb44758ba76"),
("Hawkynt/Hawkynt.github.io","Hawkynt.github.io","b3a8a8e92cbca83475986391c3cac56f0b185d29"),
("Hawkynt/MediaDroid","MediaDroyd.Hawkynt","7f8b6b995cbe54a6afb290a900748393bf01e272"),
("Hawkynt/CompressionWorkbench","CompressionWorkbench.Hawkynt","21e609396e8fceb80e49185cc34cab7bce7f6483"),
("Hawkynt/PNGCrushCS","PNGCrushCS.Hawkynt","9d8117695e12457bf0c1158d1fc6ebccc53acc45")]
I=re.I
P={
 'cs':{
  'foreign-decl':[r'\[\s*(DllImport|LibraryImport)\s*\(', r'\bstatic\s+extern\s'],
  'callbacks':[r'UnmanagedFunctionPointer', r'delegate\s*\*\s*unmanaged', r'GetFunctionPointerForDelegate', r'UnmanagedCallersOnly'],
  'varargs':[r'__arglist', r'\bArgIterator\b'],
  'runtime-load':[r'NativeLibrary\.(Load|TryLoad|GetExport|TryGetExport)', r'"(LoadLibrary\w*|GetProcAddress|dlopen|dlsym)"', r'GetDelegateForFunctionPointer'],
  'com':[r'\[\s*ComImport', r'\[\s*InterfaceType\s*\(', r'GeneratedComInterface', r'CoCreateInstance', r'Type\.GetTypeFromProgID', r'Type\.GetTypeFromCLSID', r'Marshal\.(ReleaseComObject|FinalReleaseComObject|GetActiveObject|GetIUnknownForObject|GetObjectForIUnknown)', r'\bComWrappers\b'],
  'automation-types':[r'UnmanagedType\.(BStr|SafeArray|Struct|IDispatch|IUnknown|Currency|VariantBool|Interface)', r'\bVariantWrapper\b', r'\bDispatchWrapper\b', r'"(SysAllocString\w*|VariantClear|VariantInit)"'],
  'x87-by-value':[],
 },
 'bas':{
  'foreign-decl':[r'^\s*DECLARE\s+(SUB|FUNCTION)\b.*\bLIB\b'],
  'callbacks':[r'\bCODEPTR\s*\(', r'\bCALLBACK\s+FUNCTION\b'],
  'varargs':[r'^\s*DECLARE\b.*\bCDECL\b.*\.\.\.'],
  'runtime-load':[r'\bCALL\s+DWORD\b', r'\bLoadLibrary\w*\b', r'\bGetProcAddress\b', r'\bIMPORT\s+(ADDR|LIB)\b'],
  'com':[r'\bNEWCOM\b', r'\bANYCOM\b', r'\bOBJECT\s+(CALL|GET|LET|SET)\b', r'^\s*INTERFACE\s+(IDBIND\s+)?\w+', r'\bAS\s+(IDISPATCH|IUNKNOWN|DISPATCH)\b', r'\bLET\s+\w+\s*=\s*(NEWCOM|ANYCOM|GETCOM)'],
  'automation-types':[r'\bAS\s+VARIANT\b', r'\bAS\s+CURRENCYX?\b', r'\bAS\s+WSTRING\b', r'\bVARIANT\$\s*\(', r'\bVARIANTVT\b'],
  'x87-by-value':[r'^\s*DECLARE\b.*\bLIB\b.*\bBYVAL\s+\w+\s+AS\s+EXT\b', r'^\s*DECLARE\b.*\bLIB\b.*\)\s*AS\s+EXT\b'],
 },
 'js':{
  'foreign-decl':[r'\brequire\s*\(\s*[\'"](ffi-napi|ffi|ref-napi|koffi)[\'"]', r'process\.dlopen', r'WebAssembly\.instantiate'],
  'callbacks':[],'varargs':[],
  'runtime-load':[r'process\.dlopen'],
  'com':[r'\bnew\s+ActiveXObject\b', r'\bWScript\.CreateObject\b', r'\bGetObject\s*\('],
  'automation-types':[r'\bVBArray\b', r'\bEnumerator\s*\('],
  'x87-by-value':[],
 },
 'kt':{
  'foreign-decl':[r'\bexternal\s+fun\b', r'^\s*(public\s+|private\s+|static\s+)*native\s+\w'],
  'callbacks':[],'varargs':[],
  'runtime-load':[r'System\.loadLibrary', r'System\.load\('],
  'com':[],'automation-types':[],'x87-by-value':[],
 },
 'c':{
  'foreign-decl':[r'\bJNIEXPORT\b', r'^\s*extern\s+"C"'],
  'callbacks':[r'->Call(Static)?\w*Method\w*\s*\(', r'\bRegisterNatives\b'],
  'varargs':[r'\bva_list\b', r'^\s*[\w\*\s]+\([^)]*\.\.\.\s*\)\s*[;{]'],
  'runtime-load':[r'\bdlopen\s*\(', r'\bdlsym\s*\(', r'\bLoadLibrary\w*\s*\(', r'\bGetProcAddress\s*\('],
  'com':[r'\bCoCreateInstance\b', r'\bIUnknown\b', r'\bIDispatch\b'],
  'automation-types':[r'\bBSTR\b', r'\bVARIANT\b', r'\bSAFEARRAY\b'],
  'x87-by-value':[r'\blong\s+double\b'],
 },
 'py':{
  'foreign-decl':[r'\bctypes\.(cdll|windll|CDLL|WinDLL|PyDLL|OleDLL)\b', r'\bfrom\s+ctypes\b', r'\bimport\s+ctypes\b', r'\bcffi\b'],
  'callbacks':[r'\bCFUNCTYPE\b', r'\bWINFUNCTYPE\b'],'varargs':[],
  'runtime-load':[r'\bctypes\.(cdll|windll)\.LoadLibrary', r'\bCDLL\s*\('],
  'com':[r'\bwin32com\b', r'\bcomtypes\b'],'automation-types':[],'x87-by-value':[r'c_longdouble'],
 },
}
ext={'.cs':'cs','.bas':'bas','.inc':'bas','.js':'js','.mjs':'js','.kt':'kt','.java':'kt','.c':'c','.cpp':'c','.cc':'c','.h':'c','.hpp':'c','.py':'py'}
comment={'cs':r'^\s*(//|\*|/\*)','js':r'^\s*(//|\*|/\*)','kt':r'^\s*(//|\*|/\*)','c':r'^\s*(//|\*|/\*)','py':r'^\s*#','bas':r"^\s*('|REM\b)"}
feats=['foreign-decl','callbacks','varargs','runtime-load','com','automation-types','x87-by-value']
res={}
T=sys.argv[2]
for name,d,pin in repos:
    root=os.path.join(T,d)
    for dp,_,fs in os.walk(root):
        for fn in fs:
            e=next((k for k in ext if fn.lower().endswith(k)),None)
            if not e: continue
            lang=ext[e]; flags=I if lang=='bas' else 0
            path=os.path.join(dp,fn); rel=os.path.relpath(path,root)
            text=open(path,'rb').read().decode('utf-8','replace')
            pats=[(ft,re.compile(p,flags)) for ft in feats for p in P[lang][ft]]
            for ln,line in enumerate(text.split('\n'),1):
                if re.search(comment[lang],line,flags): continue
                hit=set()
                for ft,rx in pats:
                    if ft not in hit and rx.search(line):
                        hit.add(ft); res.setdefault((name,ft),[]).append((rel,ln,line.strip()[:160]))
json.dump({f"{k[0]}|{k[1]}":sorted(v) for k,v in res.items()},open(sys.argv[1],'w'),indent=1)
for name,_,_ in repos:
    print(name, ' '.join(f"{ft}={len(res.get((name,ft),[]))}/{len(set(x[0] for x in res.get((name,ft),[])))}" for ft in feats))
