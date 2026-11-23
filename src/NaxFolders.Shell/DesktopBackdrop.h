#pragma once
#include "IconSurface.h"

namespace nax
{
    // An independent layered backdrop window. When DefView is a child of Progman or WorkerW, this window sits as a
    // sibling directly below DefView so DWM composites native Explorer icons, labels, and selections cleanly over it
    // without copying or altering icon pixels. When DefView has no parent, it falls back to a child of DefView.
    class DesktopBackdrop
    {
        HWND window_ = nullptr;
        HWND parent_ = nullptr;
        bool behindView_ = false;
        std::unique_ptr<ArgbSurface> image_;
        unsigned long long stamp_ = 0;
        POINT position_ = {};
        bool placed_ = false;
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
    public:
        int Error = 0;
        int Updates = 0;
        HWND Window() const { return window_; }
        HWND Parent() const { return parent_; }
        bool BehindView() const { return behindView_; }
        static bool CanSitBehindView(HWND view) { return HostParent(view) != nullptr; }
        bool Ready() const { return window_ && IsWindow(window_) && image_ && Error == 0; }
        void Reset()
        {
            if (window_ && IsWindow(window_)) DestroyWindow(window_);
            window_ = nullptr; parent_ = nullptr; behindView_ = false;
            image_.reset(); stamp_ = 0; placed_ = false; Error = 0; Updates = 0;
        }
        bool EnsureZOrder(HWND view)
        {
            if (!window_ || !IsWindow(window_) || !behindView_ || !view) return false;
            if (HostParent(view) != parent_) return false;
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
                if (IsWindow(window_)) DestroyWindow(window_);
                window_ = nullptr; parent_ = nullptr; behindView_ = false; placed_ = false;
            }
            bool resized = !image_ || image_->Width != width || image_->Height != height;
            POINT position = {}; MapWindowPoints(list, parent, &position, 1);
            bool moved = !placed_ || position.x != position_.x || position.y != position_.y;
            if (Ready() && !resized && !moved && stamp_ == stamp)
            {
                return behindView_ ? EnsureZOrder(view) : true;
            }
            if (!window_)
            {
                std::wstring name = L"NaxFoldersDesktopBackdrop-" + std::to_wstring(reinterpret_cast<ULONG_PTR>(instance));
                WNDCLASSEXW cls = {sizeof(cls)}; cls.lpfnWndProc = WindowProc; cls.hInstance = instance; cls.lpszClassName = name.c_str();
                RegisterClassExW(&cls);
                window_ = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                    name.c_str(), L"", WS_CHILD, 0, 0, width, height, parent, nullptr, instance, nullptr);
                if (!window_) { Error = static_cast<int>(GetLastError()); return false; }
                parent_ = parent;
                behindView_ = behindView;
            }
            if (resized) image_ = std::make_unique<ArgbSurface>(width, height);
            if (!image_->Valid()) { Error = ERROR_NOT_ENOUGH_MEMORY; return false; }
            if (resized || stamp_ != stamp || !placed_ || Error != 0)
            {
                image_->Clear(); paint(*image_);
                HDC screen = GetDC(nullptr); SIZE size = {width, height}; POINT source = {};
                BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
                bool rendered = UpdateLayeredWindow(window_, screen, nullptr, &size, image_->Dc, &source, 0, &blend, ULW_ALPHA) != 0;
                Error = rendered ? 0 : static_cast<int>(GetLastError()); ReleaseDC(nullptr, screen);
                if (!rendered) return false;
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
