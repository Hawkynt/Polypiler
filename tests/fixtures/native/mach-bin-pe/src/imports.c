__declspec(dllimport) unsigned __stdcall GetTickCount(void);
__declspec(dllimport) unsigned __stdcall OrdinalRoutine(void);

int start(void) {
  return (int)(GetTickCount() + OrdinalRoutine());
}
