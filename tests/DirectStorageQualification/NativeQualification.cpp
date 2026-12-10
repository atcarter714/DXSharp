// Compile against the pinned retail DirectStorage headers, not a reconstructed ABI.
#include <windows.h>
#include <d3d12.h>
#include <dstorage.h>
#include <wrl/client.h>
#include <array>
#include <chrono>
#include <cstddef>
#include <cstdio>
#include <fstream>
#include <filesystem>
#include <stdexcept>
#include <thread>
using Microsoft::WRL::ComPtr;

static void Check(HRESULT hr, const char* operation) {
    if (FAILED(hr)) {
        std::fprintf(stderr, "%s: HRESULT 0x%08lX\n", operation, static_cast<unsigned long>(hr));
        throw std::runtime_error(operation);
    }
}

template<class T> static void Interface(const char* name) {
    const GUID& g = __uuidof(T);
    std::printf("interface %s %08lX-%04X-%04X-%02X%02X-%02X%02X%02X%02X%02X%02X\n",
        name, static_cast<unsigned long>(g.Data1), g.Data2, g.Data3,
        g.Data4[0], g.Data4[1], g.Data4[2], g.Data4[3], g.Data4[4], g.Data4[5], g.Data4[6], g.Data4[7]);
}

#define TYPE(T) std::printf("type %s size=%zu align=%zu\n", #T, sizeof(T), alignof(T))
#define FIELD(T, F) std::printf("field %s.%s offset=%zu\n", #T, #F, offsetof(T, F))
#define STORAGE_INTERFACE(T) Interface<T>(#T)

static void Inventory() {
    STORAGE_INTERFACE(IDStorageFactory);
    STORAGE_INTERFACE(IDStorageFactory1);
    STORAGE_INTERFACE(IDStorageFile);
    STORAGE_INTERFACE(IDStorageQueue);
    STORAGE_INTERFACE(IDStorageQueue1);
    STORAGE_INTERFACE(IDStorageQueue2);
    STORAGE_INTERFACE(IDStorageQueue3);
    STORAGE_INTERFACE(IDStorageQueue4);
    STORAGE_INTERFACE(IDStorageStatusArray);
    STORAGE_INTERFACE(IDStorageCompressionCodec);
    STORAGE_INTERFACE(IDStorageCustomDecompressionQueue);
    STORAGE_INTERFACE(IDStorageCustomDecompressionQueue1);
    TYPE(DSTORAGE_QUEUE_DESC);
    TYPE(DSTORAGE_QUEUE_DESC1);
    TYPE(DSTORAGE_QUEUE_INFO);
    TYPE(DSTORAGE_QUEUE_INFO1);
    TYPE(DSTORAGE_REQUEST);
    TYPE(DSTORAGE_REQUEST_OPTIONS);
    TYPE(DSTORAGE_SOURCE);
    TYPE(DSTORAGE_DESTINATION);
    TYPE(DSTORAGE_CONFIGURATION);
    TYPE(DSTORAGE_CONFIGURATION1);
    TYPE(DSTORAGE_CONFIGURATION2);
    TYPE(DSTORAGE_ERROR_RECORD);
    FIELD(DSTORAGE_QUEUE_DESC, SourceType);
    FIELD(DSTORAGE_QUEUE_DESC, Capacity);
    FIELD(DSTORAGE_QUEUE_DESC, Priority);
    FIELD(DSTORAGE_QUEUE_DESC, Name);
    FIELD(DSTORAGE_QUEUE_DESC, Device);
    DSTORAGE_REQUEST_OPTIONS bits{};
    bits.CompressionFormat = static_cast<DSTORAGE_COMPRESSION_FORMAT>(0x12);
    bits.GaclTransformType = static_cast<DSTORAGE_GACL_SHUFFLE_TRANSFORM_TYPE>(0x34);
    bits.SourceType = DSTORAGE_REQUEST_SOURCE_MEMORY;
    bits.DestinationType = DSTORAGE_REQUEST_DESTINATION_BUFFER;
    const auto* bytes = reinterpret_cast<const unsigned char*>(&bits);
    for (size_t i = 0; i < sizeof(bits); ++i) {
        unsigned char expected = i == 0 ? 0x12 : i == 1 ? 0x34 : i == 8 ? 3 : 0;
        if (bytes[i] != expected) throw std::runtime_error("Request options ABI differs from managed projection");
    }
    if (offsetof(DSTORAGE_QUEUE_DESC, Capacity) != 8 ||
        offsetof(DSTORAGE_QUEUE_DESC, Priority) != 10 ||
        offsetof(DSTORAGE_QUEUE_DESC, Name) != 16 ||
        offsetof(DSTORAGE_QUEUE_DESC, Device) != 24)
        throw std::runtime_error("Queue descriptor ABI differs from managed projection");
    FIELD(DSTORAGE_REQUEST, Options);
    FIELD(DSTORAGE_REQUEST, Source);
    FIELD(DSTORAGE_REQUEST, Destination);
    FIELD(DSTORAGE_REQUEST, UncompressedSize);
    FIELD(DSTORAGE_REQUEST, CancellationTag);
    FIELD(DSTORAGE_REQUEST, Name);
    FIELD(DSTORAGE_QUEUE_DESC1, Capacity);
    FIELD(DSTORAGE_QUEUE_DESC1, Device);
    FIELD(DSTORAGE_QUEUE_DESC1, CompressionFormat);
    FIELD(DSTORAGE_QUEUE_DESC1, UsesGaclShuffleTransform);
}

static void Wait(IDStorageStatusArray* status) {
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(30);
    while (!status->IsComplete(0)) {
        if (std::chrono::steady_clock::now() >= deadline)
            throw std::runtime_error("DirectStorage completion timeout");
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    Check(status->GetHResult(0), "DirectStorage request");
}

int wmain(int argc, wchar_t** argv) {
    try {
        static_assert(sizeof(void*) == 8);
        Inventory();
        if (argc == 1) return 0;
        const std::filesystem::path input = argv[1];
        constexpr size_t Bytes = 65536;
        constexpr size_t Offset = 4096;
        std::array<unsigned char, Bytes + Offset> expected{};
        for (size_t i = 0; i < expected.size(); ++i)
            expected[i] = static_cast<unsigned char>((i * 73 + (i >> 8) * 11) & 255);
        {
            std::ofstream file(input, std::ios::binary | std::ios::trunc);
            file.write(reinterpret_cast<const char*>(expected.data()), expected.size());
            if (!file) throw std::runtime_error("Unable to write test input");
        }
        // Destination remains alive until the queue has closed, including exceptional paths.
        std::array<unsigned char, Bytes> actual{};
        ComPtr<IDStorageFactory> baseFactory;
        Check(DStorageGetFactory(IID_PPV_ARGS(&baseFactory)), "DStorageGetFactory(base)");
        ComPtr<IDStorageFactory1> factory;
        Check(DStorageGetFactory(IID_PPV_ARGS(&factory)), "DStorageGetFactory");
        ComPtr<IDStorageFile> file;
        Check(factory->OpenFile(input.c_str(), IID_PPV_ARGS(&file)), "OpenFile");
        ComPtr<IDStorageStatusArray> status;
        Check(factory->CreateStatusArray(1, "DXSharp qualification", IID_PPV_ARGS(&status)), "CreateStatusArray");
        DSTORAGE_QUEUE_DESC1 desc{};
        desc.SourceType = DSTORAGE_REQUEST_SOURCE_FILE;
        desc.Capacity = 128;
        desc.Priority = DSTORAGE_PRIORITY_NORMAL;
        desc.CompressionFormat = DSTORAGE_COMPRESSION_FORMAT_NONE;
        ComPtr<IDStorageQueue> queue;
        Check(factory->CreateQueue1(&desc, IID_PPV_ARGS(&queue)), "CreateQueue1");
        struct CloseQueue { IDStorageQueue* queue; ~CloseQueue() { queue->Close(); } } close{queue.Get()};
        DSTORAGE_REQUEST request{};
        request.Options.SourceType = DSTORAGE_REQUEST_SOURCE_FILE;
        request.Options.DestinationType = DSTORAGE_REQUEST_DESTINATION_MEMORY;
        request.Options.CompressionFormat = DSTORAGE_COMPRESSION_FORMAT_NONE;
        request.Source.File.Source = file.Get();
        request.Source.File.Offset = Offset;
        request.Source.File.Size = Bytes;
        request.Destination.Memory.Buffer = actual.data();
        request.Destination.Memory.Size = Bytes;
        request.UncompressedSize = Bytes;
        queue->EnqueueRequest(&request);
        queue->EnqueueStatus(status.Get(), 0);
        queue->Submit();
        Wait(status.Get());
        for (size_t i = 0; i < Bytes; ++i)
            if (actual[i] != expected[i + Offset]) throw std::runtime_error("DirectStorage byte mismatch");
        std::puts("PASS: DirectStorage 1.4 file-to-memory offset read and status completion.");
        return 0;
    } catch (const std::exception& error) {
        std::fprintf(stderr, "%s\n", error.what());
        return 1;
    }
}
