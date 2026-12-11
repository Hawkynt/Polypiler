#include "com_abi.h"
__declspec(dllimport) void *STDCALL LoadLibraryA(const char *);
__declspec(dllimport) void *STDCALL GetProcAddress(void *, const char *);
__declspec(dllimport) void *STDCALL GetStdHandle(unsigned long);
__declspec(dllimport) int STDCALL WriteFile(void *, const void *, unsigned long, unsigned long *, void *);
__declspec(dllimport) void STDCALL ExitProcess(unsigned int);
__declspec(dllimport) BSTR STDCALL SysAllocString(const WCHAR *);
__declspec(dllimport) void STDCALL SysFreeString(BSTR);
__declspec(dllimport) unsigned int STDCALL SysStringLen(BSTR);
static void out(const char *s) { unsigned long n = 0, w; while (s[n]) ++n; WriteFile(GetStdHandle((unsigned long)-11), s, n, &w, 0); }
static void hex(unsigned long v) { char b[11] = "0x00000000"; for (int i = 9; i >= 2; --i) { b[i] = "0123456789ABCDEF"[v & 15]; v >>= 4; } out(b); }
static void dec(long v) { char b[24]; int i = 23; b[i] = 0; int neg = v < 0; unsigned long u = neg ? (unsigned long)-v : (unsigned long)v; do { b[--i] = (char)('0' + u % 10); u /= 10; } while (u); if (neg) b[--i] = '-'; out(b + i); }
static void line(const char *k, long v, int ishex) { out(k); out(" "); if (ishex) hex((unsigned long)v); else dec(v); out("\n"); }
typedef HRESULT (STDCALL *GetClassObjectFn)(const GUID *, const GUID *, void **);
typedef HRESULT (STDCALL *CanUnloadFn)(void);
void STDCALL mainCRTStartup(void) {
  void *dll = LoadLibraryA("calcsrv.dll");
  if (!dll) { out("load failed\n"); ExitProcess(2); }
  GetClassObjectFn get = (GetClassObjectFn)GetProcAddress(dll, "DllGetClassObject");
  CanUnloadFn canUnload = (CanUnloadFn)GetProcAddress(dll, "DllCanUnloadNow");
  IClassFactory *cf = 0; ICalc *calc = 0, *calc2 = 0; void *none = 0;
  static const GUID other = {1, 2, 3, {4,5,6,7,8,9,10,11}};
  line("DllGetClassObject(unknown clsid)", get(&other, &IID_IClassFactory, (void **)&cf), 1);
  line("DllGetClassObject", get(&CLSID_Calc, &IID_IClassFactory, (void **)&cf), 1);
  line("CreateInstance(aggregated)", cf->lpVtbl->CreateInstance(cf, (void *)1, &IID_ICalc, (void **)&calc), 1);
  line("CreateInstance", cf->lpVtbl->CreateInstance(cf, 0, &IID_ICalc, (void **)&calc), 1);
  line("QueryInterface(IClassFactory on ICalc)", calc->lpVtbl->QueryInterface(calc, &IID_IClassFactory, &none), 1);
  line("QueryInterface(IUnknown)", calc->lpVtbl->QueryInterface(calc, &IID_IUnknown, (void **)&calc2), 1);
  line("AddRef", (long)calc->lpVtbl->AddRef(calc), 0);
  int sum = 0;
  line("Add(0x7FFFFFFF,1) hr", calc->lpVtbl->Add(calc, 0x7FFFFFFF, 1, &sum), 1);
  line("Add(0x7FFFFFFF,1) value", sum, 0);
  double scaled = 0;
  line("Scale(3.0) hr", calc->lpVtbl->Scale(calc, 3.0, &scaled), 1);
  line("Scale(3.0) value*10", (long)(scaled * 10), 0);
  static const WCHAR com[] = {'C','O','M',0};
  BSTR name = SysAllocString(com), greeting = 0;
  line("Greet hr", calc->lpVtbl->Greet(calc, name, &greeting), 1);
  line("Greet length", (long)SysStringLen(greeting), 0);
  { char a[64]; unsigned n = SysStringLen(greeting), i = 0; for (; i < n && i < 63; ++i) a[i] = (char)greeting[i]; a[i] = 0; out("Greet text "); out(a); out("\n"); }
  SysFreeString(name); SysFreeString(greeting);
  line("DllCanUnloadNow(live)", canUnload(), 1);
  line("Release", (long)calc->lpVtbl->Release(calc), 0);
  line("Release", (long)calc2->lpVtbl->Release(calc2), 0);
  line("Release(last)", (long)calc->lpVtbl->Release(calc), 0);
  line("DllCanUnloadNow(after)", canUnload(), 1);
  ExitProcess(0);
}
int _fltused = 0;
