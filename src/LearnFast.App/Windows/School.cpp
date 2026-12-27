// 此 DLL 只在独立 STA 子进程中加载。用户在可见窗口登录，WebView2 自行管理站点数据，宿主只接收课件文件。
#include <windows.h>
#include <wrl.h>
#include <string>
#include <cstdio>
#include <WebView2.h>
using namespace Microsoft::WRL;

using Policy = int (*)(const wchar_t*, const wchar_t*, const wchar_t*);
struct WebText {
    LPWSTR value = nullptr;
    ~WebText() { CoTaskMemFree(value); }
};

// 单次授权、单个窗口、一个下载。所有回调均在该进程的 STA 消息循环中执行。
static HWND window;
static ComPtr<ICoreWebView2Environment> environment;
static ComPtr<ICoreWebView2Controller> controller;
static ComPtr<ICoreWebView2DownloadOperation> pending;
static Policy allow;
static std::wstring startUrl, folder;
static INT64 limit;
static int result = 1;
// 仅记录初始化阶段和 HRESULT，不能将教学站点地址或登录信息写入日志。
static int Error(const char* stage, HRESULT hr)
{
    fprintf(stderr, "[WebView2] %s 0x%08lX\n", stage, static_cast<unsigned long>(hr));
    return 1;
}
static void Finish(int code)
{
    result = code;
    PostMessageW(window, WM_CLOSE, 0, 0);
}

static HRESULT BeginDownload(ICoreWebView2*, ICoreWebView2DownloadStartingEventArgs* args)
{
    args->put_Cancel(TRUE);
    args->put_Handled(TRUE);
    ComPtr<ICoreWebView2DownloadOperation> op;
    WebText url, name;
    INT64 total = 0;
    if (pending || FAILED(args->get_DownloadOperation(&op)) || FAILED(op->get_Uri(&url.value)) ||
        FAILED(args->get_ResultFilePath(&name.value)) || FAILED(op->get_TotalBytesToReceive(&total)) ||
        total > limit || !allow(L"GET", url.value, name.value)) return S_OK;
    // 只使用托管策略认可的扩展名，不将远端文件名拼进本地路径。
    const auto ext = wcsrchr(name.value, L'.');
    if (!ext || FAILED(args->put_ResultFilePath((folder + L"\\material" + ext).c_str()))) return S_OK;
    EventRegistrationToken token{};
    if (FAILED(op->add_BytesReceivedChanged(Callback<ICoreWebView2BytesReceivedChangedEventHandler>(
        [](ICoreWebView2DownloadOperation* file, IUnknown*) -> HRESULT {
            INT64 bytes = 0;
            if (FAILED(file->get_BytesReceived(&bytes)) || bytes > limit) file->Cancel();
            return S_OK;
        }).Get(), &token))) return S_OK;
    if (FAILED(op->add_StateChanged(Callback<ICoreWebView2StateChangedEventHandler>(
        [](ICoreWebView2DownloadOperation* file, IUnknown*) -> HRESULT {
            COREWEBVIEW2_DOWNLOAD_STATE state{};
            if (FAILED(file->get_State(&state)) || state == COREWEBVIEW2_DOWNLOAD_STATE_INTERRUPTED) Finish(1);
            else if (state == COREWEBVIEW2_DOWNLOAD_STATE_COMPLETED) Finish(0);
            return S_OK;
        }).Get(), &token))) return S_OK;
    pending = op;
    return args->put_Cancel(FALSE);
}

static HRESULT Filter(ICoreWebView2*, ICoreWebView2WebResourceRequestedEventArgs* args)
{
    ComPtr<ICoreWebView2WebResourceRequest> req;
    WebText url, method;
    if (SUCCEEDED(args->get_Request(&req)) && SUCCEEDED(req->get_Uri(&url.value)) &&
        SUCCEEDED(req->get_Method(&method.value)) && allow(method.value, url.value, nullptr)) return S_OK;
    ComPtr<ICoreWebView2WebResourceResponse> denied;
    if (FAILED(environment->CreateWebResourceResponse(nullptr, 403, L"Forbidden", L"", &denied)) ||
        FAILED(args->put_Response(denied.Get()))) Finish(1);
    return S_OK;
}

static HRESULT Install(ICoreWebView2Controller* host)
{
    controller = host;
    ComPtr<ICoreWebView2> view;
    ComPtr<ICoreWebView2_4> downloads;
    ComPtr<ICoreWebView2_22> resources;
    ComPtr<ICoreWebView2Settings> settings;
    EventRegistrationToken token{};
    RECT rect{};
    GetClientRect(window, &rect);
#define CHECK(call) do { HRESULT hr = (call); if (FAILED(hr)) return hr; } while(false)
    CHECK(host->put_Bounds(rect));
    CHECK(host->get_CoreWebView2(&view));
    CHECK(view.As(&downloads));
    CHECK(view.As(&resources));
    CHECK(view->get_Settings(&settings));
    CHECK(settings->put_AreDevToolsEnabled(FALSE));
    CHECK(settings->put_AreDefaultContextMenusEnabled(FALSE));
    CHECK(settings->put_IsWebMessageEnabled(FALSE));
    CHECK(settings->put_AreHostObjectsAllowed(FALSE));
    CHECK(view->add_NewWindowRequested(Callback<ICoreWebView2NewWindowRequestedEventHandler>(
        [](ICoreWebView2*, ICoreWebView2NewWindowRequestedEventArgs* e) -> HRESULT { return e->put_Handled(TRUE); }).Get(), &token));
    CHECK(view->add_PermissionRequested(Callback<ICoreWebView2PermissionRequestedEventHandler>(
        [](ICoreWebView2*, ICoreWebView2PermissionRequestedEventArgs* e) -> HRESULT { return e->put_State(COREWEBVIEW2_PERMISSION_STATE_DENY); }).Get(), &token));
    CHECK(view->add_NavigationStarting(Callback<ICoreWebView2NavigationStartingEventHandler>(
        [](ICoreWebView2*, ICoreWebView2NavigationStartingEventArgs* e) -> HRESULT {
            WebText url;
            return e->put_Cancel(FAILED(e->get_Uri(&url.value)) || !allow(L"GET", url.value, nullptr));
        }).Get(), &token));
    CHECK(resources->AddWebResourceRequestedFilterWithRequestSourceKinds(L"*", COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL,
        COREWEBVIEW2_WEB_RESOURCE_REQUEST_SOURCE_KINDS_ALL));
    CHECK(view->add_WebResourceRequested(Callback<ICoreWebView2WebResourceRequestedEventHandler>(Filter).Get(), &token));
    CHECK(downloads->add_DownloadStarting(Callback<ICoreWebView2DownloadStartingEventHandler>(BeginDownload).Get(), &token));
    if (startUrl.empty()) { Finish(0); return S_OK; }
    return view->Navigate(startUrl.c_str());
}

static LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM w, LPARAM l)
{
    if (msg == WM_SIZE && controller)
    {
        RECT rect{};
        GetClientRect(hwnd, &rect);
        controller->put_Bounds(rect);
    }
    if (msg == WM_TIMER) { Finish(1); return 0; }
    if (msg == WM_DESTROY) { PostQuitMessage(0); return 0; }
    return DefWindowProcW(hwnd, msg, w, l);
}

extern "C" __declspec(dllexport) int OpenSchool(const wchar_t* url, const wchar_t* profile,
    const wchar_t* directory, const wchar_t* title, Policy policy, int timeout, INT64 bytes)
{
    const auto apartment = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    if (FAILED(apartment)) return Error("STA", apartment);
    allow = policy; startUrl = url; folder = directory; limit = bytes;
    WNDCLASSW wc{};
    wc.lpfnWndProc = WindowProc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"LearnFastSchool";
    RegisterClassW(&wc);
    window = CreateWindowW(wc.lpszClassName, title, WS_OVERLAPPEDWINDOW | WS_VISIBLE,
        CW_USEDEFAULT, CW_USEDEFAULT, 1024, 720, nullptr, nullptr, wc.hInstance, nullptr);
    if (!window || !SetTimer(window, 1, timeout, nullptr)) return 1;
    auto started = CreateCoreWebView2EnvironmentWithOptions(nullptr, profile, nullptr,
        Callback<ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler>(
            [](HRESULT hr, ICoreWebView2Environment* env) -> HRESULT {
                if (FAILED(hr) || !env) { Finish(Error("environment", hr)); return S_OK; }
                environment = env;
                auto begun = env->CreateCoreWebView2Controller(window,
                    Callback<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler>(
                        [](HRESULT status, ICoreWebView2Controller* host) -> HRESULT {
                            if (FAILED(status) || !host) Finish(Error("controller", status));
                            else if (auto installed = Install(host); FAILED(installed)) Finish(Error("filters", installed));
                            return S_OK;
                        }).Get());
                if (FAILED(begun)) Finish(Error("create controller", begun));
                return S_OK;
            }).Get());
    if (FAILED(started)) return Error("create environment", started);
    MSG msg{};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    if (pending && result != 0) pending->Cancel();
    if (controller) controller->Close();
    pending.Reset(); controller.Reset(); environment.Reset();
    CoUninitialize();
    return result;
}
