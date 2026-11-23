#pragma once
#include <algorithm>
#include <memory>
#include <unordered_map>
#include <unordered_set>
#include <vector>
#include <string>
#include <cstring>
#include <functional>
#include <cstdint>

namespace nax
{
    class PresentationSurface
    {
        HBITMAP bitmap_ = nullptr;
        HGDIOBJ old_ = nullptr;
        bool checked_ = false;
    public:
        HDC Dc = nullptr;
        int Width, Height;
        bool Usable = false;
        PresentationSurface(HDC reference, int width, int height) : Width(width), Height(height)
        {
            Dc = CreateCompatibleDC(reference); bitmap_ = CreateCompatibleBitmap(reference, width, height);
            if (Dc && bitmap_) old_ = SelectObject(Dc, bitmap_);
        }
        ~PresentationSurface() { if (old_) SelectObject(Dc, old_); if (bitmap_) DeleteObject(bitmap_); if (Dc) DeleteDC(Dc); }
        PresentationSurface(const PresentationSurface&) = delete;
        PresentationSurface& operator=(const PresentationSurface&) = delete;
        bool Valid() const { return Dc && bitmap_ && old_; }
        void Update(HDC reference, HDC source, const DWORD* pixels)
        {
            Usable = false;
            if (!Valid() || !BitBlt(Dc, 0, 0, Width, Height, source, 0, 0, SRCCOPY)) return;
            if (!checked_)
            {
                GdiFlush();
                int row = -1;
                for (int y = 0; y < Height && row < 0; y += (std::max)(1, Height / 32))
                    for (int x = 0; x < Width; x++)
                    { DWORD alpha = pixels[static_cast<size_t>(y) * Width + x] >> 24; if (alpha > 0 && alpha < 255) { row = y; break; } }
                if (row < 0) return;
                std::vector<DWORD> line(Width);
                BITMAPINFO info = {}; info.bmiHeader = {sizeof(BITMAPINFOHEADER), Width, -Height, 1, 32, BI_RGB, 0, 0, 0, 0, 0};
                SelectObject(Dc, old_);
                int read = GetDIBits(reference, bitmap_, Height - 1 - row, 1, line.data(), &info, DIB_RGB_COLORS);
                SelectObject(Dc, bitmap_);
                if (read != 1 || !std::equal(line.begin(), line.end(), pixels + static_cast<size_t>(row) * Width)) return;
                checked_ = true;
            }
            Usable = true;
        }
    };
    // Owns only pixels painted by Explorer, with no fence background baked into them. Stable item identities keep
    // these pixels with the right icon when indexes or positions change. Explorer remains responsible for drawing
    // thumbnails, labels, selection, focus and overlays; this buffer preserves items that it elects not to redraw.
    class ArgbSurface
    {
        HBITMAP bitmap_ = nullptr;
        HGDIOBJ old_ = nullptr;
    public:
        HDC Dc = nullptr;
        DWORD* Pixels = nullptr;
        int Width = 0, Height = 0;
        unsigned long long Fingerprint = 0;
        bool Dirty = false;
        ArgbSurface(int width, int height) : Width(width), Height(height)
        {
            BITMAPINFO info = {};
            info.bmiHeader = { sizeof(BITMAPINFOHEADER), width, -height, 1, 32, BI_RGB, 0, 0, 0, 0, 0 };
            Dc = CreateCompatibleDC(nullptr);
            bitmap_ = CreateDIBSection(Dc, &info, DIB_RGB_COLORS, reinterpret_cast<void**>(&Pixels), nullptr, 0);
            if (Dc && bitmap_) old_ = SelectObject(Dc, bitmap_);
        }
        ~ArgbSurface() { if (old_) SelectObject(Dc, old_); if (bitmap_) DeleteObject(bitmap_); if (Dc) DeleteDC(Dc); }
        ArgbSurface(const ArgbSurface&) = delete;
        ArgbSurface& operator=(const ArgbSurface&) = delete;
        bool Valid() const { return Dc && Pixels && old_; }
        void Clear() { GdiFlush(); ZeroMemory(Pixels, static_cast<size_t>(Width) * Height * sizeof(DWORD)); }
    };

    class IconSurface
    {
        struct Slot { std::string Id; int Index; RECT Rect; bool Hidden; };
        std::unordered_map<std::string, std::unique_ptr<ArgbSurface>> icons_;
        std::vector<Slot> slots_;
        // Item index to its slot, and in which paint each slot was last drawn. Slots with the same rectangle form one
        // group, because they have the same neighbours. Each group lists the slots that overlap it, its own included.
        std::vector<int> byIndex_;
        std::vector<int> groupOf_;
        std::vector<std::vector<int>> groupNeighbours_;
        // A group with more neighbours than this lies in a stack of icons (overflow icons and parked icons share one
        // cell). It keeps no list. Instead the area drawn in this paint by stacked slots and by the slots touching them
        // is collected in one region, so the first icon of a stack clears the cell and later ones keep what it drew.
        static constexpr size_t MaxOverlaps = 32;
        std::vector<BYTE> groupCrowded_;
        std::vector<BYTE> groupTouchesStack_;
        HRGN stackDrawn_ = nullptr;
        unsigned stackPaint_ = 0;
        std::vector<unsigned> drawnIn_;
        unsigned paint_ = 0;
        std::vector<BYTE> visited_;
        std::unique_ptr<ArgbSurface> frame_;
        std::unique_ptr<PresentationSurface> presentation_;
        std::vector<RECT> presentationAreas_;
        std::vector<RECT> uncoveredRects_;

        void CopyIcon(const Slot& slot, HDC dc)
        {
            auto found = icons_.find(slot.Id);
            if (found == icons_.end()) return;
            RECT clip = {}, copy = {};
            if (GetClipBox(dc, &clip) == NULLREGION || !IntersectRect(&copy, &clip, &slot.Rect)) return;
            int saved = SaveDC(found->second->Dc);
            HRGN region = CreateRectRgn(0, 0, 0, 0);
            if (GetClipRgn(dc, region) == 1)
            {
                OffsetRgn(region, -slot.Rect.left, -slot.Rect.top);
                SelectClipRgn(found->second->Dc, region);
            }
            BitBlt(found->second->Dc, copy.left - slot.Rect.left, copy.top - slot.Rect.top,
                copy.right - copy.left, copy.bottom - copy.top, dc, copy.left, copy.top, SRCCOPY);
            found->second->Dirty = true;
            RestoreDC(found->second->Dc, saved);
            DeleteObject(region);
        }
        const Slot* Find(int index, size_t* position = nullptr) const
        {
            if (index < 0 || static_cast<size_t>(index) >= byIndex_.size() || byIndex_[index] < 0) return nullptr;
            // A layout reading that stopped half-way leaves the map older than the slots; such a lookup finds nothing.
            size_t at = static_cast<size_t>(byIndex_[index]);
            if (at >= slots_.size() || at >= groupOf_.size() || at >= drawnIn_.size() || slots_[at].Index != index) return nullptr;
            if (groupOf_[at] < 0 || static_cast<size_t>(groupOf_[at]) >= groupNeighbours_.size()) return nullptr;
            if (position) *position = at;
            return &slots_[at];
        }

        void IndexSlots()
        {
            byIndex_.clear();
            groupOf_.assign(slots_.size(), -1);
            groupNeighbours_.clear();
            groupCrowded_.clear();
            groupTouchesStack_.clear();
            drawnIn_.assign(slots_.size(), 0);
            for (size_t i = 0; i < slots_.size(); i++)
            {
                if (slots_[i].Index < 0) continue;
                if (byIndex_.size() <= static_cast<size_t>(slots_[i].Index)) byIndex_.resize(static_cast<size_t>(slots_[i].Index) + 1, -1);
                byIndex_[slots_[i].Index] = static_cast<int>(i);
            }
            // Sorted by rectangle, slots with the same rectangle lie next to each other and become one group. Icons in a
            // stack share few distinct rectangles, so the comparisons below grow with the groups and not with the icons.
            std::vector<int> order(slots_.size());
            for (size_t i = 0; i < order.size(); i++) order[i] = static_cast<int>(i);
            std::sort(order.begin(), order.end(), [this](int a, int b)
            {
                const RECT& x = slots_[a].Rect; const RECT& y = slots_[b].Rect;
                if (x.left != y.left) return x.left < y.left;
                if (x.top != y.top) return x.top < y.top;
                if (x.right != y.right) return x.right < y.right;
                return x.bottom < y.bottom;
            });
            std::vector<size_t> starts, sizes;
            for (size_t i = 0; i < order.size(); i++)
            {
                if (i == 0 || !EqualRect(&slots_[order[i]].Rect, &slots_[order[i - 1]].Rect)) { starts.push_back(i); sizes.push_back(0); }
                groupOf_[order[i]] = static_cast<int>(starts.size() - 1);
                sizes.back()++;
            }
            size_t groups = starts.size();
            // Groups are ordered by left edge, so each group only needs to be compared with those starting before its right edge.
            auto sweep = [&](auto visit)
            {
                for (size_t a = 0; a < groups; a++)
                {
                    const RECT& first = slots_[order[starts[a]]].Rect;
                    for (size_t b = a + 1; b < groups; b++)
                    {
                        const RECT& second = slots_[order[starts[b]]].Rect;
                        if (second.left >= first.right) break;
                        if (second.top >= first.bottom || first.top >= second.bottom) continue;
                        visit(a, b);
                    }
                }
            };
            std::vector<size_t> counts(groups);
            for (size_t g = 0; g < groups; g++) counts[g] = sizes[g] - 1;
            sweep([&](size_t a, size_t b) { counts[a] += sizes[b]; counts[b] += sizes[a]; });
            groupNeighbours_.resize(groups);
            groupCrowded_.assign(groups, 0);
            groupTouchesStack_.assign(groups, 0);
            for (size_t g = 0; g < groups; g++)
            {
                if (counts[g] > MaxOverlaps) { groupCrowded_[g] = 1; continue; }
                for (size_t k = 0; k < sizes[g]; k++) groupNeighbours_[g].push_back(order[starts[g] + k]);
            }
            // Only groups that are not crowded keep lists, and those hold at most MaxOverlaps neighbours besides the slot itself.
            auto link = [&](size_t to, size_t from)
            {
                if (groupCrowded_[from]) groupTouchesStack_[to] = 1;
                if (groupCrowded_[to]) return;
                for (size_t k = 0; k < sizes[from]; k++) groupNeighbours_[to].push_back(order[starts[from] + k]);
            };
            sweep([&](size_t a, size_t b) { link(a, b); link(b, a); });
        }

        void AddToStackArea(const RECT& rect)
        {
            if (!stackDrawn_ && !(stackDrawn_ = CreateRectRgn(0, 0, 0, 0))) return;
            if (stackPaint_ != paint_) { SetRectRgn(stackDrawn_, 0, 0, 0, 0); stackPaint_ = paint_; }
            HRGN drawn = CreateRectRgnIndirect(&rect);
            if (drawn) { CombineRgn(stackDrawn_, stackDrawn_, drawn, RGN_OR); DeleteObject(drawn); }
        }
    public:
        IconSurface() = default;
        ~IconSurface() { if (stackDrawn_) DeleteObject(stackDrawn_); }
        IconSurface(const IconSurface&) = delete;
        IconSurface& operator=(const IconSurface&) = delete;
        int LastFailure = 0;
        bool LastPresentCached = false;
        unsigned long long Revision = 0;
        void Reset() { icons_.clear(); slots_.clear(); IndexSlots(); visited_ = {}; frame_.reset(); presentation_.reset(); presentationAreas_.clear(); uncoveredRects_.clear(); Revision++; }
        std::vector<RECT> TakeUncoveredRects() { auto rects = std::move(uncoveredRects_); uncoveredRects_.clear(); return rects; }
        bool Present(HDC dc)
        {
            LastPresentCached = false;
            if (!frame_ || !frame_->Valid()) return false;
            RECT clip = {}, client = {0, 0, frame_->Width, frame_->Height}, copy = {};
            int region = GetClipBox(dc, &clip);
            if (region == NULLREGION) return true;
            if (region == ERROR || !IntersectRect(&copy, &clip, &client)) return false;
            // The composed plane is transparent outside fence/icon bounds. Clear that space cheaply, then transfer
            // only the occupied rectangles instead of uploading the whole monitor bitmap once for every queued icon.
            if (!PatBlt(dc, copy.left, copy.top, copy.right - copy.left, copy.bottom - copy.top, BLACKNESS)) return false;
            HDC source = presentation_ && presentation_->Usable ? presentation_->Dc : frame_->Dc;
            for (const RECT& area : presentationAreas_)
            {
                RECT part = {};
                if (IntersectRect(&part, &copy, &area) && !BitBlt(dc, part.left, part.top, part.right - part.left, part.bottom - part.top,
                    source, part.left, part.top, SRCCOPY)) return false;
            }
            LastPresentCached = source != frame_->Dc;
            return true;
        }

        template<typename Hidden, typename Identity>
        bool Begin(HWND list, HDC dc, Hidden isHidden, Identity identity, bool reuseLayout = false, bool trustLayout = false, bool restore = true)
        {
            LastFailure = 1;
            RECT dcClip = {};
            int clipKind = GetClipBox(dc, &dcClip);
            if (clipKind == NULLREGION) return false;
            RECT client = {};
            GetClientRect(list, &client);
            int width = client.right, height = client.bottom;
            if (width <= 0 || height <= 0 || static_cast<long long>(width) * height > 64 * 1024 * 1024) return false;
            if (!frame_ || frame_->Width != width || frame_->Height != height)
            {
                frame_ = std::make_unique<ArgbSurface>(width, height);
                if (!frame_->Valid()) { Reset(); return false; }
            }
            int count = static_cast<int>(SendMessageW(list, LVM_GETITEMCOUNT, 0, 0));
            LastFailure = 2;
            if (count < 0 || count > 4096) { Reset(); return false; }
            bool reuse = reuseLayout && slots_.size() == static_cast<size_t>(count);
            if (reuse && !trustLayout)
            {
                for (const Slot& slot : slots_)
                {
                    RECT rect = { LVIR_BOUNDS, 0, 0, 0 };
                    if (!SendMessageW(list, LVM_GETITEMRECT, slot.Index, reinterpret_cast<LPARAM>(&rect)) || !EqualRect(&rect, &slot.Rect)) { reuse = false; break; }
                }
            }
            if (reuse) for (Slot& slot : slots_)
            {
                bool hidden = isHidden(slot.Index);
                if (hidden != slot.Hidden) Revision++;
                slot.Hidden = hidden;
            }
            else
            {
                Revision++;
                std::unordered_map<std::string, RECT> previousRects;
                previousRects.reserve(slots_.size());
                for (const Slot& prior : slots_) previousRects[prior.Id] = prior.Rect;
                slots_.clear();
                std::unordered_set<std::string> alive;
                long long pixels = 0;
                for (int index = 0; index < count; index++)
                {
                    std::string id = identity(index);
                    RECT rect = { LVIR_BOUNDS, 0, 0, 0 };
                    LastFailure = 3;
                    if (id.empty() || alive.contains(id)) { Reset(); return false; }
                    LastFailure = 4;
                    if (!SendMessageW(list, LVM_GETITEMRECT, index, reinterpret_cast<LPARAM>(&rect))) { Reset(); return false; }
                    int w = rect.right - rect.left, h = rect.bottom - rect.top;
                    if (w <= 0 || h <= 0 || w > 1024 || h > 1024) continue;
                    pixels += static_cast<long long>(w) * h;
                    if (pixels > 64 * 1024 * 1024) { Reset(); return false; }
                    Slot slot = { id, index, rect, isHidden(index) };
                    alive.insert(id);
                    auto& icon = icons_[id];
                    if (!icon || icon->Width != w || icon->Height != h)
                    {
                        auto previous = std::move(icon);
                        icon = std::make_unique<ArgbSurface>(w, h);
                        if (!icon->Valid()) { Reset(); return false; }
                        icon->Clear();
                        if (previous && previous->Valid())
                        {
                            // Preserve existing glyph pixels when an icon's bounding rect changes size during a partial
                            // paint clipped to a neighbour, so PreserveIcons never drops it and dims it under the backdrop.
                            int offsetX = 0, offsetY = 0;
                            if (auto prior = previousRects.find(id); prior != previousRects.end())
                            {
                                offsetX = prior->second.left - rect.left;
                                offsetY = prior->second.top - rect.top;
                            }
                            int srcX = (std::max)(0, -offsetX), srcY = (std::max)(0, -offsetY);
                            int dstX = (std::max)(0, offsetX), dstY = (std::max)(0, offsetY);
                            int copyW = (std::min)(previous->Width - srcX, w - dstX);
                            int copyH = (std::min)(previous->Height - srcY, h - dstY);
                            if (copyW > 0 && copyH > 0)
                            {
                                GdiFlush();
                                for (int row = 0; row < copyH; row++)
                                {
                                    memcpy(
                                        icon->Pixels + static_cast<size_t>(dstY + row) * w + dstX,
                                        previous->Pixels + static_cast<size_t>(srcY + row) * previous->Width + srcX,
                                        static_cast<size_t>(copyW) * sizeof(DWORD));
                                }
                                icon->Dirty = true;
                            }
                        }
                        CopyIcon(slot, dc);
                        RECT covered = {};
                        bool fullyCovered = clipKind == SIMPLEREGION && IntersectRect(&covered, &dcClip, &rect) && EqualRect(&covered, &rect);
                        if (!slot.Hidden && !fullyCovered) uncoveredRects_.push_back(rect);
                    }
                    slots_.push_back(slot);
                }
                for (auto i = icons_.begin(); i != icons_.end();)
                    if (!alive.contains(i->first)) i = icons_.erase(i); else ++i;
                IndexSlots();
            }
            // Items drawn in this paint are told apart from those of earlier paints.
            paint_++;

            // Restore a pure icon plane before Explorer paints this frame. Changed items can now be repainted without
            // retaining a previous fence background; unchanged items retain their actual Explorer-rendered pixels.
            if (restore)
            {
                // The identity callbacks above can pump messages; a reset meanwhile must not leave a freed frame in use.
                if (!frame_ || !frame_->Valid()) { LastFailure = 5; Reset(); return false; }
                frame_->Clear();
                BlendIcons(frame_->Dc);
                BitBlt(dc, 0, 0, width, height, frame_->Dc, 0, 0, SRCCOPY);
            }
            LastFailure = 0;
            return true;
        }

        void BeforeItem(int index, HDC dc)
        {
            size_t position = 0;
            const Slot* slot = Find(index, &position);
            if (!slot) return;
            drawnIn_[position] = paint_;
            size_t group = static_cast<size_t>(groupOf_[position]);
            bool crowded = group < groupCrowded_.size() && groupCrowded_[group];
            bool touchesStack = group < groupTouchesStack_.size() && groupTouchesStack_[group];
            // Item drawing starts transparent, so antialiased edges and shadows cannot accumulate alpha. Parts of the
            // rectangle that a neighbour already drew in this paint (an overlapping icon, a focused icon's long label)
            // belong to that neighbour and are kept.
            HRGN area = CreateRectRgnIndirect(&slot->Rect);
            if (!area) return;
            if (crowded)
            {
                if (stackDrawn_ && stackPaint_ == paint_) CombineRgn(area, area, stackDrawn_, RGN_DIFF);
            }
            else for (int other : groupNeighbours_[group])
            {
                if (static_cast<size_t>(other) == position || static_cast<size_t>(other) >= slots_.size()
                    || static_cast<size_t>(other) >= drawnIn_.size() || drawnIn_[other] != paint_) continue;
                HRGN drawn = CreateRectRgnIndirect(&slots_[other].Rect);
                if (drawn) { CombineRgn(area, area, drawn, RGN_DIFF); DeleteObject(drawn); }
            }
            FillRgn(dc, area, static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH)));
            DeleteObject(area);
            if (crowded || touchesStack) AddToStackArea(slot->Rect);
        }

        // For tests: whether an item lies in a stack, and how many neighbours its slot keeps in a list.
        bool InStack(int index) const
        {
            size_t position = 0;
            return Find(index, &position) && groupCrowded_[static_cast<size_t>(groupOf_[position])];
        }
        size_t ListedNeighbours(int index) const
        {
            size_t position = 0;
            if (!Find(index, &position)) return 0;
            const auto& list = groupNeighbours_[static_cast<size_t>(groupOf_[position])];
            return list.empty() ? 0 : list.size() - 1;
        }

        void Capture(HDC dc)
        {
            for (const Slot& slot : slots_) if (!slot.Hidden) CopyIcon(slot, dc);
            FinishCapture();
        }

        void CaptureItem(int index, HDC dc)
        {
            if (const Slot* slot = Find(index); slot && !slot->Hidden) CopyIcon(*slot, dc);
        }

        void FinishCapture()
        {
            GdiFlush();
            bool changed = false;
            for (auto& entry : icons_)
            {
                auto& icon = entry.second;
                if (!icon->Dirty) continue;
                icon->Dirty = false;
                unsigned long long hash = 14695981039346656037ULL;
                for (size_t i = 0, count = static_cast<size_t>(icon->Width) * icon->Height; i < count; i++)
                {
                    if (!(icon->Pixels[i] >> 24)) icon->Pixels[i] = 0;
                    hash = (hash ^ icon->Pixels[i]) * 1099511628211ULL;
                }
                if (hash != icon->Fingerprint) { icon->Fingerprint = hash; changed = true; }
            }
            if (changed) Revision++;
        }

        void PreserveIcons(ArgbSurface& backdrop, BYTE opacity = 255)
        {
            // The layered child is composited over DefView's retained icon bitmap. Keep its glyphs unchanged:
            // overlay RGB = background RGB * (1 - icon alpha) + icon RGB * background alpha; alpha stays unchanged.
            // Compositing this overlay yields icon OVER background OVER wallpaper, including translucent edges.
            GdiFlush();
            RECT client = {0, 0, backdrop.Width, backdrop.Height};
            // Overlapping icons are blended once per pixel. The marks cover only the icons' bounding box and reuse one
            // buffer, instead of allocating a desktop-sized one on every backdrop update.
            RECT bounds = {};
            for (const Slot& slot : slots_)
            {
                RECT clip = {};
                if (!slot.Hidden && IntersectRect(&clip, &client, &slot.Rect)) UnionRect(&bounds, &bounds, &clip);
            }
            if (IsRectEmpty(&bounds)) return;
            int boundsWidth = bounds.right - bounds.left;
            visited_.assign(static_cast<size_t>(boundsWidth) * (bounds.bottom - bounds.top), 0);
            for (const Slot& slot : slots_)
            {
                if (slot.Hidden) continue;
                RECT clip = {}; if (!IntersectRect(&clip, &client, &slot.Rect)) continue;
                auto found = icons_.find(slot.Id);
                if (found == icons_.end() || !found->second || !found->second->Valid()) continue;
                const auto& icon = found->second;
                for (int y = clip.top; y < clip.bottom; y++) for (int x = clip.left; x < clip.right; x++)
                {
                    size_t offset = static_cast<size_t>(y) * backdrop.Width + x;
                    size_t mark = static_cast<size_t>(y - bounds.top) * boundsWidth + (x - bounds.left);
                    DWORD& background = backdrop.Pixels[offset];
                    DWORD alpha = background >> 24;
                    if (!alpha || visited_[mark]) continue;
                    const auto iconX = static_cast<std::int64_t>(x) - slot.Rect.left;
                    const auto iconY = static_cast<std::int64_t>(y) - slot.Rect.top;
                    if (iconX < 0 || iconX >= icon->Width || iconY < 0 || iconY >= icon->Height) continue;
                    DWORD pixel = icon->Pixels[static_cast<size_t>(iconY) * icon->Width + static_cast<size_t>(iconX)];
                    DWORD coverage = (pixel >> 24) * opacity / 255;
                    if (!coverage) continue;
                    visited_[mark] = 1;
                    auto channel = [&](int shift)
                    {
                        return (((background >> shift) & 255) * (255 - coverage) + ((pixel >> shift) & 255) * opacity / 255 * alpha + 127) / 255;
                    };
                    background = (alpha << 24) | (channel(16) << 16) | (channel(8) << 8) | channel(0);
                }
            }
        }

        template<typename Paint>
        void End(HDC dc, Paint background, BYTE opacity = 255, const std::vector<RECT>& backgroundAreas = {})
        {
            if (!frame_) return;
            Capture(dc);
            frame_->Clear();
            background(frame_->Dc);
            BlendIcons(frame_->Dc, opacity);
            presentationAreas_.clear();
            RECT client = {0, 0, frame_->Width, frame_->Height};
            auto add = [&](const RECT& source)
            {
                RECT area = {}; if (!IntersectRect(&area, &source, &client)) return;
                for (size_t i = 0; i < presentationAreas_.size();)
                {
                    const RECT& previous = presentationAreas_[i];
                    if (area.left <= previous.right && area.right >= previous.left && area.top <= previous.bottom && area.bottom >= previous.top)
                    {
                        UnionRect(&area, &area, &previous); presentationAreas_.erase(presentationAreas_.begin() + i); i = 0;
                    }
                    else i++;
                }
                presentationAreas_.push_back(area);
            };
            for (const RECT& area : backgroundAreas) add(area);
            if (opacity) for (const Slot& slot : slots_) if (!slot.Hidden) add(slot.Rect);
            if (!presentation_ || presentation_->Width != frame_->Width || presentation_->Height != frame_->Height)
                presentation_ = std::make_unique<PresentationSurface>(dc, frame_->Width, frame_->Height);
            presentation_->Update(dc, frame_->Dc, frame_->Pixels);
            Present(dc);
        }

        void BlendIcons(HDC target, BYTE opacity = 255, const RECT* region = nullptr, POINT offset = {}, const std::function<bool(int)>& include = {})
        {
            if (opacity == 0) return;
            int saved = SaveDC(target);
            if (region) IntersectClipRect(target, region->left + offset.x, region->top + offset.y, region->right + offset.x, region->bottom + offset.y);
            BLENDFUNCTION blend = { AC_SRC_OVER, 0, opacity, AC_SRC_ALPHA };
            for (const Slot& slot : slots_)
            {
                if (slot.Hidden) continue;
                if (include && !include(slot.Index)) continue;
                RECT overlap = {};
                if (region && !IntersectRect(&overlap, region, &slot.Rect)) continue;
                auto found = icons_.find(slot.Id);
                if (found == icons_.end() || !found->second || !found->second->Valid()) continue;
                auto& icon = found->second;
                AlphaBlend(target, slot.Rect.left + offset.x, slot.Rect.top + offset.y, icon->Width, icon->Height, icon->Dc, 0, 0, icon->Width, icon->Height, blend);
            }
            RestoreDC(target, saved);
        }
    };
}
