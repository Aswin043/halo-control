#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl.h>
#include <cstdio>
#include <thread>
#include <vector>

using Microsoft::WRL::ComPtr;
const GUID PipeAttribute = {0x3fd96ea9,0xe0ad,0x4f2c,{0x8d,0x65,0x9f,0x57,0xcd,0xa5,0x08,0x57}};
const CLSID CameraClsid = {0x1d72c5ac,0x46e1,0x446e,{0x8f,0x64,0xa0,0xc7,0xdd,0xe2,0x94,0xc7}};
constexpr DWORD FrameBytes = 640 * 360 * 3 / 2;
using GetClass = HRESULT (WINAPI*)(REFCLSID, REFIID, void**);

#define VERIFY(expression) do { const auto hr = (expression); if (FAILED(hr)) { \
    std::printf("%s returned %08X\n", #expression, static_cast<unsigned>(hr)); return 1; } } while (false)

static int CheckSource(GetClass entry, const wchar_t* pipe) {
    ComPtr<IClassFactory> factory;
    VERIFY(entry(CameraClsid, IID_PPV_ARGS(&factory)));
    ComPtr<IMFActivate> activate;
    VERIFY(factory->CreateInstance(nullptr, IID_PPV_ARGS(&activate)));
    VERIFY(activate->SetString(PipeAttribute, pipe));
    ComPtr<IMFMediaSource> source;
    VERIFY(activate->ActivateObject(IID_PPV_ARGS(&source)));
    ComPtr<IMFSourceReader> reader;
    VERIFY(MFCreateSourceReaderFromMediaSource(source.Get(), nullptr, &reader));
    int result = 1;
    for (unsigned attempt = 0; attempt < 30; ++attempt) {
        DWORD flags = 0;
        LONGLONG timestamp = 0;
        ComPtr<IMFSample> sample;
        VERIFY(reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, &flags, &timestamp, &sample));
        if (!sample) continue;
        ComPtr<IMFMediaBuffer> data;
        VERIFY(sample->ConvertToContiguousBuffer(&data));
        BYTE* bytes = nullptr;
        DWORD length = 0;
        VERIFY(data->Lock(&bytes, nullptr, &length));
        const bool found = length == FrameBytes && bytes[0] == 91 && bytes[640 * 360] == 43;
        VERIFY(data->Unlock());
        if (found) { result = 0; break; }
    }
    reader.Reset();
    source->Shutdown();
    activate->ShutdownObject();
    if (result == 0) std::puts("Media Foundation received the expected NV12 image over the Halo pipe.");
    else std::puts("The source reader did not receive the synthetic image.");
    return result;
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 1;
    VERIFY(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
    VERIFY(MFStartup(MF_VERSION, MFSTARTUP_FULL));
    auto dll = LoadLibraryExW(argv[1], nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!dll) return 1;
    auto entry = reinterpret_cast<GetClass>(GetProcAddress(dll, "DllGetClassObject"));
    if (!entry) return 1;
    wchar_t name[96]{};
    swprintf_s(name, LR"(\\.\pipe\HaloCamera-%032lx)", GetCurrentProcessId());
    HANDLE server = CreateNamedPipeW(name, PIPE_ACCESS_OUTBOUND, PIPE_REJECT_REMOTE_CLIENTS, 1,
        FrameBytes * 2, 0, 0, nullptr);
    if (server == INVALID_HANDLE_VALUE) return 1;
    std::thread producer([server] {
        if (!ConnectNamedPipe(server, nullptr) && GetLastError() != ERROR_PIPE_CONNECTED) return;
        std::vector<BYTE> image(FrameBytes, 91);
        image[640 * 360] = 43;
        DWORD written = 0;
        WriteFile(server, image.data(), FrameBytes, &written, nullptr);
    });
    const int result = CheckSource(entry, name);
    CancelSynchronousIo(producer.native_handle());
    producer.join();
    CloseHandle(server);
    MFShutdown();
    CoUninitialize();
    return result;
}
