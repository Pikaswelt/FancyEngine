// FancyEngine TaskbarTap – Windows 11 XAML Visual-Tree TAP (wie TranslucentTB)
// Blendet die undurchsichtige Windows-11-Taskleisten-Füllung (BackgroundFill / BackgroundStroke)
// über die offizielle Windows-XAML-Diagnostics-API (xamlom.h) sauber aus und stellt sie
// beim Deaktivieren oder Beenden von FancyEngine automatisch wieder auf 100 % her.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <ocidl.h>
#include <xamlom.h>
#include <windows.foundation.h>
#include <windows.ui.xaml.h>
#include <windows.ui.core.h>
#include <atomic>
#include <mutex>
#include <vector>
#include <cmath>
#include <cwchar>

using namespace ABI::Windows::UI::Xaml;
using namespace ABI::Windows::UI::Core;

// {7E5A9B21-4C3D-4F8A-9E12-6A8B3C4D5E6F}
static const CLSID CLSID_FancyTaskbarTap =
{ 0x7e5a9b21, 0x4c3d, 0x4f8a, { 0x9e, 0x12, 0x6a, 0x8b, 0x3c, 0x4d, 0x5e, 0x6f } };

static const wchar_t* kSharedMemName = L"Local\\FancyEngine.TaskbarTap";
static const wchar_t* kEventName = L"Local\\FancyEngine.TaskbarTapEvent";

struct SharedTapState
{
    LONG Active;        // 1 = aktiv, 0 = normal (alles 1.0)
    LONG Shutdown;      // 1 = sauber beenden & 1.0 wiederherstellen
    DWORD HostPid;      // PID von FancyEngine.exe (für automatisches Wiederherstellen bei Exit/Crash)
    DWORD Reserved;
    double FillOpacity;   // 0.0 .. 1.0
    double StrokeOpacity; // 0.0 .. 1.0
};

static std::atomic<LONG> g_dllRefs{ 0 };

// Minimaler IDispatchedHandler zum sicheren Ausführen auf dem XAML-UI-Thread
class SimpleDispatchHandler final : public IDispatchedHandler, public IAgileObject
{
public:
    using Fn = void (*)(void*);
    SimpleDispatchHandler(Fn fn, void* ctx) : m_refs(1), m_fn(fn), m_ctx(ctx) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == __uuidof(IDispatchedHandler))
        {
            *ppv = static_cast<IDispatchedHandler*>(this);
            AddRef();
            return S_OK;
        }
        if (riid == __uuidof(IAgileObject))
        {
            *ppv = static_cast<IAgileObject*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&m_refs)); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG r = static_cast<ULONG>(InterlockedDecrement(&m_refs));
        if (r == 0) delete this;
        return r;
    }

    HRESULT STDMETHODCALLTYPE Invoke() override
    {
        if (m_fn) m_fn(m_ctx);
        return S_OK;
    }

private:
    LONG m_refs;
    Fn m_fn;
    void* m_ctx;
};

struct TrackedElement
{
    InstanceHandle Handle;
    bool IsStroke;
    IUIElement* Element;
    ICoreDispatcher* Dispatcher;
};

class TaskbarTapSite final : public IObjectWithSite, public IVisualTreeServiceCallback2
{
public:
    TaskbarTapSite() : m_refs(1)
    {
        g_dllRefs.fetch_add(1);
    }

    ~TaskbarTapSite()
    {
        Cleanup();
        g_dllRefs.fetch_sub(1);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IObjectWithSite)
        {
            *ppv = static_cast<IObjectWithSite*>(this);
            AddRef();
            return S_OK;
        }
        if (riid == __uuidof(IVisualTreeServiceCallback) || riid == __uuidof(IVisualTreeServiceCallback2))
        {
            *ppv = static_cast<IVisualTreeServiceCallback2*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&m_refs)); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG r = static_cast<ULONG>(InterlockedDecrement(&m_refs));
        if (r == 0) delete this;
        return r;
    }

    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* pUnkSite) override
    {
        if (!pUnkSite)
        {
            Cleanup();
            return S_OK;
        }

        m_site = pUnkSite;
        m_site->AddRef();

        pUnkSite->QueryInterface(__uuidof(IXamlDiagnostics), reinterpret_cast<void**>(&m_diag));
        pUnkSite->QueryInterface(__uuidof(IVisualTreeService3), reinterpret_cast<void**>(&m_vts));

        OpenSharedState();
        ReadSharedState();

        if (m_vts)
        {
            m_vts->AdviseVisualTreeChange(this);
        }

        // Hintergrund-Thread horcht auf Änderungen & überwacht, ob FancyEngine noch läuft
        m_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        AddRef();
        m_watchThread = CreateThread(nullptr, 0, WatchThreadProc, this, 0, nullptr);
        if (!m_watchThread) Release();

        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetSite(REFIID riid, void** ppvSite) override
    {
        if (!ppvSite) return E_POINTER;
        if (!m_site) { *ppvSite = nullptr; return E_FAIL; }
        return m_site->QueryInterface(riid, ppvSite);
    }

    HRESULT STDMETHODCALLTYPE OnVisualTreeChange(ParentChildRelation relation, VisualElement element, VisualMutationType mutationType) override
    {
        (void)relation;
        if (mutationType == Remove)
        {
            std::lock_guard<std::mutex> lock(m_mutex);
            for (auto it = m_tracked.begin(); it != m_tracked.end(); ++it)
            {
                if (it->Handle == element.Handle)
                {
                    if (it->Element) it->Element->Release();
                    if (it->Dispatcher) it->Dispatcher->Release();
                    m_tracked.erase(it);
                    break;
                }
            }
            return S_OK;
        }

        if (mutationType != Add) return S_OK;

        const wchar_t* name = element.Name ? element.Name : L"";
        bool isFill = (_wcsicmp(name, L"BackgroundFill") == 0 ||
                       _wcsicmp(name, L"TaskbarBackground") == 0);
        bool isStroke = (_wcsicmp(name, L"BackgroundStroke") == 0 ||
                         _wcsicmp(name, L"BackgroundBorder") == 0);

        if (!isFill && !isStroke) return S_OK;
        if (!m_diag) return S_OK;

        IInspectable* insp = nullptr;
        if (FAILED(m_diag->GetIInspectableFromHandle(element.Handle, &insp)) || !insp)
            return S_OK;

        IUIElement* uiEl = nullptr;
        if (SUCCEEDED(insp->QueryInterface(__uuidof(IUIElement), reinterpret_cast<void**>(&uiEl))) && uiEl)
        {
            ICoreDispatcher* disp = nullptr;
            IDependencyObject* depObj = nullptr;
            if (SUCCEEDED(uiEl->QueryInterface(__uuidof(IDependencyObject), reinterpret_cast<void**>(&depObj))) && depObj)
            {
                depObj->get_Dispatcher(&disp);
                depObj->Release();
            }

            // Sofort anwenden (OnVisualTreeChange läuft bereits auf dem XAML-UI-Thread)
            double op = isStroke ? m_strokeOpacity.load() : m_fillOpacity.load();
            if (!m_active.load()) op = 1.0;
            uiEl->put_Opacity(op);

            std::lock_guard<std::mutex> lock(m_mutex);
            bool exists = false;
            for (const auto& t : m_tracked)
            {
                if (t.Handle == element.Handle) { exists = true; break; }
            }
            if (!exists)
            {
                m_tracked.push_back({ element.Handle, isStroke, uiEl, disp });
            }
            else
            {
                uiEl->Release();
                if (disp) disp->Release();
            }
        }
        insp->Release();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnElementStateChanged(InstanceHandle, VisualElementState, LPCWSTR) override
    {
        return S_OK;
    }

private:
    void OpenSharedState()
    {
        m_map = OpenFileMappingW(FILE_MAP_READ, FALSE, kSharedMemName);
        if (m_map)
            m_view = static_cast<const SharedTapState*>(MapViewOfFile(m_map, FILE_MAP_READ, 0, 0, sizeof(SharedTapState)));
        m_updateEvent = OpenEventW(SYNCHRONIZE, FALSE, kEventName);
    }

    bool ReadSharedState()
    {
        if (!m_view) OpenSharedState();
        if (!m_view) return false;
        bool active = m_view->Active != 0 && m_view->Shutdown == 0;
        double fill = m_view->FillOpacity;
        double stroke = m_view->StrokeOpacity;
        if (fill < 0.0) fill = 0.0;
        if (fill > 1.0) fill = 1.0;
        if (stroke < 0.0) stroke = 0.0;
        if (stroke > 1.0) stroke = 1.0;
        m_active.store(active);
        m_fillOpacity.store(active ? fill : 1.0);
        m_strokeOpacity.store(active ? stroke : 1.0);
        m_hostPid.store(m_view->HostPid);
        return m_view->Shutdown != 0;
    }

    static void ApplyOnUiThread(void* ctx)
    {
        auto* self = static_cast<TaskbarTapSite*>(ctx);
        self->ApplyAllTrackedOnUi();
        self->Release();
    }

    void ApplyAllTrackedOnUi()
    {
        bool active = m_active.load();
        double fill = active ? m_fillOpacity.load() : 1.0;
        double stroke = active ? m_strokeOpacity.load() : 1.0;

        std::lock_guard<std::mutex> lock(m_mutex);
        for (const auto& t : m_tracked)
        {
            if (!t.Element) continue;
            double target = t.IsStroke ? stroke : fill;
            double current = -1.0;
            if (SUCCEEDED(t.Element->get_Opacity(&current)) && std::abs(current - target) < 0.001)
                continue;
            t.Element->put_Opacity(target);
        }
    }

    void DispatchApplyAll()
    {
        std::vector<ICoreDispatcher*> dispatchers;
        {
            std::lock_guard<std::mutex> lock(m_mutex);
            for (const auto& t : m_tracked)
            {
                if (!t.Dispatcher) continue;
                bool dup = false;
                for (auto* existing : dispatchers)
                    if (existing == t.Dispatcher) { dup = true; break; }
                if (!dup)
                {
                    t.Dispatcher->AddRef();
                    dispatchers.push_back(t.Dispatcher);
                }
            }
        }
        for (auto* disp : dispatchers)
        {
            AddRef();
            auto* handler = new SimpleDispatchHandler(&TaskbarTapSite::ApplyOnUiThread, this);
            ABI::Windows::Foundation::IAsyncAction* op = nullptr;
            HRESULT hr = disp->RunAsync(CoreDispatcherPriority_Normal, handler, &op);
            if (op) op->Release();
            handler->Release();
            if (FAILED(hr)) Release();
            disp->Release();
        }
    }

    static DWORD WINAPI WatchThreadProc(LPVOID param)
    {
        auto* self = static_cast<TaskbarTapSite*>(param);
        self->WatchLoop();
        self->Release();
        return 0;
    }

    void WatchLoop()
    {
        HANDLE hostProc = nullptr;
        DWORD lastPid = 0;

        while (true)
        {
            DWORD pid = m_hostPid.load();
            if (pid != 0 && pid != lastPid)
            {
                if (hostProc) CloseHandle(hostProc);
                hostProc = OpenProcess(SYNCHRONIZE, FALSE, pid);
                lastPid = pid;
            }

            HANDLE waits[3];
            DWORD count = 0;
            if (m_stopEvent) waits[count++] = m_stopEvent;
            if (m_updateEvent) waits[count++] = m_updateEvent;
            if (hostProc) waits[count++] = hostProc;

            if (count == 0)
            {
                Sleep(250);
                continue;
            }

            DWORD res = WaitForMultipleObjects(count, waits, FALSE, 500);
            if (m_stopEvent && res == WAIT_OBJECT_0)
                break;

            if (hostProc && WaitForSingleObject(hostProc, 0) == WAIT_OBJECT_0)
            {
                // FancyEngine wurde beendet -> Taskleiste sauber auf 100 % zurücksetzen
                m_active.store(false);
                m_fillOpacity.store(1.0);
                m_strokeOpacity.store(1.0);
                DispatchApplyAll();
                break;
            }

            bool shutdown = ReadSharedState();
            DispatchApplyAll();
            if (shutdown) break;

            // Kurze Entprellung bei Event-Sturm
            Sleep(35);
        }

        if (hostProc) CloseHandle(hostProc);
    }

    void Cleanup()
    {
        if (m_stopEvent) SetEvent(m_stopEvent);
        if (m_watchThread)
        {
            WaitForSingleObject(m_watchThread, 1500);
            CloseHandle(m_watchThread);
            m_watchThread = nullptr;
        }
        if (m_vts)
        {
            m_vts->UnadviseVisualTreeChange(this);
            m_vts->Release();
            m_vts = nullptr;
        }
        if (m_diag) { m_diag->Release(); m_diag = nullptr; }
        if (m_site) { m_site->Release(); m_site = nullptr; }

        {
            std::lock_guard<std::mutex> lock(m_mutex);
            for (auto& t : m_tracked)
            {
                if (t.Element) t.Element->Release();
                if (t.Dispatcher) t.Dispatcher->Release();
            }
            m_tracked.clear();
        }

        if (m_view) { UnmapViewOfFile(m_view); m_view = nullptr; }
        if (m_map) { CloseHandle(m_map); m_map = nullptr; }
        if (m_updateEvent) { CloseHandle(m_updateEvent); m_updateEvent = nullptr; }
        if (m_stopEvent) { CloseHandle(m_stopEvent); m_stopEvent = nullptr; }
    }

    LONG m_refs;
    IUnknown* m_site = nullptr;
    IXamlDiagnostics* m_diag = nullptr;
    IVisualTreeService3* m_vts = nullptr;

    HANDLE m_map = nullptr;
    const SharedTapState* m_view = nullptr;
    HANDLE m_updateEvent = nullptr;
    HANDLE m_stopEvent = nullptr;
    HANDLE m_watchThread = nullptr;

    std::atomic<bool> m_active{ false };
    std::atomic<double> m_fillOpacity{ 1.0 };
    std::atomic<double> m_strokeOpacity{ 1.0 };
    std::atomic<DWORD> m_hostPid{ 0 };

    std::mutex m_mutex;
    std::vector<TrackedElement> m_tracked;
};

class TapClassFactory final : public IClassFactory
{
public:
    TapClassFactory() : m_refs(1) { g_dllRefs.fetch_add(1); }
    ~TapClassFactory() { g_dllRefs.fetch_sub(1); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory)
        {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&m_refs)); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG r = static_cast<ULONG>(InterlockedDecrement(&m_refs));
        if (r == 0) delete this;
        return r;
    }

    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppvObject) override
    {
        if (!ppvObject) return E_POINTER;
        *ppvObject = nullptr;
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* site = new TaskbarTapSite();
        HRESULT hr = site->QueryInterface(riid, ppvObject);
        site->Release();
        return hr;
    }

    HRESULT STDMETHODCALLTYPE LockServer(BOOL fLock) override
    {
        if (fLock) g_dllRefs.fetch_add(1);
        else g_dllRefs.fetch_sub(1);
        return S_OK;
    }

private:
    LONG m_refs;
};

extern "C" HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (!IsEqualCLSID(rclsid, CLSID_FancyTaskbarTap))
        return CLASS_E_CLASSNOTAVAILABLE;
    auto* factory = new TapClassFactory();
    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

extern "C" HRESULT STDAPICALLTYPE DllCanUnloadNow()
{
    return g_dllRefs.load() == 0 ? S_OK : S_FALSE;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
        DisableThreadLibraryCalls(hModule);
    return TRUE;
}
