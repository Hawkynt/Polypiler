#include "com_abi.h"
__declspec(dllimport) BSTR STDCALL SysAllocStringLen(const WCHAR *, unsigned int);
__declspec(dllimport) unsigned int STDCALL SysStringLen(BSTR);
__declspec(dllimport) void *STDCALL HeapAlloc(void *, unsigned long, unsigned long long);
__declspec(dllimport) int STDCALL HeapFree(void *, unsigned long, void *);
__declspec(dllimport) void *STDCALL GetProcessHeap(void);
static long g_objects, g_locks;
typedef struct { ICalc iface; long refs; } Calc;
static HRESULT STDCALL Calc_QI(ICalc *self, const GUID *iid, void **out) {
  if (!out) return E_POINTER;
  if (guid_eq(iid, &IID_IUnknown) || guid_eq(iid, &IID_ICalc)) { *out = self; self->lpVtbl->AddRef(self); return S_OK; }
  *out = 0; return E_NOINTERFACE;
}
static ULONG STDCALL Calc_AddRef(ICalc *self) { return (ULONG)++((Calc *)self)->refs; }
static ULONG STDCALL Calc_Release(ICalc *self) {
  Calc *c = (Calc *)self; long r = --c->refs;
  if (r == 0) { HeapFree(GetProcessHeap(), 0, c); --g_objects; }
  return (ULONG)r;
}
static HRESULT STDCALL Calc_Add(ICalc *self, int a, int b, int *result) {
  (void)self; if (!result) return E_POINTER;
  *result = (int)((unsigned)a + (unsigned)b); return S_OK;
}
static HRESULT STDCALL Calc_Greet(ICalc *self, BSTR name, BSTR *result) {
  (void)self; if (!result) return E_POINTER;
  static const WCHAR hello[] = {'H','e','l','l','o',',',' '};
  unsigned n = name ? SysStringLen(name) : 0;
  WCHAR buf[256]; unsigned k = 0;
  for (unsigned i = 0; i < 7; ++i) buf[k++] = hello[i];
  for (unsigned i = 0; i < n && k < 255; ++i) buf[k++] = name[i];
  *result = SysAllocStringLen(buf, k); return S_OK;
}
static HRESULT STDCALL Calc_Scale(ICalc *self, double x, double *result) {
  (void)self; if (!result) return E_POINTER; *result = x * 2.5; return S_OK;
}
static const ICalcVtbl CalcVtbl = {Calc_QI, Calc_AddRef, Calc_Release, Calc_Add, Calc_Greet, Calc_Scale};
static HRESULT STDCALL CF_QI(IClassFactory *self, const GUID *iid, void **out) {
  if (!out) return E_POINTER;
  if (guid_eq(iid, &IID_IUnknown) || guid_eq(iid, &IID_IClassFactory)) { *out = self; return S_OK; }
  *out = 0; return E_NOINTERFACE;
}
static ULONG STDCALL CF_AddRef(IClassFactory *self) { (void)self; return 2; }
static ULONG STDCALL CF_Release(IClassFactory *self) { (void)self; return 1; }
static HRESULT STDCALL CF_Create(IClassFactory *self, void *outer, const GUID *iid, void **out) {
  (void)self; if (!out) return E_POINTER; *out = 0;
  if (outer) return CLASS_E_NOAGGREGATION;
  Calc *c = HeapAlloc(GetProcessHeap(), 0, sizeof(Calc));
  c->iface.lpVtbl = &CalcVtbl; c->refs = 1; ++g_objects;
  HRESULT hr = Calc_QI(&c->iface, iid, out);
  Calc_Release(&c->iface);
  return hr;
}
static HRESULT STDCALL CF_Lock(IClassFactory *self, int lock) { (void)self; g_locks += lock ? 1 : -1; return S_OK; }
static const IClassFactoryVtbl CFVtbl = {CF_QI, CF_AddRef, CF_Release, CF_Create, CF_Lock};
static IClassFactory g_factory = {&CFVtbl};
__declspec(dllexport) HRESULT STDCALL DllGetClassObject(const GUID *clsid, const GUID *iid, void **out) {
  if (!out) return E_POINTER; *out = 0;
  if (!guid_eq(clsid, &CLSID_Calc)) return CLASS_E_CLASSNOTAVAILABLE;
  return CF_QI(&g_factory, iid, out);
}
__declspec(dllexport) HRESULT STDCALL DllCanUnloadNow(void) { return (g_objects == 0 && g_locks == 0) ? S_OK : 1; }
int STDCALL _DllMainCRTStartup(void *h, unsigned long r, void *p) { (void)h; (void)r; (void)p; return 1; }
int _fltused = 0;
