#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <winrt/base.h>
#include <cassert>
#include <cstdio>
#include <filesystem>
#include <vector>
#include "../native/RecorderAudio.h"
namespace fs = std::filesystem;
using winrt::check_hresult;

extern "C" {
HRESULT sr_open_video(const wchar_t*,UINT,UINT,UINT,UINT,UINT,UINT,UINT,UINT,BOOL,const wchar_t*,const wchar_t*,void**);
HRESULT sr_write_frame(void*,const unsigned char*);
HRESULT sr_finish_video(void*);
void sr_close_video(void*);
HRESULT sr_open_reader(const wchar_t*,void**);
HRESULT sr_read_frame(void*,UINT,UINT,unsigned char*);
void sr_close_reader(void*);
UINT sr_update_audio(void*,UINT,BOOL,UINT*,UINT*);
LONGLONG sr_elapsed_ticks(void*);
HRESULT sr_set_audio_devices(void*,const wchar_t*,const wchar_t*);
}

// Animation export decodes a temporary H.264 stream. Check spatial content,
// including the first sample, rather than just frame size and duration.
void CheckAnimationFrames(const fs::path& file, UINT width, UINT height)
{
    void* writer{};
    check_hresult(sr_open_video(file.c_str(),width,height,width,height,20,0,1,2,FALSE,nullptr,nullptr,&writer));
    std::vector<unsigned char> pixels(width * height * 4);
    for (UINT y = 0; y < height; ++y) {
        for (UINT x = 0; x < width; ++x) {
            auto* pixel = pixels.data() + (y * width + x) * 4;
            pixel[0] = pixel[1] = pixel[2] = ((x / 32 + y / 48) % 2) ? 225 : 25;
        }
    }
    for (int i = 0; i < 3; ++i) check_hresult(sr_write_frame(writer, pixels.data()));
    check_hresult(sr_finish_video(writer));
    sr_close_video(writer);

    void* reader{};
    check_hresult(sr_open_reader(file.c_str(), &reader));
    std::vector<unsigned char> decoded(pixels.size());
    for (int i = 0; i < 3; ++i) {
        auto hr = sr_read_frame(reader, width, height, decoded.data());
        check_hresult(hr);
        assert(hr == S_OK);
        for (UINT y = 0; y < height; ++y) {
            for (UINT x = 16; x < width; x += 32) {
                const auto offset = (y * width + x) * 4;
                assert(std::abs(int(decoded[offset]) - pixels[offset]) < 50);
            }
        }
    }
    sr_close_reader(reader);
    fs::remove(file);
    printf("Animation frame layout %ux%u OK\n", width, height);
}

void Inspect(const fs::path& file, double expected)
{
    for (const auto stream : {MF_SOURCE_READER_FIRST_AUDIO_STREAM, MF_SOURCE_READER_FIRST_VIDEO_STREAM}) {
        winrt::com_ptr<IMFSourceReader> reader;
        check_hresult(MFCreateSourceReaderFromURL(file.c_str(), nullptr, reader.put()));
        winrt::com_ptr<IMFMediaType> type;
        check_hresult(reader->GetNativeMediaType(stream,0,type.put()));
        if (stream == MF_SOURCE_READER_FIRST_AUDIO_STREAM) {
            assert(MFGetAttributeUINT32(type.get(), MF_MT_AUDIO_SAMPLES_PER_SECOND, 0) == 48000);
            assert(MFGetAttributeUINT32(type.get(), MF_MT_AUDIO_NUM_CHANNELS, 0) == 2);
            printf("AAC bytes/sec %u\n", MFGetAttributeUINT32(type.get(), MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 0));
        }
        check_hresult(reader->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE));
        check_hresult(reader->SetStreamSelection(stream, TRUE));
        LONGLONG end = 0, prev = -1, maxGap = 0;
        int count = 0;
        for (;;) {
            winrt::com_ptr<IMFSample> packet;
            DWORD flags{};
            LONGLONG pts{};
            check_hresult(reader->ReadSample(stream,0,nullptr,&flags,&pts,packet.put()));
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) break;
            if (!packet) continue;
            LONGLONG duration{};
            check_hresult(packet->GetSampleDuration(&duration));
            assert(pts >= prev);
            maxGap = std::max(pts-prev, maxGap);
            end = pts + duration;
            prev = pts;
            ++count;
        }
        printf("%s packets %d end %.5fs max step %.2fms\n",
               stream == MF_SOURCE_READER_FIRST_AUDIO_STREAM ? "audio" : "video", count, end/1.e7,maxGap/1.e4);
        fflush(stdout);
        assert(count > 0 && std::abs(end/1.e7 - expected) < .09);
        if (stream == MF_SOURCE_READER_FIRST_AUDIO_STREAM) assert(maxGap < 225000);
    }
}

int main(int argc, char**)
{
    winrt::init_apartment(winrt::apartment_type::multi_threaded);
    check_hresult(MFStartup(MF_VERSION));
    // Optional device smoke test. No file or audio payload is exported.
    if (argc > 1) {
        std::atomic<recorder_audio::Frame> base(recorder_audio::SamplePosition(recorder_audio::ClockTicks()));
        recorder_audio::Input input;
        for (unsigned i = 0; i < 2; ++i) {
            input.Configure(true,eRender,L"",base);
            Sleep(400);
            printf("loopback active %d\n", int(input.Active()));
            assert(input.Active());
            input.Stop();
            assert(!input.Active());
        }
    }
    const auto dir = fs::current_path() / (L"test-" + std::to_wstring(GetTickCount64()));
    assert(fs::create_directory(dir));
    const auto file = dir / L"session.mp4", mic = dir / L"mic.wav", sys = dir / L"sys.wav";
    CheckAnimationFrames(file, 1499, 619);
    CheckAnimationFrames(file, 1500, 620);
    CheckAnimationFrames(file, 640, 368);
    void* writer = nullptr;
    check_hresult(sr_open_video(file.c_str(),320,240,320,240,20,0,1,2,TRUE,mic.c_str(),sys.c_str(),&writer));
    std::vector<unsigned char> pixels(320 * 240 * 4, 80);
    UINT a{},b{};
    auto start = GetTickCount64();
    for (unsigned i = 0; i < 40; ++i) {
        if (i == 8) {
            sr_update_audio(writer,0,TRUE,&a,&b);
            const auto before = sr_elapsed_ticks(writer);
            Sleep(300);
            assert(before == sr_elapsed_ticks(writer));
        }
        sr_update_audio(writer,0,FALSE,&a,&b);
        if (i == 16) Sleep(500);
        for (unsigned j = 0; j < 320; ++j) pixels[i*320*4+j*4] = 230;
        check_hresult(sr_write_frame(writer, pixels.data()));
        Sleep(50);
    }
    const double duration = sr_elapsed_ticks(writer)/1.e7;
    check_hresult(sr_finish_video(writer));
    sr_close_video(writer);
    printf("wall %.3f, active %.4f\n", (GetTickCount64()-start)/1000.,duration);
    assert(fs::file_size(mic) == fs::file_size(sys));
    double wave = (fs::file_size(sys)-44)/192000.;
    printf("WAV %.5fs\n", wave);
    assert(std::abs(wave-duration) < .01);
    Inspect(file,wave);
    MFShutdown();
    fs::remove(file);
    fs::remove(mic);
    fs::remove(sys);
    fs::remove(dir);
    puts("Recorder integration OK");
}
