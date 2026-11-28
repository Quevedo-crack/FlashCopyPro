#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shellapi.h>
#include <cwchar>
#include <new>

// Extensión nativa x64: reutiliza el elemento Pegar existente del menú del
// Explorador y lo dirige a FlashCopy, sin añadir una segunda entrada.
static const CLSID CLSID_FlashCopyPaste = { 0xB7A48E31, 0x523C, 0x4E2B, { 0x9A, 0x3A, 0x8F, 0x2B, 0x47, 0xD9, 0x2E, 0x61 } };
static HMODULE g_module;
static volatile LONG g_locks = 0;

static bool IsPasteText(const wchar_t* text) {
  wchar_t clean[128]; size_t n = 0;
  for (const wchar_t* p = text; *p && n + 1 < 128; ++p) if (*p != L'&') clean[n++] = *p;
  while (n && (clean[n - 1] == L' ' || clean[n - 1] == L'.')) --n;
  clean[n] = 0;
  return _wcsicmp(clean, L"Pegar") == 0 || _wcsicmp(clean, L"Paste") == 0;
}

class PasteExtension : public IContextMenu, public IShellExtInit {
  volatile LONG refs_;
  wchar_t folder_[MAX_PATH];
  bool replaced_;
public:
  PasteExtension() : refs_(1), replaced_(false) { folder_[0] = 0; InterlockedIncrement(&g_locks); }
  ~PasteExtension() { InterlockedDecrement(&g_locks); }

  STDMETHODIMP QueryInterface(REFIID iid, void** out) {
    if (!out) return E_POINTER;
    if (iid == IID_IUnknown || iid == IID_IContextMenu) *out = static_cast<IContextMenu*>(this);
    else if (iid == IID_IShellExtInit) *out = static_cast<IShellExtInit*>(this);
    else { *out = nullptr; return E_NOINTERFACE; }
    AddRef(); return S_OK;
  }
  STDMETHODIMP_(ULONG) AddRef() { return InterlockedIncrement(&refs_); }
  STDMETHODIMP_(ULONG) Release() { ULONG n = InterlockedDecrement(&refs_); if (!n) delete this; return n; }

  STDMETHODIMP Initialize(PCIDLIST_ABSOLUTE pidl, IDataObject*, HKEY) {
    if (!pidl || !SHGetPathFromIDListW(pidl, folder_)) folder_[0] = 0;
    return S_OK;
  }

  STDMETHODIMP QueryContextMenu(HMENU menu, UINT, UINT first, UINT last, UINT flags) {
    replaced_ = false;
    if ((flags & CMF_DEFAULTONLY) || first > last) return S_OK;
    int count = GetMenuItemCount(menu);
    for (int i = 0; i < count; ++i) {
      wchar_t text[128] = { 0 };
      if (!GetMenuStringW(menu, i, text, 127, MF_BYPOSITION)) continue;
      if (!IsPasteText(text)) continue;
      MENUITEMINFOW info = { sizeof(info) }; info.fMask = MIIM_ID; info.wID = first;
      if (SetMenuItemInfoW(menu, i, TRUE, &info)) { replaced_ = true; return MAKE_HRESULT(SEVERITY_SUCCESS, 0, 1); }
    }
    return S_OK;
  }

  STDMETHODIMP InvokeCommand(CMINVOKECOMMANDINFO* info) {
    if (!info || HIWORD(info->lpVerb) || LOWORD(info->lpVerb) != 0 || !replaced_) return E_INVALIDARG;
    wchar_t path[MAX_PATH]; if (!GetModuleFileNameW(g_module, path, MAX_PATH)) return E_FAIL;
    wchar_t* slash = wcsrchr(path, L'\\'); if (!slash) return E_FAIL; slash[1] = 0;
    wchar_t exe[MAX_PATH]; if (swprintf(exe, MAX_PATH, L"%lsFlashCopy.exe", path) < 0) return E_FAIL;
    const wchar_t* dir = folder_;
    wchar_t args[MAX_PATH + 16]; if (swprintf(args, MAX_PATH + 16, L"/paste \"%ls\"", dir) < 0) return E_FAIL;
    HINSTANCE result = ShellExecuteW(info->hwnd, L"open", exe, args, dir, SW_SHOWNORMAL);
    return reinterpret_cast<INT_PTR>(result) > 32 ? S_OK : E_FAIL;
  }

  STDMETHODIMP GetCommandString(UINT_PTR command, UINT flags, UINT*, LPSTR name, UINT chars) {
    if (command != 0) return E_INVALIDARG;
    if (flags == GCS_VERBA) { lstrcpynA(name, "FlashCopy.Paste", chars); return S_OK; }
    if (flags == GCS_VERBW) { lstrcpynW(reinterpret_cast<LPWSTR>(name), L"FlashCopy.Paste", chars); return S_OK; }
    if (flags == GCS_HELPTEXTA) { lstrcpynA(name, "Pegar con FlashCopy", chars); return S_OK; }
    if (flags == GCS_HELPTEXTW) { lstrcpynW(reinterpret_cast<LPWSTR>(name), L"Pegar con FlashCopy", chars); return S_OK; }
    return S_OK;
  }
};

class Factory : public IClassFactory {
  volatile LONG refs_;
public:
  Factory() : refs_(1) {}
  STDMETHODIMP QueryInterface(REFIID iid, void** out) {
    if (!out) return E_POINTER;
    if (iid != IID_IUnknown && iid != IID_IClassFactory) { *out = nullptr; return E_NOINTERFACE; }
    *out = this; AddRef(); return S_OK;
  }
  STDMETHODIMP_(ULONG) AddRef() { return InterlockedIncrement(&refs_); }
  STDMETHODIMP_(ULONG) Release() { ULONG n = InterlockedDecrement(&refs_); if (!n) delete this; return n; }
  STDMETHODIMP CreateInstance(IUnknown* outer, REFIID iid, void** out) {
    if (outer) return CLASS_E_NOAGGREGATION;
    PasteExtension* ext = new (std::nothrow) PasteExtension(); if (!ext) return E_OUTOFMEMORY;
    HRESULT hr = ext->QueryInterface(iid, out); ext->Release(); return hr;
  }
  STDMETHODIMP LockServer(BOOL lock) { if (lock) InterlockedIncrement(&g_locks); else InterlockedDecrement(&g_locks); return S_OK; }
};

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) { if (reason == DLL_PROCESS_ATTACH) { g_module = module; DisableThreadLibraryCalls(module); } return TRUE; }
extern "C" __declspec(dllexport) HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID clsid, REFIID iid, void** out) {
  if (clsid != CLSID_FlashCopyPaste) return CLASS_E_CLASSNOTAVAILABLE;
  Factory* factory = new (std::nothrow) Factory(); if (!factory) return E_OUTOFMEMORY;
  HRESULT hr = factory->QueryInterface(iid, out); factory->Release(); return hr;
}
extern "C" __declspec(dllexport) HRESULT STDAPICALLTYPE DllCanUnloadNow() { return g_locks ? S_FALSE : S_OK; }
