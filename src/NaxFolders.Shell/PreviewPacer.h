#pragma once
#include <algorithm>

namespace nax
{
    // Performance-counter deadlines avoid the coarse ticks and repeated timer resets that make motion uneven.
    class PreviewPacer
    {
        long long frequency_ = 1, interval_ = 1, last_ = 0;
        bool presented_ = false;
    public:
        void Reset(long long frequency, int refreshRate)
        {
            frequency_ = (std::max)(1LL, frequency);
            int rate = std::clamp(refreshRate, 60, 240);
            interval_ = (frequency_ + rate - 1) / rate;
            presented_ = false;
        }
        bool Due(long long now) const { return !presented_ || now - last_ >= interval_; }
        void Presented(long long now) { last_ = now; presented_ = true; }
        int DelayMilliseconds(long long now) const
        {
            long long remaining = presented_ ? (std::max)(0LL, interval_ - (now - last_)) : 0;
            return static_cast<int>((std::max)(1LL, (remaining * 1000 + frequency_ - 1) / frequency_));
        }
    };
}
