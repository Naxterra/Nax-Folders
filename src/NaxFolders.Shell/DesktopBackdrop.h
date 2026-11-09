#pragma once
#include "IconSurface.h"

namespace nax
{
    // An independent DefView layer. Explorer's icon target never contains fence pixels.
    class DesktopBackdrop
    {
        HWND window_ = nullptr;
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
    public:
        int Error = 0;
        int Updates = 0;
        HWND Window() const { return window_; }
        bool Ready() const { return window_ && image_ && Error == 0; }
        void Reset()
        {
            if (window_) DestroyWindow(window_);
            window_ = nullptr; image_.reset(); stamp_ = 0; placed_ = false; Error = 0; Updates = 0;
        }
        template<typename Paint>
        bool Update(HWND list, HWND view, HINSTANCE instance, unsigned long long stamp, Paint paint)
        {
            RECT client = {}; GetClientRect(list, &client);
            int width = client.right, height = client.bottom;
            if (width <= 0 || height <= 0 || static_cast<long long>(width) * height > 64 * 1024 * 1024) return false;
            HWND parent = view;
            bool resized = !image_ || image_->Width != width || image_->Height != height;
            if (Ready() && !resized && stamp_ == stamp) return true;
            if (!window_)
            {
                std::wstring name = L"NaxFoldersDesktopBackdrop-" + std::to_wstring(reinterpret_cast<ULONG_PTR>(instance));
                WNDCLASSEXW cls = {sizeof(cls)}; cls.lpfnWndProc = WindowProc; cls.hInstance = instance; cls.lpszClassName = name.c_str();
                RegisterClassExW(&cls);
                window_ = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                    name.c_str(), L"", WS_CHILD, 0, 0, width, height, parent, nullptr, instance, nullptr);
                if (!window_) { Error = static_cast<int>(GetLastError()); return false; }
            }
            if (resized) image_ = std::make_unique<ArgbSurface>(width, height);
            if (!image_->Valid()) { Error = ERROR_NOT_ENOUGH_MEMORY; return false; }
            image_->Clear(); paint(*image_);
            HDC screen = GetDC(nullptr); SIZE size = {width, height}; POINT source = {};
            BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
            bool rendered = UpdateLayeredWindow(window_, screen, nullptr, &size, image_->Dc, &source, 0, &blend, ULW_ALPHA) != 0;
            Error = rendered ? 0 : static_cast<int>(GetLastError()); ReleaseDC(nullptr, screen);
            if (!rendered) return false;
            POINT position = {}; MapWindowPoints(list, parent, &position, 1);
            // Pixel updates do not need another show/reorder/position transaction on the desktop's children.
            if (!placed_ || resized || position.x != position_.x || position.y != position_.y)
            {
                if (!SetWindowPos(window_, list, position.x, position.y, width, height,
                    SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOREDRAW)) { Error = static_cast<int>(GetLastError()); return false; }
                position_ = position; placed_ = true;
            }
            stamp_ = stamp; Updates++; return true;
        }
    };
}
