#pragma once
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dcomp.h>
#include "IconSurface.h"

namespace nax
{
    // An independent backdrop window. When DefView is a child of Progman or WorkerW, this window sits as a sibling
    // directly below DefView and renders through DirectComposition with a premultiplied-alpha DXGI swap chain so DWM
    // composites native Explorer icons, labels, and selections cleanly over it even under a WS_EX_NOREDIRECTIONBITMAP
    // Progman host. When DefView has no parent, it falls back to a layered child of DefView using UpdateLayeredWindow.
    class DesktopBackdrop
    {
        HWND window_ = nullptr;
        HWND parent_ = nullptr;
        bool behindView_ = false;
        bool directComposition_ = false;
        std::unique_ptr<ArgbSurface> image_;
        unsigned long long stamp_ = 0;
        POINT position_ = {};
        bool placed_ = false;
        ID3D11Device* d3dDevice_ = nullptr;
        ID3D11DeviceContext* d3dContext_ = nullptr;
        IDXGIFactory2* dxgiFactory_ = nullptr;
        IDXGISwapChain1* swapChain_ = nullptr;
        IDCompositionDevice* dcompDevice_ = nullptr;
        IDCompositionTarget* dcompTarget_ = nullptr;
        IDCompositionVisual* dcompVisual_ = nullptr;
        int swapWidth_ = 0;
        int swapHeight_ = 0;
        ULONGLONG nextRetryTick_ = 0;

        template<typename T>
        static void ReleaseCom(T*& value)
        {
            if (value) { value->Release(); value = nullptr; }
        }
        bool DirectCompositionHealthy() const
        {
            if (!directComposition_) return true;
            if (!d3dDevice_ || !dcompDevice_ || !swapChain_) return false;
            if (d3dDevice_->GetDeviceRemovedReason() != S_OK) return false;
            BOOL valid = FALSE;
            if (FAILED(dcompDevice_->CheckDeviceState(&valid)) || !valid) return false;
            return true;
        }
        static LRESULT CALLBACK WindowProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam)
        {
            if (message == WM_NCHITTEST) return HTTRANSPARENT;
            if (message == WM_ERASEBKGND) return 1;
            if (message == WM_PAINT) { ValidateRect(window, nullptr); return 0; }
            return DefWindowProcW(window, message, wParam, lParam);
        }
        static HWND HostParent(HWND view)
        {
            if (!view || !(GetWindowLongPtrW(view, GWL_STYLE) & WS_CHILD)) return nullptr;
            HWND host = GetParent(view);
            if (!host || GetWindowThreadProcessId(host, nullptr) != GetCurrentThreadId()) return nullptr;
            return host;
        }
        void ResetDirectComposition()
        {
            if (dcompVisual_) dcompVisual_->SetContent(nullptr);
            if (dcompTarget_) dcompTarget_->SetRoot(nullptr);
            if (dcompDevice_) dcompDevice_->Commit();
            ReleaseCom(dcompVisual_);
            ReleaseCom(dcompTarget_);
            ReleaseCom(swapChain_);
            ReleaseCom(dcompDevice_);
            ReleaseCom(dxgiFactory_);
            ReleaseCom(d3dContext_);
            ReleaseCom(d3dDevice_);
            swapWidth_ = 0;
            swapHeight_ = 0;
        }
        HRESULT CreateSwapChain(int width, int height)
        {
            ReleaseCom(swapChain_);
            DXGI_SWAP_CHAIN_DESC1 desc = {};
            desc.Width = static_cast<UINT>(width);
            desc.Height = static_cast<UINT>(height);
            desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            desc.SampleDesc.Count = 1;
            desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
            desc.BufferCount = 2;
            desc.Scaling = DXGI_SCALING_STRETCH;
            desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
            desc.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
            HRESULT hr = dxgiFactory_->CreateSwapChainForComposition(d3dDevice_, &desc, nullptr, &swapChain_);
            if (FAILED(hr)) return hr;
            hr = dcompVisual_->SetContent(swapChain_);
            if (FAILED(hr)) { ReleaseCom(swapChain_); return hr; }
            swapWidth_ = width;
            swapHeight_ = height;
            return S_OK;
        }
        HRESULT InitDirectComposition(int width, int height)
        {
            ResetDirectComposition();
            D3D_FEATURE_LEVEL levels[] = {
                D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0,
                D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0, D3D_FEATURE_LEVEL_9_3
            };
            HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                levels, ARRAYSIZE(levels), D3D11_SDK_VERSION, &d3dDevice_, nullptr, &d3dContext_);
            if (FAILED(hr))
            {
                hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    levels, ARRAYSIZE(levels), D3D11_SDK_VERSION, &d3dDevice_, nullptr, &d3dContext_);
            }
            if (FAILED(hr)) { ResetDirectComposition(); return hr; }
            IDXGIDevice* dxgiDevice = nullptr;
            IDXGIAdapter* adapter = nullptr;
            hr = d3dDevice_->QueryInterface(IID_PPV_ARGS(&dxgiDevice));
            if (SUCCEEDED(hr)) hr = dxgiDevice->GetAdapter(&adapter);
            if (SUCCEEDED(hr)) hr = adapter->GetParent(IID_PPV_ARGS(&dxgiFactory_));
            if (SUCCEEDED(hr)) hr = DCompositionCreateDevice(dxgiDevice, IID_PPV_ARGS(&dcompDevice_));
            ReleaseCom(adapter);
            ReleaseCom(dxgiDevice);
            if (SUCCEEDED(hr)) hr = dcompDevice_->CreateTargetForHwnd(window_, TRUE, &dcompTarget_);
            if (SUCCEEDED(hr)) hr = dcompDevice_->CreateVisual(&dcompVisual_);
            if (SUCCEEDED(hr)) hr = dcompTarget_->SetRoot(dcompVisual_);
            if (SUCCEEDED(hr)) hr = CreateSwapChain(width, height);
            if (FAILED(hr)) ResetDirectComposition();
            return hr;
        }
        HRESULT UploadDirectComposition(int width, int height)
        {
            auto uploadOnce = [&]() -> HRESULT
            {
                if (!dcompDevice_ || !dcompVisual_ || !d3dDevice_ || !d3dContext_ || !dxgiFactory_)
                {
                    HRESULT initHr = InitDirectComposition(width, height);
                    if (FAILED(initHr)) return initHr;
                }
                else if (!swapChain_ || swapWidth_ != width || swapHeight_ != height)
                {
                    HRESULT resizeHr = swapChain_
                        ? swapChain_->ResizeBuffers(2, static_cast<UINT>(width), static_cast<UINT>(height), DXGI_FORMAT_B8G8R8A8_UNORM, 0)
                        : E_FAIL;
                    if (SUCCEEDED(resizeHr)) { swapWidth_ = width; swapHeight_ = height; }
                    else
                    {
                        HRESULT createHr = CreateSwapChain(width, height);
                        if (FAILED(createHr)) return createHr;
                    }
                }
                GdiFlush();
                ID3D11Texture2D* backBuffer = nullptr;
                HRESULT hr = swapChain_->GetBuffer(0, IID_PPV_ARGS(&backBuffer));
                if (FAILED(hr)) return hr;
                d3dContext_->UpdateSubresource(backBuffer, 0, nullptr, image_->Pixels, static_cast<UINT>(width) * sizeof(DWORD), 0);
                backBuffer->Release();
                hr = swapChain_->Present(0, 0);
                if (FAILED(hr)) return hr;
                return dcompDevice_->Commit();
            };
            bool hadDevice = dcompDevice_ != nullptr;
            HRESULT hr = uploadOnce();
            if (FAILED(hr) && hadDevice)
            {
                // Recover once from GPU driver resets (TDR) or lost swap chains.
                ResetDirectComposition();
                hr = uploadOnce();
            }
            if (FAILED(hr)) ResetDirectComposition();
            return hr;
        }
    public:
        DesktopBackdrop() = default;
        ~DesktopBackdrop() { Reset(); }
        DesktopBackdrop(const DesktopBackdrop&) = delete;
        DesktopBackdrop& operator=(const DesktopBackdrop&) = delete;
        int Error = 0;
        int Updates = 0;
        HWND Window() const { return window_; }
        HWND Parent() const { return parent_; }
        bool BehindView() const { return behindView_; }
        bool UsesDirectComposition() const { return directComposition_; }
        static bool CanSitBehindView(HWND view) { return HostParent(view) != nullptr; }
        bool Ready() const { return window_ && IsWindow(window_) && image_ && Error == 0; }
        void ResetDeviceRetryCooldown() { nextRetryTick_ = 0; }
        // Called during process termination (DLL_PROCESS_DETACH with lpReserved != nullptr) so static teardown
        // never runs COM Release, DirectComposition Commit, or DestroyWindow under the OS loader lock.
        void Abandon()
        {
            dcompVisual_ = nullptr;
            dcompTarget_ = nullptr;
            swapChain_ = nullptr;
            dcompDevice_ = nullptr;
            dxgiFactory_ = nullptr;
            d3dContext_ = nullptr;
            d3dDevice_ = nullptr;
            window_ = nullptr;
            parent_ = nullptr;
            behindView_ = false;
            directComposition_ = false;
            placed_ = false;
            swapWidth_ = 0;
            swapHeight_ = 0;
            nextRetryTick_ = 0;
            image_.release();
        }
        static void DestroyStaleWindows(HWND view, HWND keep = nullptr)
        {
            DWORD thread = GetCurrentThreadId();
            auto sweep = [thread, keep](HWND container)
            {
                if (!container) return;
                std::vector<HWND> stale;
                for (HWND child = GetWindow(container, GW_CHILD); child; child = GetWindow(child, GW_HWNDNEXT))
                {
                    if (child == keep || GetWindowThreadProcessId(child, nullptr) != thread) continue;
                    wchar_t cls[64] = {};
                    if (GetClassNameW(child, cls, ARRAYSIZE(cls)) > 0 && wcsncmp(cls, L"NaxFoldersDesktopBackdrop-", 26) == 0)
                        stale.push_back(child);
                }
                for (HWND child : stale) DestroyWindow(child);
            };
            sweep(view);
            sweep(HostParent(view));
        }
        void Reset()
        {
            ResetDirectComposition();
            if (window_ && IsWindow(window_)) DestroyWindow(window_);
            window_ = nullptr; parent_ = nullptr; behindView_ = false; directComposition_ = false;
            image_.reset(); stamp_ = 0; placed_ = false; nextRetryTick_ = 0; Error = 0; Updates = 0;
        }
        bool EnsureZOrder(HWND view)
        {
            if (!window_ || !IsWindow(window_) || !behindView_ || !view) return false;
            if (HostParent(view) != parent_) return false;
            if (directComposition_ && !DirectCompositionHealthy()) return false;
            if (GetWindow(view, GW_HWNDNEXT) == window_) return true;
            if (!SetWindowPos(window_, view, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOREDRAW))
            {
                Error = static_cast<int>(GetLastError());
                return false;
            }
            return true;
        }
        template<typename Paint>
        bool Update(HWND list, HWND view, HINSTANCE instance, unsigned long long stamp, Paint paint)
        {
            RECT client = {}; GetClientRect(list, &client);
            int width = client.right, height = client.bottom;
            if (width <= 0 || height <= 0 || static_cast<long long>(width) * height > 64 * 1024 * 1024) return false;
            HWND host = HostParent(view);
            bool behindView = host != nullptr;
            HWND parent = behindView ? host : view;
            HWND insertAfter = behindView ? view : list;
            if (window_ && (!IsWindow(window_) || parent_ != parent))
            {
                ResetDirectComposition();
                if (IsWindow(window_)) DestroyWindow(window_);
                window_ = nullptr; parent_ = nullptr; behindView_ = false; directComposition_ = false; placed_ = false; nextRetryTick_ = 0;
            }
            bool resized = !image_ || image_->Width != width || image_->Height != height;
            POINT position = {}; MapWindowPoints(list, parent, &position, 1);
            bool moved = !placed_ || position.x != position_.x || position.y != position_.y;
            bool deviceLost = directComposition_ && !DirectCompositionHealthy();
            if (Error != 0 && !resized && nextRetryTick_ && GetTickCount64() < nextRetryTick_)
            {
                return false;
            }
            if (Ready() && !resized && !moved && !deviceLost && stamp_ == stamp)
            {
                return behindView_ ? EnsureZOrder(view) : true;
            }
            auto createWindow = [&](bool useDirectComp) -> bool
            {
                std::wstring name = L"NaxFoldersDesktopBackdrop-" + std::to_wstring(reinterpret_cast<ULONG_PTR>(instance));
                WNDCLASSEXW cls = {sizeof(cls)}; cls.lpfnWndProc = WindowProc; cls.hInstance = instance; cls.lpszClassName = name.c_str();
                RegisterClassExW(&cls);
                DWORD exStyle = (useDirectComp ? WS_EX_NOREDIRECTIONBITMAP : WS_EX_LAYERED)
                    | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                DWORD style = behindView ? (WS_CHILD | WS_CLIPSIBLINGS) : WS_CHILD;
                window_ = CreateWindowExW(exStyle, name.c_str(), L"", style, 0, 0, width, height, parent, nullptr, instance, nullptr);
                if (!window_) { Error = static_cast<int>(GetLastError()); return false; }
                parent_ = parent;
                behindView_ = behindView;
                directComposition_ = useDirectComp;
                return true;
            };
            if (!window_ && !createWindow(behindView)) return false;
            if (resized) image_ = std::make_unique<ArgbSurface>(width, height);
            if (!image_->Valid()) { Error = ERROR_NOT_ENOUGH_MEMORY; return false; }
            if (resized || stamp_ != stamp || !placed_ || Error != 0 || deviceLost)
            {
                image_->Clear(); paint(*image_);
                auto uploadLayered = [&]() -> bool
                {
                    HDC screen = GetDC(nullptr); SIZE size = {width, height}; POINT source = {};
                    BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
                    bool rendered = UpdateLayeredWindow(window_, screen, nullptr, &size, image_->Dc, &source, 0, &blend, ULW_ALPHA) != 0;
                    Error = rendered ? 0 : static_cast<int>(GetLastError()); ReleaseDC(nullptr, screen);
                    return rendered;
                };
                if (directComposition_)
                {
                    if (deviceLost) ResetDirectComposition();
                    HRESULT hr = UploadDirectComposition(width, height);
                    if (FAILED(hr))
                    {
                        bool hostNoRedir = (GetWindowLongPtrW(parent_, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
                        if (!hostNoRedir)
                        {
                            // On non-WS_EX_NOREDIRECTIONBITMAP hosts (Windows 10 / 11 23H2), fall back to UpdateLayeredWindow.
                            if (window_ && IsWindow(window_)) DestroyWindow(window_);
                            window_ = nullptr; placed_ = false; moved = true;
                            if (!createWindow(false) || !uploadLayered())
                            {
                                nextRetryTick_ = GetTickCount64() + 5000;
                                return false;
                            }
                        }
                        else
                        {
                            Error = static_cast<int>(hr);
                            nextRetryTick_ = GetTickCount64() + 5000;
                            return false;
                        }
                    }
                    else
                    {
                        Error = 0;
                        nextRetryTick_ = 0;
                    }
                }
                else
                {
                    if (!uploadLayered()) return false;
                    nextRetryTick_ = 0;
                }
                stamp_ = stamp; Updates++;
            }
            // Pixel updates do not need another show/reorder/position transaction on the desktop's children.
            if (moved || resized)
            {
                if (!SetWindowPos(window_, insertAfter, position.x, position.y, width, height,
                    SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOREDRAW)) { Error = static_cast<int>(GetLastError()); return false; }
                position_ = position; placed_ = true;
            }
            else if (behindView_)
            {
                if (!EnsureZOrder(view)) return false;
            }
            return true;
        }
    };
}
