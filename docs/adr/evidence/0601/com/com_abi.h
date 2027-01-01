/* The COM binary contract written out by hand: a vtable of __stdcall functions whose first
   three slots are IUnknown's. No Windows SDK header is used; on x64 __stdcall is the one
   Microsoft x64 calling convention. */
typedef long HRESULT;
typedef unsigned long ULONG;
typedef struct { unsigned int d1; unsigned short d2, d3; unsigned char d4[8]; } GUID;
typedef unsigned short WCHAR;
typedef WCHAR *BSTR;
#define S_OK 0L
#define E_NOINTERFACE ((HRESULT)0x80004002L)
#define E_POINTER ((HRESULT)0x80004003L)
#define CLASS_E_CLASSNOTAVAILABLE ((HRESULT)0x80040111L)
#define CLASS_E_NOAGGREGATION ((HRESULT)0x80040110L)
#define STDCALL __attribute__((stdcall))
static inline int guid_eq(const GUID *a, const GUID *b) {
  const unsigned char *x = (const unsigned char *)a, *y = (const unsigned char *)b;
  for (int i = 0; i < 16; ++i) if (x[i] != y[i]) return 0;
  return 1;
}
static const GUID IID_IUnknown = {0x00000000, 0x0000, 0x0000, {0xC0,0,0,0,0,0,0,0x46}};
static const GUID IID_IClassFactory = {0x00000001, 0x0000, 0x0000, {0xC0,0,0,0,0,0,0,0x46}};
/* A made-up interface and class of the prototype. */
static const GUID IID_ICalc = {0x6b9a4d10, 0x5c2e, 0x4f7a, {0x9e,0x11,0x2a,0x3b,0x4c,0x5d,0x6e,0x7f}};
static const GUID CLSID_Calc = {0x6b9a4d11, 0x5c2e, 0x4f7a, {0x9e,0x11,0x2a,0x3b,0x4c,0x5d,0x6e,0x7f}};
typedef struct ICalc ICalc;
typedef struct {
  HRESULT (STDCALL *QueryInterface)(ICalc *, const GUID *, void **);
  ULONG (STDCALL *AddRef)(ICalc *);
  ULONG (STDCALL *Release)(ICalc *);
  HRESULT (STDCALL *Add)(ICalc *, int a, int b, int *result);
  HRESULT (STDCALL *Greet)(ICalc *, BSTR name, BSTR *result); /* an Automation string in and out */
  HRESULT (STDCALL *Scale)(ICalc *, double x, double *result); /* a double by value */
} ICalcVtbl;
struct ICalc { const ICalcVtbl *lpVtbl; };
typedef struct IClassFactory IClassFactory;
typedef struct {
  HRESULT (STDCALL *QueryInterface)(IClassFactory *, const GUID *, void **);
  ULONG (STDCALL *AddRef)(IClassFactory *);
  ULONG (STDCALL *Release)(IClassFactory *);
  HRESULT (STDCALL *CreateInstance)(IClassFactory *, void *outer, const GUID *, void **);
  HRESULT (STDCALL *LockServer)(IClassFactory *, int);
} IClassFactoryVtbl;
struct IClassFactory { const IClassFactoryVtbl *lpVtbl; };
