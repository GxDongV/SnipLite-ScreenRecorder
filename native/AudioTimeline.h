#pragma once
#include <array>
#include <algorithm>
#include <cstdint>
#include <cmath>
#include <memory>
#include <mutex>
#include <atomic>

namespace recorder_audio {
using Frame = std::int64_t;
constexpr unsigned Rate = 48000;
constexpr unsigned Quantum = Rate / 100;
struct Stereo {
    std::int16_t left{}, right{};
};
static_assert(sizeof(Stereo) == 4);

inline std::int16_t Pcm(double x) noexcept
{
    return static_cast<std::int16_t>(std::clamp(std::round(x), -32768., 32767.));
}

// A single generation tag per 10 ms page. Unpublished regions are silence,
// including the periods in which a loopback device supplies no packets.
class Timeline {
    struct Page {
        Frame index = -1;
        std::array<Stereo, Quantum> data{};
    };
    using Pages = std::array<Page, 200>;
    std::unique_ptr<Pages> pages_;
    std::mutex lock_;
    Frame consumed_{};
    bool overflow_{};

public:
    void Prepare()
    {
        std::scoped_lock guard(lock_);
        if (!pages_) pages_ = std::make_unique<Pages>();
    }

    void Push(Frame start, const Stereo* samples, unsigned count)
    {
        std::scoped_lock guard(lock_);
        for (unsigned n = 0; n < count;) {
            const Frame pos = start + n;
            if (pos < consumed_) {
                n += static_cast<unsigned>(std::min<Frame>(count - n, consumed_ - pos));
                continue;
            }
            const auto index = pos / Quantum;
            auto& page = (*pages_)[index % pages_->size()];
            if (page.index != index) {
                if (page.index >= 0 && (page.index + 1) * Quantum > consumed_) {
                    overflow_ = true;
                    return;
                }
                page.index = index;
                page.data.fill({});
            }
            const auto offset = static_cast<unsigned>(pos % Quantum);
            const auto size = std::min(count - n, Quantum - offset);
            std::copy_n(samples + n, size, page.data.begin() + offset);
            n += size;
        }
    }

    bool Read(Frame start, Stereo* dest, unsigned count)
    {
        std::scoped_lock guard(lock_);
        if (overflow_) return false;
        for (unsigned n = 0; n < count;) {
            const Frame pos = start + n;
            const auto offset = static_cast<unsigned>(pos % Quantum);
            const auto size = std::min(count - n, Quantum - offset);
            const auto index = pos / Quantum;
            const Page* p = pages_ ? &(*pages_)[index % pages_->size()] : nullptr;
            if (p && p->index == index) std::copy_n(p->data.begin() + offset, size, dest + n);
            else std::fill_n(dest + n, size, Stereo{});
            n += size;
        }
        consumed_ = start + count;
        return true;
    }
};

// Only track persistent clock skew. Consecutive packets are joined by frame
// count, never independently rounded onto a QPC-derived sample grid.
class PacketClock {
    static constexpr int Taps = 16, Phases = 256;
    using Table = std::array<std::array<float, Taps>, Phases + 1>;
    static const Table& Filter()
    {
        static const Table coefficients = [] {
            Table result{};
            constexpr double pi = 3.141592653589793;
            for (int p = 0; p <= Phases; ++p) {
                double sum = 0;
                for (int k = 0; k < Taps; ++k) {
                    const double x = pi * (k - 7 - double(p) / Phases);
                    const double v = (x == 0 ? 1 : std::sin(x) / x) * (.5 + .5 * std::cos(x / 8));
                    result[p][k] = static_cast<float>(v);
                    sum += v;
                }
                for (auto& v : result[p]) v = static_cast<float>(v / sum);
            }
            return result;
        }();
        return coefficients;
    }

    std::array<Stereo, Taps> history_{};
    unsigned head_{};
    Frame next_{};
    std::uint64_t deviceEnd_{};
    double phase_{}, error_{};
    bool started_{}, haveDevice_{};

    Stereo Sample() const noexcept
    {
        if (phase_ == 0) return history_[(head_ + 7) % Taps];
        const auto& coeff = Filter()[static_cast<unsigned>(phase_ * Phases + .5)];
        double l = 0, r = 0;
        for (unsigned i = 0; i < Taps; ++i) {
            const auto& v = history_[(head_ + i) % Taps];
            l += v.left * coeff[i];
            r += v.right * coeff[i];
        }
        return {Pcm(l), Pcm(r)};
    }

public:
    void Submit(Timeline& dest, const Stereo* input, unsigned frames, Frame qpcFrame,
                std::uint64_t device, bool valid, bool discontinuity)
    {
        const Frame delta = qpcFrame - next_;
        const bool deviceJump = valid && haveDevice_ && device != deviceEnd_;
        // Some drivers express position at the endpoint's native sample rate.
        // Require corroborating wall-time evidence for a break in such streams.
        if (!started_ || (valid && (std::abs(delta) > Rate / 10 ||
            ((deviceJump || discontinuity) && std::abs(delta) > Rate / 250)))) {
            next_ = qpcFrame;
            phase_ = error_ = 0;
            history_.fill({});
            started_ = true;
        } else if (valid) {
            error_ += .02 * (std::clamp<double>(static_cast<double>(delta), -480, 480) - error_);
        }
        haveDevice_ = valid;
        deviceEnd_ = device + frames;
        // A 1 ms dead band leaves ordinary music bit-exact. Slew at most 0.1%.
        const double step = 1. - std::clamp((error_ - std::clamp(error_, -48., 48.)) / (Rate * 2.), -.001, .001);
        std::array<Stereo, Quantum> output;
        unsigned used = 0;
        for (unsigned i = 0; i < frames; ++i) {
            history_[head_] = input ? input[i] : Stereo{};
            head_ = (head_ + 1) % Taps;
            while (phase_ < 1.) {
                output[used++] = Sample();
                phase_ += step;
                if (used == Quantum) {
                    dest.Push(next_ - 8, output.data(), used);
                    next_ += used;
                    used = 0;
                }
            }
            phase_ -= 1.;
        }
        if (used) dest.Push(next_ - 8, output.data(), used);
        next_ += used;
    }
};

class MixGain {
    double gain_ = 1;
public:
    Stereo Mix(Stereo system, Stereo mic) noexcept
    {
        const int l = system.left + mic.left, r = system.right + mic.right;
        const double ceiling = std::max({1., l / 32767., r / 32767., -l / 32768., -r / 32768.});
        gain_ = std::min(1. / ceiling, gain_ + (1. - gain_) / 4800.);
        return {Pcm(l * gain_), Pcm(r * gain_)};
    }
};
}
