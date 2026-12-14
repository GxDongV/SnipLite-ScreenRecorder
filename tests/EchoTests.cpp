#include "../native/EchoCanceller.h"
#include <cassert>
#include <cstdio>
#include <vector>
#include <random>
#include <chrono>
using namespace recorder_audio;

static void Simulate(bool stereo, unsigned delay)
{
    EchoCanceller aec;
    constexpr int seconds = 10;
    std::mt19937 rng(19);
    std::vector<Stereo> ref(Rate * seconds);
    for (auto& x : ref) {
        x.left = short(int(rng()%22001)-11000);
        x.right = stereo ? short(int(rng()%22001)-11000) : x.left;
    }
    double before = 0, after = 0, voice = 0, projection = 0, residual = 0;
    const auto start = std::chrono::steady_clock::now();
    for (unsigned t = 0; t < ref.size(); t += Quantum) {
        Stereo mic[Quantum];
        double talk[Quantum];
        for (unsigned j = 0; j < Quantum; ++j) {
            const auto i = t + j;
            const auto s = i >= delay ? ref[i - delay] : Stereo{};
            const auto r = i >= delay+384 ? ref[i - delay - 384] : Stereo{};
            talk[j] = t < 7*Rate ? 0 : 2200*std::sin(i*.094)+1650*std::sin(i*.162);
            const double echo = s.left*.31 + s.right*.18 + r.left*.09;
            mic[j].left = Pcm(echo + talk[j]);
            mic[j].right = Pcm(echo * .72 + talk[j]);
            if (t >= 5*Rate && t < 7*Rate) before += echo*echo;
        }
        aec.Process(mic, &ref[t], Quantum);
        for (unsigned j = 0; j < Quantum; ++j) {
            const double y = mic[j].left;
            if (t >= 5*Rate && t < 7*Rate) after += y*y;
            if (t >= 7*Rate) {
                voice += talk[j]*talk[j];
                projection += y*talk[j];
                residual += (y-talk[j])*(y-talk[j]);
            }
        }
    }
    double ms = std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count();
    printf("stereo=%d delay=%u ERLE=%.1f dB, near gain=%.3f, near SNR=%.1f dB, %.1f ms/10s\n",
           int(stereo),delay,10*log10(before/after),projection/voice,10*log10(voice/residual),ms);
    fflush(stdout);
    assert(after < before*.10 && projection/voice > .8 && projection/voice < 1.15);
    Stereo muted[Quantum]{};
    aec.Process(muted, ref.data(), Quantum);
    for (auto& s : muted) assert(!s.left && !s.right);
    aec.Reset();
    Stereo dry[17]{};
    dry[0] = {4000,-300};
    aec.Process(dry,muted,17);
    assert(dry[0].left == 4000 && dry[0].right == -300);
}

int main()
{
    Simulate(false, 1440);
    Simulate(true, 2400);
    Simulate(true, 4800);
}
