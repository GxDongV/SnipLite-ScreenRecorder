#include "../native/AudioTimeline.h"
#include <cassert>
#include <cstdio>
#include <vector>
using namespace recorder_audio;

void Continuity()
{
    PacketClock clock;
    Timeline queue;
    queue.Prepare();
    std::vector<Stereo> signal(Rate * 3), out(signal.size());
    for (size_t i = 0; i < signal.size(); ++i) signal[i] = {short(i % 32000), short(i / 8)};
    for (unsigned i = 0; i < 300; ++i) {
        const auto p = i * Quantum;
        const int jitter = i % 3 == 0 ? 0 : i % 3 == 1 ? -1 : 1;
        clock.Submit(queue, signal.data() + p, Quantum, Frame(p) + jitter, p, i != 119, i == 1);
        // Consumer periodically stalls for half a second.
        if (i % 50 == 49) {
            auto first = p - 49 * Quantum;
            const auto from = first ? first - 8 : 0;
            assert(queue.Read(from, out.data() + from, p + Quantum - 8 - from));
        }
    }
    for (unsigned i = 0; i < signal.size() - 8; ++i) {
        assert(out[i].left == signal[i].left);
        assert(out[i].right == signal[i].right);
    }
}

void Drift(double ppm)
{
    PacketClock clock;
    Timeline queue;
    queue.Prepare();
    std::array<Stereo,Quantum> in, out;
    in.fill({9000, -5000});
    Frame read = 0;
    for (Frame i = 0; i < 360000; ++i) {
        const Frame p = i * Quantum;
        const Frame now = p + static_cast<Frame>(std::round(p * ppm / 1000000.));
        clock.Submit(queue, in.data(), Quantum, now, p, true, false);
        while (read + Quantum <= now - Rate / 20) {
            assert(queue.Read(read, out.data(), Quantum));
            for (const auto v : out) assert(v.left == 9000 && v.right == -5000);
            read += Quantum;
        }
    }
    const Frame expected = 3600 * Rate + static_cast<Frame>(std::round(3600 * Rate * ppm / 1000000.));
    while (read < expected + Rate / 10) {
        assert(queue.Read(read, out.data(), Quantum));
        for (unsigned i = 0; i < Quantum; ++i) {
            if (!out[i].left) {
                const auto error = read + i - expected;
                printf("3600s, %+g ppm: final skew %lld frames\n", ppm, static_cast<long long>(error));
                assert(std::abs(error) < 2 * Quantum);
                return;
            }
        }
        read += Quantum;
    }
    assert(false);
}

int main()
{
    Continuity();
    MixGain gain;
    assert(gain.Mix({32767,-32768}, {}).right == -32768);
    const auto sum = gain.Mix({30000,15000}, {30000,15000});
    assert(sum.left == 32767 && sum.right == 16384);
    Timeline queue;
    queue.Prepare();
    PacketClock clock;
    std::array<Stereo,Quantum> block;
    block.fill({12,34});
    clock.Submit(queue, block.data(), Quantum, 0, 0, true, false);
    clock.Submit(queue, block.data(), Quantum, 960, 960, true, true);
    assert(queue.Read(480, block.data(), Quantum));
    for(auto sample : block) assert(sample.left == 0);
    assert(queue.Read(960, block.data(), Quantum));
    assert(block[0].left == 12);
    queue.Push(1440, block.data(), Quantum);
    queue.Push(1440 + Rate * 2, block.data(), Quantum);
    assert(!queue.Read(1440, block.data(), Quantum));
    Drift(100);
    Drift(-100);
    puts("Audio timeline OK");
}
