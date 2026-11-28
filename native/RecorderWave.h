#pragma once

struct WaveWriter {
    HANDLE file = INVALID_HANDLE_VALUE;
    DWORD dataSize{};

    ~WaveWriter() { if (file != INVALID_HANDLE_VALUE) CloseHandle(file); }

    void Open(const wchar_t* path)
    {
        if (!path) return;
        file = CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file == INVALID_HANDLE_VALUE) winrt::throw_last_error();
        Header();
    }

    void Append(const void* data, DWORD size)
    {
        if (file == INVALID_HANDLE_VALUE) return;
        if (size > MAXDWORD - 36 - dataSize)
            winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_FILE_TOO_LARGE));
        Write(data, size);
        dataSize += size;
    }

    void Finish()
    {
        if (file == INVALID_HANDLE_VALUE) return;
        LARGE_INTEGER start{};
        winrt::check_bool(SetFilePointerEx(file, start, nullptr, FILE_BEGIN));
        Header();
        winrt::check_bool(FlushFileBuffers(file));
    }

    explicit operator bool() const noexcept { return file != INVALID_HANDLE_VALUE; }

private:
    void Header()
    {
        const DWORD riffSize = dataSize + 36;
        const DWORD formatSize = 16;
        const WORD format = WAVE_FORMAT_PCM;
        const WORD channels = recorder_audio::Channels;
        const DWORD rate = recorder_audio::SampleRate;
        const DWORD bytesPerSecond = rate * recorder_audio::BlockAlign;
        const WORD alignment = recorder_audio::BlockAlign;
        const WORD bits = 16;
        Write("RIFF", 4);
        Write(&riffSize, 4);
        Write("WAVEfmt ", 8);
        Write(&formatSize, 4);
        Write(&format, 2);
        Write(&channels, 2);
        Write(&rate, 4);
        Write(&bytesPerSecond, 4);
        Write(&alignment, 2);
        Write(&bits, 2);
        Write("data", 4);
        Write(&dataSize, 4);
    }

    void Write(const void* data, DWORD size)
    {
        DWORD written{};
        winrt::check_bool(WriteFile(file, data, size, &written, nullptr));
        if (written != size) winrt::throw_hresult(STG_E_WRITEFAULT);
    }
};
