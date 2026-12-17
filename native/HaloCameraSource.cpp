#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <ks.h>
#include <ksmedia.h>
#include <ksproxy.h>
#include <cfgmgr32.h>
#include <wrl.h>
#include <array>
#include <mutex>
#include <string>
#include <algorithm>

using Microsoft::WRL::ComPtr;
using namespace Microsoft::WRL;
using Classic = RuntimeClassFlags<ClassicCom>;

// The app and the Frame Server source share this one activation attribute.
const GUID PipeAttribute = {0x3fd96ea9,0xe0ad,0x4f2c,{0x8d,0x65,0x9f,0x57,0xcd,0xa5,0x08,0x57}};
const DEVPROPKEY PipeProperty = {PipeAttribute, 2};
// {1D72C5AC-46E1-446E-8F64-A0C7DDE294C7}
const CLSID CameraClsid = {0x1d72c5ac,0x46e1,0x446e,{0x8f,0x64,0xa0,0xc7,0xdd,0xe2,0x94,0xc7}};
constexpr DWORD Width = 640, Height = 360, FramesPerSecond = 15;
constexpr DWORD FrameBytes = Width * Height * 3 / 2;
constexpr LONGLONG FrameDuration = 10000000 / FramesPerSecond;

#define CHECK(expression) do { const HRESULT status = (expression); if (FAILED(status)) return status; } while (false)

static std::wstring PipeFromAttributes(IMFAttributes* attributes) {
    WCHAR value[128]{};
    if (FAILED(attributes->GetString(PipeAttribute, value, ARRAYSIZE(value), nullptr))) {
        WCHAR link[1024]{};
        DEVPROPTYPE type = 0;
        ULONG size = sizeof(value);
        if (FAILED(attributes->GetString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK,
                link, ARRAYSIZE(link), nullptr)) ||
            CM_Get_Device_Interface_PropertyW(link, &PipeProperty, &type,
                reinterpret_cast<PBYTE>(value), &size, 0) != CR_SUCCESS ||
            type != DEVPROP_TYPE_STRING || size > sizeof(value) || value[ARRAYSIZE(value) - 1] != 0) return {};
    }
    const std::wstring name(value);
    const std::wstring prefix = LR"(\\.\pipe\HaloCamera-)";
    if (name.compare(0, prefix.size(), prefix) != 0 || name.size() != prefix.size() + 32 ||
        name.find_first_not_of(L"0123456789abcdef", prefix.size()) != std::wstring::npos) return {};
    return name;
}

class Feed {
public:
    void Configure(std::wstring name) {
        if (path_ == name) return;
        Disconnect();
        path_ = std::move(name);
    }
    ~Feed() { Close(); }

    void CopyTo(BYTE* output) {
        if (pipe_ == INVALID_HANDLE_VALUE && !path_.empty())
            pipe_ = CreateFileW(path_.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING, 0, nullptr);

        // Pull at most two frames per request. Never wait for Halo to write.
        for (unsigned read = 0; pipe_ != INVALID_HANDLE_VALUE && read < 2; ++read) {
            DWORD available = 0;
            if (!PeekNamedPipe(pipe_, nullptr, 0, nullptr, &available, nullptr)) { Disconnect(); break; }
            if (!available) break;
            const DWORD requested = (std::min)(available, FrameBytes - filled_);
            DWORD received = 0;
            if (!ReadFile(pipe_, incoming_.data() + filled_, requested, &received, nullptr) || !received) {
                Disconnect();
                break;
            }
            filled_ += received;
            if (filled_ == FrameBytes) {
                current_.swap(incoming_);
                filled_ = 0;
                lastFrame_ = GetTickCount64();
            }
        }
        if (GetTickCount64() - lastFrame_ > 1200) Black();
        CopyMemory(output, current_.data(), FrameBytes);
    }

    void Disconnect() { Close(); filled_ = 0; Black(); }

private:
    void Close() {
        if (pipe_ != INVALID_HANDLE_VALUE) CloseHandle(pipe_);
        pipe_ = INVALID_HANDLE_VALUE;
    }
    void Black() {
        std::fill_n(current_.begin(), Width * Height, BYTE{16});
        std::fill(current_.begin() + Width * Height, current_.end(), BYTE{128});
    }
    std::wstring path_;
    HANDLE pipe_ = INVALID_HANDLE_VALUE;
    DWORD filled_ = 0;
    ULONGLONG lastFrame_ = 0;
    std::array<BYTE, FrameBytes> current_{}, incoming_{};
};

class CameraStream final :
    public RuntimeClass<Classic, ChainInterfaces<IMFMediaStream2, IMFMediaStream, IMFMediaEventGenerator>, IMFAsyncCallback> {
public:
    HRESULT Initialize(IMFMediaSource* source, IMFStreamDescriptor* descriptor, std::wstring pipe) {
        source_ = source;
        descriptor_ = descriptor;
        feed_.Configure(std::move(pipe));
        return MFCreateEventQueue(&events_);
    }
    void SetPipe(std::wstring pipe) {
        std::lock_guard<std::mutex> lock(mutex_);
        feed_.Configure(std::move(pipe));
    }
    IFACEMETHODIMP GetEvent(DWORD flags, IMFMediaEvent** value) override { return events_->GetEvent(flags, value); }
    IFACEMETHODIMP BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) override { return events_->BeginGetEvent(callback, state); }
    IFACEMETHODIMP EndGetEvent(IMFAsyncResult* r, IMFMediaEvent** value) override { return events_->EndGetEvent(r, value); }
    IFACEMETHODIMP QueueEvent(MediaEventType t, REFGUID g, HRESULT status, const PROPVARIANT* v) override { return events_->QueueEventParamVar(t, g, status, v); }
    IFACEMETHODIMP GetMediaSource(IMFMediaSource** source) override {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!source) return E_POINTER;
        *source = nullptr;
        return source_ ? source_.CopyTo(source) : MF_E_SHUTDOWN;
    }
    IFACEMETHODIMP GetStreamDescriptor(IMFStreamDescriptor** descriptor) override {
        return descriptor_.CopyTo(descriptor);
    }
    IFACEMETHODIMP SetStreamState(MF_STREAM_STATE state) override {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!source_) return MF_E_SHUTDOWN;
        if (state != MF_STREAM_STATE_RUNNING && state != MF_STREAM_STATE_STOPPED && state != MF_STREAM_STATE_PAUSED)
            return E_INVALIDARG;
        if (state_ != state && state == MF_STREAM_STATE_RUNNING) nextTime_ = 0;
        state_ = state;
        return S_OK;
    }
    IFACEMETHODIMP GetStreamState(MF_STREAM_STATE* value) override {
        if (!value) return E_POINTER;
        std::lock_guard<std::mutex> lock(mutex_);
        *value = state_;
        return S_OK;
    }
    IFACEMETHODIMP RequestSample(IUnknown* token) override {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!source_) return MF_E_SHUTDOWN;
        if (state_ != MF_STREAM_STATE_RUNNING) return MF_E_INVALIDREQUEST;
        const auto now = MFGetSystemTime();
        const LONGLONG due = (std::max)(now, nextTime_);
        nextTime_ = due + FrameDuration;
        MFWORKITEM_KEY key;
        return MFScheduleWorkItem(this, token, -((due - now + 9999) / 10000 + 1), &key);
    }
    IFACEMETHODIMP GetParameters(DWORD*, DWORD*) override { return E_NOTIMPL; }
    IFACEMETHODIMP Invoke(IMFAsyncResult* work) override {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!source_ || state_ != MF_STREAM_STATE_RUNNING) return S_OK;
        ComPtr<IMFSample> sample;
        ComPtr<IMFMediaBuffer> buffer;
        CHECK(MFCreateSample(&sample));
        CHECK(MFCreateMemoryBuffer(FrameBytes, &buffer));
        BYTE* bytes = nullptr;
        CHECK(buffer->Lock(&bytes, nullptr, nullptr));
        feed_.CopyTo(bytes);
        CHECK(buffer->Unlock());
        CHECK(buffer->SetCurrentLength(FrameBytes));
        CHECK(sample->AddBuffer(buffer.Get()));
        CHECK(sample->SetSampleTime(MFGetSystemTime()));
        CHECK(sample->SetSampleDuration(FrameDuration));
        ComPtr<IUnknown> token;
        if (SUCCEEDED(work->GetState(&token)) && token) CHECK(sample->SetUnknown(MFSampleExtension_Token, token.Get()));
        return events_->QueueEventParamUnk(MEMediaSample, GUID_NULL, S_OK, sample.Get());
    }
    void Shutdown() {
        std::lock_guard<std::mutex> lock(mutex_);
        state_ = MF_STREAM_STATE_STOPPED;
        feed_.Disconnect();
        source_.Reset();
        events_->Shutdown();
    }

private:
    std::mutex mutex_;
    Feed feed_;
    ComPtr<IMFMediaSource> source_;
    ComPtr<IMFMediaEventQueue> events_;
    ComPtr<IMFStreamDescriptor> descriptor_;
    MF_STREAM_STATE state_ = MF_STREAM_STATE_STOPPED;
    LONGLONG nextTime_ = 0;
};

class CameraSource final : public RuntimeClass<Classic,
    ChainInterfaces<IMFMediaSourceEx, IMFMediaSource, IMFMediaEventGenerator>,
    IMFGetService, IMFSampleAllocatorControl, IKsControl> {
public:
    HRESULT Initialize(IMFAttributes* attributes, std::wstring pipe) {
        CHECK(MFCreateEventQueue(&events_));
        CHECK(MFCreateAttributes(&attributes_, 8));
        CHECK(attributes->CopyAllItems(attributes_.Get()));
        CHECK(attributes_->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID));
        ComPtr<IMFMediaType> type;
        CHECK(MFCreateMediaType(&type));
        CHECK(type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
        CHECK(type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12));
        CHECK(MFSetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, Width, Height));
        CHECK(MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE, FramesPerSecond, 1));
        CHECK(MFSetAttributeRatio(type.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1));
        CHECK(type->SetUINT32(MF_MT_DEFAULT_STRIDE, Width));
        CHECK(type->SetUINT32(MF_MT_SAMPLE_SIZE, FrameBytes));
        CHECK(type->SetUINT32(MF_MT_FIXED_SIZE_SAMPLES, TRUE));
        CHECK(type->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE));
        CHECK(type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
        ComPtr<IMFStreamDescriptor> descriptor;
        IMFMediaType* types[] = {type.Get()};
        CHECK(MFCreateStreamDescriptor(0, 1, types, &descriptor));
        CHECK(descriptor->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, PINNAME_VIDEO_CAPTURE));
        CHECK(descriptor->SetUINT32(MF_DEVICESTREAM_STREAM_ID, 0));
        CHECK(descriptor->SetUINT32(MF_DEVICESTREAM_FRAMESERVER_SHARED, TRUE));
        ComPtr<IMFMediaTypeHandler> handler;
        CHECK(descriptor->GetMediaTypeHandler(&handler));
        CHECK(handler->SetCurrentMediaType(type.Get()));
        IMFStreamDescriptor* descriptors[] = {descriptor.Get()};
        CHECK(MFCreatePresentationDescriptor(1, descriptors, &presentation_));
        CHECK(presentation_->SelectStream(0));
        stream_ = Make<CameraStream>();
        if (!stream_) return E_OUTOFMEMORY;
        const HRESULT result = stream_->Initialize(this, descriptor.Get(), std::move(pipe));
        if (FAILED(result)) stream_.Reset();
        return result;
    }
    IFACEMETHODIMP GetEvent(DWORD f, IMFMediaEvent** v) override { return events_->GetEvent(f, v); }
    IFACEMETHODIMP BeginGetEvent(IMFAsyncCallback* c, IUnknown* s) override { return events_->BeginGetEvent(c, s); }
    IFACEMETHODIMP EndGetEvent(IMFAsyncResult* r, IMFMediaEvent** v) override { return events_->EndGetEvent(r, v); }
    IFACEMETHODIMP QueueEvent(MediaEventType t, REFGUID g, HRESULT h, const PROPVARIANT* v) override { return events_->QueueEventParamVar(t, g, h, v); }
    IFACEMETHODIMP GetCharacteristics(DWORD* value) override {
        if (!value) return E_POINTER;
        *value = MFMEDIASOURCE_IS_LIVE;
        return S_OK;
    }
    IFACEMETHODIMP CreatePresentationDescriptor(IMFPresentationDescriptor** value) override {
        return presentation_->Clone(value);
    }
    IFACEMETHODIMP Start(IMFPresentationDescriptor* descriptor, const GUID* format, const PROPVARIANT* position) override {
        if (!descriptor || !position) return E_POINTER;
        if (format && *format != GUID_NULL) return MF_E_UNSUPPORTED_TIME_FORMAT;
        std::lock_guard<std::mutex> lock(mutex_);
        if (!stream_) return MF_E_SHUTDOWN;
        BOOL selected = FALSE;
        ComPtr<IMFStreamDescriptor> requested;
        CHECK(descriptor->GetStreamDescriptorByIndex(0, &selected, &requested));
        if (!selected) return MF_E_INVALIDREQUEST;
        auto pipe = PipeFromAttributes(attributes_.Get());
        if (!pipe.empty()) stream_->SetPipe(std::move(pipe));
        CHECK(stream_->SetStreamState(MF_STREAM_STATE_RUNNING));
        CHECK(events_->QueueEventParamUnk(started_ ? MEUpdatedStream : MENewStream, GUID_NULL, S_OK,
            static_cast<IMFMediaStream2*>(stream_.Get())));
        started_ = true;
        CHECK(stream_->QueueEvent(MEStreamStarted, GUID_NULL, S_OK, position));
        return QueueEvent(MESourceStarted, GUID_NULL, S_OK, position);
    }
    IFACEMETHODIMP Stop() override {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!stream_) return MF_E_SHUTDOWN;
        CHECK(stream_->SetStreamState(MF_STREAM_STATE_STOPPED));
        CHECK(stream_->QueueEvent(MEStreamStopped, GUID_NULL, S_OK, nullptr));
        return QueueEvent(MESourceStopped, GUID_NULL, S_OK, nullptr);
    }
    IFACEMETHODIMP Pause() override { return MF_E_INVALID_STATE_TRANSITION; }
    IFACEMETHODIMP Shutdown() override {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!stream_) return S_OK;
        stream_->Shutdown();
        stream_.Reset();
        events_->Shutdown();
        return S_OK;
    }
    IFACEMETHODIMP GetSourceAttributes(IMFAttributes** value) override { return attributes_.CopyTo(value); }
    IFACEMETHODIMP GetStreamAttributes(DWORD id, IMFAttributes** value) override {
        if (id != 0) return MF_E_INVALIDSTREAMNUMBER;
        std::lock_guard<std::mutex> lock(mutex_);
        if (!stream_) return MF_E_SHUTDOWN;
        ComPtr<IMFStreamDescriptor> descriptor;
        CHECK(stream_->GetStreamDescriptor(&descriptor));
        return descriptor.CopyTo(value);
    }
    IFACEMETHODIMP SetD3DManager(IUnknown*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetService(REFGUID, REFIID, void**) override { return MF_E_UNSUPPORTED_SERVICE; }
    IFACEMETHODIMP SetDefaultAllocator(DWORD, IUnknown*) override { return S_OK; }
    IFACEMETHODIMP GetAllocatorUsage(DWORD id, DWORD* inputId, MFSampleAllocatorUsage* usage) override {
        if (id != 0) return MF_E_INVALIDSTREAMNUMBER;
        if (!inputId || !usage) return E_POINTER;
        *inputId = id;
        *usage = MFSampleAllocatorUsage_UsesCustomAllocator;
        return S_OK;
    }
    IFACEMETHODIMP KsProperty(PKSPROPERTY, ULONG, LPVOID, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    IFACEMETHODIMP KsMethod(PKSMETHOD, ULONG, LPVOID, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    IFACEMETHODIMP KsEvent(PKSEVENT, ULONG, LPVOID, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }

private:
    std::mutex mutex_;
    ComPtr<CameraStream> stream_;
    ComPtr<IMFMediaEventQueue> events_;
    ComPtr<IMFAttributes> attributes_;
    ComPtr<IMFPresentationDescriptor> presentation_;
    bool started_ = false;
};

class CameraActivation final : public RuntimeClass<Classic, ChainInterfaces<IMFActivate, IMFAttributes>> {
public:
    HRESULT Initialize() { return MFCreateAttributes(&attributes_, 10); }
    IFACEMETHODIMP ActivateObject(REFIID iid, void** result) override {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (!source_) {
            auto source = Make<CameraSource>();
            if (!source) return E_OUTOFMEMORY;
            CHECK(source->Initialize(attributes_.Get(), PipeFromAttributes(attributes_.Get())));
            source_ = source;
        }
        return source_.CopyTo(iid, result);
    }
    IFACEMETHODIMP ShutdownObject() override { if (source_) source_->Shutdown(); source_.Reset(); return S_OK; }
    IFACEMETHODIMP DetachObject() override { source_.Reset(); return S_OK; }

#define FORWARD(name, parameters, arguments) IFACEMETHODIMP name parameters override { return attributes_->name arguments; }
    FORWARD(GetItem,(REFGUID k, PROPVARIANT* v),(k,v))
    FORWARD(GetItemType,(REFGUID k, MF_ATTRIBUTE_TYPE* v),(k,v))
    FORWARD(CompareItem,(REFGUID k, REFPROPVARIANT v, BOOL* r),(k,v,r))
    FORWARD(Compare,(IMFAttributes* a, MF_ATTRIBUTES_MATCH_TYPE m, BOOL* r),(a,m,r))
    FORWARD(GetUINT32,(REFGUID k, UINT32* v),(k,v))
    FORWARD(GetUINT64,(REFGUID k, UINT64* v),(k,v))
    FORWARD(GetDouble,(REFGUID k, double* v),(k,v))
    FORWARD(GetGUID,(REFGUID k, GUID* v),(k,v))
    FORWARD(GetStringLength,(REFGUID k, UINT32* v),(k,v))
    FORWARD(GetString,(REFGUID k, LPWSTR v, UINT32 n, UINT32* l),(k,v,n,l))
    FORWARD(GetAllocatedString,(REFGUID k, LPWSTR* v, UINT32* n),(k,v,n))
    FORWARD(GetBlobSize,(REFGUID k, UINT32* v),(k,v))
    FORWARD(GetBlob,(REFGUID k, UINT8* v, UINT32 n, UINT32* l),(k,v,n,l))
    FORWARD(GetAllocatedBlob,(REFGUID k, UINT8** v, UINT32* n),(k,v,n))
    FORWARD(GetUnknown,(REFGUID k, REFIID i, LPVOID* v),(k,i,v))
    FORWARD(SetItem,(REFGUID k, REFPROPVARIANT v),(k,v))
    FORWARD(DeleteItem,(REFGUID k),(k))
    FORWARD(DeleteAllItems,(),())
    FORWARD(SetUINT32,(REFGUID k, UINT32 v),(k,v))
    FORWARD(SetUINT64,(REFGUID k, UINT64 v),(k,v))
    FORWARD(SetDouble,(REFGUID k, double v),(k,v))
    FORWARD(SetGUID,(REFGUID k, REFGUID v),(k,v))
    FORWARD(SetString,(REFGUID k, LPCWSTR v),(k,v))
    FORWARD(SetBlob,(REFGUID k, const UINT8* v, UINT32 n),(k,v,n))
    FORWARD(SetUnknown,(REFGUID k, IUnknown* v),(k,v))
    FORWARD(LockStore,(),())
    FORWARD(UnlockStore,(),())
    FORWARD(GetCount,(UINT32* n),(n))
    FORWARD(GetItemByIndex,(UINT32 n, GUID* k, PROPVARIANT* v),(n,k,v))
    FORWARD(CopyAllItems,(IMFAttributes* a),(a))
#undef FORWARD

private:
    ComPtr<IMFAttributes> attributes_;
    ComPtr<CameraSource> source_;
};

class CameraFactory final : public RuntimeClass<Classic, IClassFactory> {
public:
    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID iid, void** result) override {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto activation = Make<CameraActivation>();
        if (!activation) return E_OUTOFMEMORY;
        CHECK(activation->Initialize());
        return activation.CopyTo(iid, result);
    }
    IFACEMETHODIMP LockServer(BOOL) override { return S_OK; }
};

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** value) {
    if (!value) return E_POINTER;
    *value = nullptr;
    if (clsid != CameraClsid) return CLASS_E_CLASSNOTAVAILABLE;
    auto factory = Make<CameraFactory>();
    return factory ? factory.CopyTo(iid, value) : E_OUTOFMEMORY;
}

STDAPI DllCanUnloadNow() { return S_FALSE; }
