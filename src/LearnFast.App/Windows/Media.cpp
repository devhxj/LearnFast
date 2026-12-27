// 解码只在语音进程中运行。只接受本地文件句柄创建的字节流，禁止 Media Foundation 将文件名解释为网络 URL。
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl/client.h>
using Microsoft::WRL::ComPtr;

#define CHECK(call) do { const HRESULT status = (call); if (FAILED(status)) return status; } while(false)

static HRESULT ReadAudio(const wchar_t* file)
{
    ComPtr<IMFByteStream> stream;
    CHECK(MFCreateFile(MF_ACCESSMODE_READ, MF_OPENMODE_FAIL_IF_NOT_EXIST, MF_FILEFLAGS_NONE, file, &stream));
    ComPtr<IMFSourceReader> reader;
    CHECK(MFCreateSourceReaderFromByteStream(stream.Get(), nullptr, &reader));
    const DWORD audio = MF_SOURCE_READER_FIRST_AUDIO_STREAM;
    CHECK(reader->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, FALSE));
    CHECK(reader->SetStreamSelection(audio, TRUE));
    ComPtr<IMFMediaType> format;
    CHECK(MFCreateMediaType(&format));
    CHECK(format->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio));
    CHECK(format->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM));
    CHECK(format->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 1));
    CHECK(format->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, 16000));
    CHECK(format->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16));
    CHECK(format->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, 2));
    CHECK(format->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 32000));
    CHECK(reader->SetCurrentMediaType(audio, nullptr, format.Get()));
    auto output = GetStdHandle(STD_OUTPUT_HANDLE);
    for (;;)
    {
        DWORD flags = 0;
        ComPtr<IMFSample> sample;
        CHECK(reader->ReadSample(audio, 0, nullptr, &flags, nullptr, &sample));
        if (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED)) return E_FAIL;
        if (sample)
        {
            ComPtr<IMFMediaBuffer> buffer;
            CHECK(sample->ConvertToContiguousBuffer(&buffer));
            BYTE* data = nullptr;
            DWORD size = 0, sent = 0;
            CHECK(buffer->Lock(&data, nullptr, &size));
            const bool ok = WriteFile(output, data, size, &sent, nullptr) && size == sent;
            buffer->Unlock();
            if (!ok) return E_ABORT;
        }
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) return S_OK;
    }
}

extern "C" __declspec(dllexport) HRESULT DecodeToPipe(const wchar_t* file)
{
    CHECK(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
    auto hr = MFStartup(MF_VERSION);
    if (SUCCEEDED(hr))
    {
        hr = ReadAudio(file);
        MFShutdown();
    }
    CoUninitialize();
    return hr;
}
