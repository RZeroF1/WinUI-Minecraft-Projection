#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <d3dcompiler.h>
#include <DirectXMath.h>
#include <wincodec.h>
#include <wrl/client.h>
#include <vector>
#include <algorithm>
#include <cstddef>
#include <cstring>
#include <cmath>
#include <memory>
#include <unordered_set>
#include <microsoft.ui.xaml.media.dxinterop.h>

using Microsoft::WRL::ComPtr;
using namespace DirectX;

struct Vertex
{
    float x, y, z;
    float nx, ny, nz;
    float u, v;
    unsigned color;
};
static_assert(sizeof(Vertex) == 36);

enum MeshMaterial
{
    Opaque = 0, Cutout = 1, Translucent = 2, OrderedCutout = 3, Additive = 4,
    EndPortal = 5, EndGateway = 6, BeamCore = 7, BeamGlow = 8
};

static bool IsPortal(int mode)
{
    return mode == EndPortal || mode == EndGateway;
}

static int DrawPass(int mode)
{
    switch (mode)
    {
    case EndPortal:
    case EndGateway:
    case BeamCore: return 0;
    case OrderedCutout: return 2;
    case Additive: return 3;
    case BeamGlow:
    case Translucent: return 4;
    default: return mode;
    }
}

struct BatchFrame
{
    int batchIndex;
    XMFLOAT4X4 transform;
    XMFLOAT2 uvOffset;
};
static_assert(sizeof(BatchFrame) == 76 && offsetof(BatchFrame, transform) == 4 && offsetof(BatchFrame, uvOffset) == 68);

struct BatchFrameEx
{
    BatchFrame frame;
    XMFLOAT2 uvScale;
};
static_assert(sizeof(BatchFrameEx) == 84 && offsetof(BatchFrameEx, uvScale) == 76);

struct DrawConstants
{
    XMFLOAT4X4 viewProjection;
    XMFLOAT4X4 transform;
    XMFLOAT4 materialClip;
    XMFLOAT4 frame;
    XMFLOAT2 viewport;
    XMFLOAT2 uvScale;
    XMFLOAT4 textureFrame;
};
static_assert(sizeof(DrawConstants) == 192);

struct TextureFrame
{
    int index;
    int durationTicks;
};
static_assert(sizeof(TextureFrame) == 8);

struct TextureAnimation
{
    struct Entry
    {
        double endTick;
        int index;
    };

    std::vector<Entry> frames;
    double evaluatedTicks = std::nan("");
    XMFLOAT4 sample{};
    int interpolation = 0;

    XMFLOAT4 Evaluate(double ticks)
    {
        ticks = std::floor(ticks);
        if (ticks != evaluatedTicks)
        {
            const auto duration = frames.back().endTick;
            auto phase = std::fmod(ticks, duration);
            if (phase < 0)
                phase += duration;
            auto current = std::upper_bound(frames.begin(), frames.end(), phase,
                [](double time, const Entry& entry) { return time < entry.endTick; });
            if (current == frames.end())
            {
                current = frames.begin();
                phase = 0;
            }
            auto next = current + 1;
            if (next == frames.end())
                next = frames.begin();
            const auto start = current == frames.begin() ? 0 : (current - 1)->endTick;
            const auto fraction = interpolation && next->index != current->index
                ? (float)((phase - start) / (current->endTick - start))
                : 0.0f;
            sample = { (float)current->index, (float)next->index, fraction, (float)interpolation };
            evaluatedTicks = ticks;
        }
        return sample;
    }
};

struct Mesh
{
    ComPtr<ID3D11Buffer> vertices;
    ComPtr<ID3D11Buffer> indices;
    ComPtr<ID3D11ShaderResourceView> texture;
    ComPtr<ID3D11ShaderResourceView> secondaryTexture;
    std::shared_ptr<TextureAnimation> textureAnimation;
    unsigned indexCount = 0;
    int mode = 0;
    unsigned long long bytes = 0;
    unsigned long long textureBytes = 0;
    unsigned long long secondaryTextureBytes = 0;
    XMFLOAT3 center{};
    XMFLOAT3 drawCenter{};
    XMFLOAT4X4 transform{};
    XMFLOAT2 uvOffset{};
    XMFLOAT2 uvScale{ 1, 1 };
    bool dynamic = false;
    bool useTransform = false;
};

struct DecodedTexture
{
    ComPtr<ID3D11ShaderResourceView> view;
    UINT width = 0;
    UINT height = 0;
    UINT layers = 1;
    bool hasTransparency = false;
    std::shared_ptr<TextureAnimation> animation;
};

struct Renderer
{
    ComPtr<ISwapChainPanelNative> panel;
    ComPtr<IVirtualSurfaceImageSourceNative> surface;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain1> swap;
    ComPtr<ID3D11Texture2D> colorBuffer;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11DepthStencilView> depth;
    ComPtr<ID3D11VertexShader> vertexShader;
    ComPtr<ID3D11PixelShader> pixelShader;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11Buffer> constant;
    ComPtr<ID3D11RasterizerState> rasterizer;
    ComPtr<ID3D11SamplerState> sampler;
    ComPtr<ID3D11SamplerState> filteredSampler;
    ComPtr<ID3D11SamplerState> wrapSampler;
    ComPtr<ID3D11BlendState> blend;
    ComPtr<ID3D11BlendState> additive;
    ComPtr<ID3D11DepthStencilState> noDepthWrite;
    ComPtr<ID3D11DepthStencilState> orderedCutoutDepth;
    std::vector<Mesh> meshes;
    std::vector<Mesh> sliceMeshes;
    unsigned long long meshBytes = 0;
    double ticks = 0;
    int clipAxis = -1;
    float clipMinimum = 0;
    float clipMaximum = 0;
    UINT width = 1;
    UINT height = 1;
    D3D_FEATURE_LEVEL feature{};
    float eye[3] = { 8, 8, 8 };
    float look[3] = { 0, 0, 0 };

    ~Renderer()
    {
        if (panel)
            panel->SetSwapChain(nullptr);
        if (surface)
            surface->SetDevice(nullptr);
        if (context)
        {
            context->ClearState();
            context->Flush();
        }
    }

    HRESULT Targets(UINT newWidth, UINT newHeight)
    {
        if (newWidth == 0 || newHeight == 0 ||
            newWidth > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION ||
            newHeight > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION)
            return E_INVALIDARG;
        context->OMSetRenderTargets(0, nullptr, nullptr);
        target.Reset();
        depth.Reset();
        colorBuffer.Reset();
        width = newWidth;
        height = newHeight;

        HRESULT hr;
        if (surface)
        {
            hr = surface->Resize((INT)width, (INT)height);
            if (FAILED(hr))
                return hr;
            D3D11_TEXTURE2D_DESC colorDesc{};
            colorDesc.Width = width;
            colorDesc.Height = height;
            colorDesc.MipLevels = 1;
            colorDesc.ArraySize = 1;
            colorDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            colorDesc.SampleDesc.Count = 1;
            colorDesc.BindFlags = D3D11_BIND_RENDER_TARGET;
            hr = device->CreateTexture2D(&colorDesc, nullptr, &colorBuffer);
        }
        else
        {
            hr = swap->ResizeBuffers(2, width, height, DXGI_FORMAT_B8G8R8A8_UNORM, 0);
            if (FAILED(hr))
                return hr;
            hr = swap->GetBuffer(0, IID_PPV_ARGS(&colorBuffer));
        }
        if (FAILED(hr))
            return hr;
        hr = device->CreateRenderTargetView(colorBuffer.Get(), nullptr, &target);
        if (FAILED(hr))
            return hr;

        D3D11_TEXTURE2D_DESC depthDesc{};
        depthDesc.Width = width;
        depthDesc.Height = height;
        depthDesc.MipLevels = 1;
        depthDesc.ArraySize = 1;
        depthDesc.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
        depthDesc.SampleDesc.Count = 1;
        depthDesc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        ComPtr<ID3D11Texture2D> depthTexture;
        hr = device->CreateTexture2D(&depthDesc, nullptr, &depthTexture);
        if (FAILED(hr))
            return hr;
        return device->CreateDepthStencilView(depthTexture.Get(), nullptr, &depth);
    }

    HRESULT Init(IUnknown* unknown, UINT initialWidth, UINT initialHeight)
    {
        if (unknown == nullptr)
            return E_INVALIDARG;
        HRESULT hr = unknown->QueryInterface(IID_PPV_ARGS(&surface));
        if (FAILED(hr))
            hr = unknown->QueryInterface(IID_PPV_ARGS(&panel));
        if (FAILED(hr))
            return hr;

        UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        hr = D3D11CreateDevice(
            nullptr,
            D3D_DRIVER_TYPE_HARDWARE,
            nullptr,
            flags,
            nullptr,
            0,
            D3D11_SDK_VERSION,
            &device,
            &feature,
            &context);
        if (FAILED(hr))
            return hr;

        ComPtr<IDXGIDevice> dxgiDevice;
        hr = device.As(&dxgiDevice);
        if (FAILED(hr))
            return hr;
        if (surface)
        {
            hr = surface->SetDevice(dxgiDevice.Get());
        }
        else
        {
            ComPtr<IDXGIAdapter> adapter;
            ComPtr<IDXGIFactory2> factory;
            hr = dxgiDevice->GetAdapter(&adapter);
            if (FAILED(hr))
                return hr;
            hr = adapter->GetParent(IID_PPV_ARGS(&factory));
            if (FAILED(hr))
                return hr;
            DXGI_SWAP_CHAIN_DESC1 swapDesc{};
            swapDesc.Width = initialWidth;
            swapDesc.Height = initialHeight;
            swapDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            swapDesc.SampleDesc.Count = 1;
            swapDesc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
            swapDesc.BufferCount = 2;
            swapDesc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
            swapDesc.Scaling = DXGI_SCALING_STRETCH;
            swapDesc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
            hr = factory->CreateSwapChainForComposition(
                device.Get(), &swapDesc, nullptr, &swap);
        }
        if (FAILED(hr))
            return hr;
        hr = Targets(initialWidth, initialHeight);
        if (FAILED(hr))
            return hr;

        const char* shader = R"(
cbuffer Camera : register(b0) {
    row_major float4x4 vp;
    row_major float4x4 transform;
    float4 params;
    float4 frame;
    float2 viewport;
    float2 uvScale;
    float4 textureFrame;
};
Texture2D tex : register(t0);
Texture2D secondaryTex : register(t1);
Texture2DArray animatedTex : register(t2);
SamplerState pointSampler : register(s0);
SamplerState filteredSampler : register(s1);
SamplerState wrapSampler : register(s2);
static const float3 portalColors[16] = {
    float3(0.022087, 0.098399, 0.110818),
    float3(0.011892, 0.095924, 0.089485),
    float3(0.027636, 0.101689, 0.100326),
    float3(0.046564, 0.109883, 0.114838),
    float3(0.064901, 0.117696, 0.097189),
    float3(0.063761, 0.086895, 0.123646),
    float3(0.084817, 0.111994, 0.166380),
    float3(0.097489, 0.154120, 0.091064),
    float3(0.106152, 0.131144, 0.195191),
    float3(0.097721, 0.110188, 0.187229),
    float3(0.133516, 0.138278, 0.148582),
    float3(0.070006, 0.243332, 0.235792),
    float3(0.196766, 0.142899, 0.214696),
    float3(0.047281, 0.315338, 0.321970),
    float3(0.204675, 0.390010, 0.302066),
    float3(0.080955, 0.314821, 0.661491)
};
struct In {
    float3 position : POSITION;
    float3 normal : NORMAL;
    float2 uv : TEXCOORD;
    float4 color : COLOR;
};
struct Out {
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD;
    float4 color : COLOR;
    float2 clipDistances : TEXCOORD1;
};
Out VS(In input) {
    Out output;
    float4 world = float4(input.position, 1);
    if (frame.w != 0)
        world = mul(world, transform);
    output.clipDistances = float2(1, 1);
    if (params.y > -0.5) {
        float coordinate = params.y < 0.5 ? world.x :
            params.y < 1.5 ? world.y : world.z;
        output.clipDistances = float2(coordinate - params.z, params.w - coordinate);
    }
    output.position = mul(world, vp);
    output.uv = input.uv * uvScale + frame.xy;
    output.color = input.color;
    return output;
}
float3 PortalLayer(float2 projected, int index) {
    float layer = index + 1.0;
    float angle = radians((layer * layer * 4321.0 + layer * 9.0) * 2.0);
    float sine, cosine;
    sincos(angle, sine, cosine);
    float2 rotated = float2(cosine * projected.x - sine * projected.y,
                            sine * projected.x + cosine * projected.y);
    float2 offset = float2(17.0 / layer, (2.0 + layer / 1.5) * (frame.z * 1.5));
    float2 uv = (rotated * ((4.5 - layer / 4.0) * 2.0) + offset) * 0.5 + 0.25;
    return secondaryTex.SampleLevel(wrapSampler, uv, 0).rgb * portalColors[index];
}
float4 SampleAnimation(float2 uv, float frameIndex, bool beam, bool pointSample) {
    float3 address = float3(uv, frameIndex);
    if (beam)
        return animatedTex.SampleLevel(wrapSampler, address, 0);
    return pointSample ? animatedTex.SampleLevel(pointSampler, address, 0)
                       : animatedTex.Sample(filteredSampler, address);
}
float4 PS(Out input) : SV_TARGET {
    clip(input.clipDistances);
    if (params.x == 5 || params.x == 6) {
        uint skyWidth, skyHeight;
        tex.GetDimensions(skyWidth, skyHeight);
        uint2 targetSize = (uint2)viewport;
        uint2 screenPixel2 = (uint2)input.position.xy * 2 + 1;
        screenPixel2.y = targetSize.y * 2 - screenPixel2.y;
        uint2 skyPixel = screenPixel2 * uint2(skyWidth, skyHeight) / (targetSize * 2);
        float2 projected = input.position.xy / viewport;
        projected.y = 1.0 - projected.y;
        float3 color = tex.Load(int3(skyPixel, 0)).rgb * portalColors[0];
        [unroll]
        for (int index = 0; index < 15; ++index)
            color += PortalLayer(projected, index);
        if (params.x == 6)
            color += PortalLayer(projected, 15);
        return float4(color, 1);
    }
    uint tw, th;
    bool animated = textureFrame.x >= 0;
    bool beam = params.x == 7 || params.x == 8;
    if (animated) {
        uint layers;
        animatedTex.GetDimensions(tw, th, layers);
    } else {
        tex.GetDimensions(tw, th);
    }
    float footprint = max(length(ddx(input.uv) * float2(tw, th)), length(ddy(input.uv) * float2(tw, th)));
    bool cutout = params.x == 1 || params.x == 3;
    bool pointSample = cutout || footprint <= 1;
    float4 sampleColor;
    if (animated) {
        sampleColor = SampleAnimation(input.uv, textureFrame.x, beam, pointSample);
        if (textureFrame.z > 0) {
            float4 next = SampleAnimation(input.uv, textureFrame.y, beam, pointSample);
            float4 interpolated = lerp(sampleColor, next, textureFrame.z);
            if (textureFrame.w == 2)
                interpolated.a = sampleColor.a;
            sampleColor = interpolated;
        }
    } else {
        sampleColor = beam ? tex.SampleLevel(wrapSampler, input.uv, 0) :
            (pointSample ? tex.SampleLevel(pointSampler, input.uv, 0) : tex.Sample(filteredSampler, input.uv));
    }
    float4 color = sampleColor * input.color;
    if (cutout)
        clip(color.a - 0.1);

    return color;
}
)";
        ComPtr<ID3DBlob> vertexBytecode;
        ComPtr<ID3DBlob> pixelBytecode;
        ComPtr<ID3DBlob> errors;
        hr = D3DCompile(
            shader, strlen(shader), nullptr, nullptr, nullptr,
            "VS", "vs_5_0", 0, 0, &vertexBytecode, &errors);
        if (FAILED(hr))
            return hr;
        hr = D3DCompile(
            shader, strlen(shader), nullptr, nullptr, nullptr,
            "PS", "ps_5_0", 0, 0, &pixelBytecode, &errors);
        if (FAILED(hr))
            return hr;
        hr = device->CreateVertexShader(
            vertexBytecode->GetBufferPointer(),
            vertexBytecode->GetBufferSize(),
            nullptr,
            &vertexShader);
        if (FAILED(hr))
            return hr;
        hr = device->CreatePixelShader(
            pixelBytecode->GetBufferPointer(),
            pixelBytecode->GetBufferSize(),
            nullptr,
            &pixelShader);
        if (FAILED(hr))
            return hr;

        D3D11_INPUT_ELEMENT_DESC elements[] = {
            { "POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0,
                D3D11_INPUT_PER_VERTEX_DATA, 0 },
            { "NORMAL", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 12,
                D3D11_INPUT_PER_VERTEX_DATA, 0 },
            { "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 24,
                D3D11_INPUT_PER_VERTEX_DATA, 0 },
            { "COLOR", 0, DXGI_FORMAT_R8G8B8A8_UNORM, 0, 32,
                D3D11_INPUT_PER_VERTEX_DATA, 0 }
        };
        hr = device->CreateInputLayout(
            elements, ARRAYSIZE(elements),
            vertexBytecode->GetBufferPointer(),
            vertexBytecode->GetBufferSize(),
            &layout);
        if (FAILED(hr))
            return hr;

        D3D11_BUFFER_DESC constantDesc{};
        constantDesc.ByteWidth = sizeof(DrawConstants);
        constantDesc.Usage = D3D11_USAGE_DEFAULT;
        constantDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        hr = device->CreateBuffer(&constantDesc, nullptr, &constant);
        if (FAILED(hr))
            return hr;

        D3D11_RASTERIZER_DESC rasterDesc{};
        rasterDesc.FillMode = D3D11_FILL_SOLID;
        rasterDesc.CullMode = D3D11_CULL_BACK;
        rasterDesc.DepthClipEnable = TRUE;
        hr = device->CreateRasterizerState(&rasterDesc, &rasterizer);
        if (FAILED(hr))
            return hr;

        D3D11_SAMPLER_DESC samplerDesc{};
        samplerDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
        samplerDesc.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
        samplerDesc.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
        samplerDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        samplerDesc.MaxLOD = D3D11_FLOAT32_MAX;
        hr = device->CreateSamplerState(&samplerDesc, &sampler);
        if (FAILED(hr))
            return hr;

        auto wrapSamplerDesc = samplerDesc;
        wrapSamplerDesc.AddressU = D3D11_TEXTURE_ADDRESS_WRAP;
        wrapSamplerDesc.AddressV = D3D11_TEXTURE_ADDRESS_WRAP;
        hr = device->CreateSamplerState(&wrapSamplerDesc, &wrapSampler);
        if (FAILED(hr))
            return hr;

        samplerDesc.Filter = D3D11_FILTER_ANISOTROPIC;
        samplerDesc.MaxAnisotropy = 8;
        hr = device->CreateSamplerState(&samplerDesc, &filteredSampler);
        if (FAILED(hr)) return hr;

        D3D11_BLEND_DESC blendDesc{};
        auto& targetBlend = blendDesc.RenderTarget[0];
        targetBlend.BlendEnable = TRUE;
        targetBlend.SrcBlend = D3D11_BLEND_SRC_ALPHA;
        targetBlend.DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
        targetBlend.BlendOp = D3D11_BLEND_OP_ADD;
        targetBlend.SrcBlendAlpha = D3D11_BLEND_ONE;
        targetBlend.DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA;
        targetBlend.BlendOpAlpha = D3D11_BLEND_OP_ADD;
        targetBlend.RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        hr = device->CreateBlendState(&blendDesc, &blend);
        if (FAILED(hr))
            return hr;
        targetBlend.DestBlend = D3D11_BLEND_ONE;
        hr = device->CreateBlendState(&blendDesc, &additive);
        if (FAILED(hr)) return hr;

        D3D11_DEPTH_STENCIL_DESC depthDesc{};
        depthDesc.DepthEnable = TRUE;
        depthDesc.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
        depthDesc.DepthFunc = D3D11_COMPARISON_LESS_EQUAL;
        hr = device->CreateDepthStencilState(&depthDesc, &noDepthWrite);
        if (FAILED(hr))
            return hr;
        depthDesc.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
        hr = device->CreateDepthStencilState(&depthDesc, &orderedCutoutDepth);
        if (FAILED(hr)) return hr;

        return panel ? panel->SetSwapChain(swap.Get()) : S_OK;
    }

    HRESULT PresentSurface()
    {
        // WinUI can sample this XAML surface for Acrylic; SwapChainPanel is
        // composed separately. Keep frame transfer on the GPU, without readback.
        ComPtr<IDXGISurface> drawingSurface;
        POINT offset{};
        RECT update{ 0, 0, (LONG)width, (LONG)height };
        HRESULT hr = surface->BeginDraw(update, &drawingSurface, &offset);
        if (FAILED(hr))
            return hr;
        {
            ComPtr<IDXGISurface2> drawingSurface2;
            ComPtr<ID3D11Texture2D> destination;
            UINT subresource = 0;
            hr = drawingSurface.As(&drawingSurface2);
            if (SUCCEEDED(hr))
                hr = drawingSurface2->GetResource(IID_PPV_ARGS(&destination), &subresource);
            if (SUCCEEDED(hr))
            {
                context->OMSetRenderTargets(0, nullptr, nullptr);
                D3D11_BOX source{ 0, 0, 0, width, height, 1 };
                context->CopySubresourceRegion(destination.Get(), subresource,
                    offset.x, offset.y, 0, colorBuffer.Get(), 0, &source);
            }
        }
        drawingSurface.Reset();
        // Every successful BeginDraw is paired, including a failed surface query.
        HRESULT endResult = surface->EndDraw();
        return FAILED(hr) ? hr : endResult;
    }

    HRESULT Draw(bool present)
    {
        if (!target || !depth || width == 0 || height == 0)
            return E_FAIL;

        float clear[] = { 0.035f, 0.045f, 0.065f, 1.0f };
        context->ClearRenderTargetView(target.Get(), clear);
        context->ClearDepthStencilView(depth.Get(), D3D11_CLEAR_DEPTH, 1, 0);
        ID3D11RenderTargetView* renderTarget = target.Get();
        context->OMSetRenderTargets(1, &renderTarget, depth.Get());

        D3D11_VIEWPORT viewport{ 0, 0, (float)width, (float)height, 0, 1 };
        context->RSSetViewports(1, &viewport);
        context->RSSetState(rasterizer.Get());

        auto eyeVector = XMVectorSet(eye[0], eye[1], eye[2], 1);
        auto lookVector = XMVectorSet(look[0], look[1], look[2], 1);
        auto view = XMMatrixLookAtLH(eyeVector, lookVector, XMVectorSet(0, 1, 0, 0));
        auto projection = XMMatrixPerspectiveFovLH(
            XM_PIDIV4, (float)width / (float)height, 0.01f, 100000.0f);
        DrawConstants constants{};
        XMStoreFloat4x4(&constants.viewProjection, view * projection);
        constants.viewport = { (float)width, (float)height };
        const auto gameTime = (float)(std::fmod(ticks, 24000.0) / 24000.0);

        context->IASetInputLayout(layout.Get());
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vertexShader.Get(), nullptr, 0);
        context->PSSetShader(pixelShader.Get(), nullptr, 0);
        ID3D11Buffer* constantBuffer = constant.Get();
        context->VSSetConstantBuffers(0, 1, &constantBuffer);
        context->PSSetConstantBuffers(0, 1, &constantBuffer);
        ID3D11SamplerState* samplers[] = { sampler.Get(), filteredSampler.Get(), wrapSampler.Get() };
        context->PSSetSamplers(0, ARRAYSIZE(samplers), samplers);

        std::vector<Mesh*> ordered;
        ordered.reserve(meshes.size() + sliceMeshes.size());
        for (auto& mesh : meshes)
            ordered.push_back(&mesh);
        for (auto& mesh : sliceMeshes)
            ordered.push_back(&mesh);
        auto distance = [&](const Mesh* mesh)
        {
            const float deltaX = mesh->drawCenter.x - eye[0];
            const float deltaY = mesh->drawCenter.y - eye[1];
            const float deltaZ = mesh->drawCenter.z - eye[2];
            return deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ;
        };
        std::stable_sort(ordered.begin(), ordered.end(), [&](Mesh* left, Mesh* right)
        {
            const auto leftPass = DrawPass(left->mode);
            const auto rightPass = DrawPass(right->mode);
            if (leftPass != rightPass)
                return leftPass < rightPass;
            return leftPass == DrawPass(Translucent) && distance(left) > distance(right);
        });

        for (auto* mesh : ordered)
        {
            const bool translucent = DrawPass(mesh->mode) == DrawPass(Translucent);
            auto blendState = translucent ? blend.Get() : mesh->mode == Additive ? additive.Get() : nullptr;
            auto depthState = mesh->mode == OrderedCutout || IsPortal(mesh->mode) || mesh->mode == BeamCore
                ? orderedCutoutDepth.Get()
                : nullptr;
            if (translucent || mesh->mode == Additive)
                depthState = noDepthWrite.Get();
            context->OMSetBlendState(blendState, nullptr, 0xffffffff);
            context->OMSetDepthStencilState(depthState, 0);
            constants.materialClip = { (float)mesh->mode, (float)clipAxis, clipMinimum, clipMaximum };
            constants.transform = mesh->transform;
            constants.frame = { mesh->uvOffset.x, mesh->uvOffset.y, gameTime, mesh->useTransform ? 1.0f : 0.0f };
            constants.uvScale = mesh->uvScale;
            constants.textureFrame = mesh->textureAnimation ? mesh->textureAnimation->Evaluate(ticks) : XMFLOAT4{ -1, 0, 0, 0 };
            context->UpdateSubresource(constant.Get(), 0, nullptr, &constants, 0, 0);

            ID3D11Buffer* vertexBuffer = mesh->vertices.Get();
            UINT stride = sizeof(Vertex);
            UINT offset = 0;
            context->IASetVertexBuffers(0, 1, &vertexBuffer, &stride, &offset);
            context->IASetIndexBuffer(mesh->indices.Get(), DXGI_FORMAT_R32_UINT, 0);
            ID3D11ShaderResourceView* textures[] = {
                mesh->textureAnimation ? nullptr : mesh->texture.Get(),
                mesh->secondaryTexture.Get(),
                mesh->textureAnimation ? mesh->texture.Get() : nullptr
            };
            context->PSSetShaderResources(0, ARRAYSIZE(textures), textures);
            context->DrawIndexed(mesh->indexCount, 0, 0);
        }
        if (!present)
            return S_OK;
        return surface ? PresentSurface() : swap->Present(1, 0);
    }
};

#define API extern "C" __declspec(dllexport)

API int __cdecl renderer_create(
    void* panel, unsigned width, unsigned height, void** result)
{
    if (result == nullptr)
        return E_INVALIDARG;
    auto renderer = new Renderer();
    HRESULT hr = renderer->Init((IUnknown*)panel, width, height);
    if (FAILED(hr))
    {
        delete renderer;
        *result = nullptr;
        return hr;
    }
    *result = renderer;
    return S_OK;
}

API void __cdecl renderer_destroy(Renderer* renderer)
{
    delete renderer;
}

API int __cdecl renderer_resize(Renderer* renderer, unsigned width, unsigned height)
{
    return renderer == nullptr ? E_INVALIDARG : renderer->Targets(width, height);
}

API int __cdecl renderer_clear(Renderer* renderer)
{
    if (renderer == nullptr)
        return E_INVALIDARG;
    renderer->context->ClearState();
    renderer->meshes.clear();
    renderer->sliceMeshes.clear();
    renderer->meshBytes = 0;
    renderer->ticks = 0;
    return S_OK;
}

API int __cdecl renderer_clear_slice(Renderer* renderer)
{
    if (renderer == nullptr)
        return E_INVALIDARG;
    renderer->context->ClearState();
    for (const auto& mesh : renderer->sliceMeshes)
        renderer->meshBytes -= mesh.bytes;
    renderer->sliceMeshes.clear();
    return S_OK;
}

API int __cdecl renderer_clip(
    Renderer* renderer,
    int axis,
    float minimum,
    float maximum)
{
    if (renderer == nullptr)
        return E_INVALIDARG;
    renderer->clipAxis = axis;
    renderer->clipMinimum = minimum;
    renderer->clipMaximum = maximum;
    return S_OK;
}

static unsigned long long TextureBytes(const DecodedTexture* texture)
{
    unsigned long long bytes = 0;
    for (UINT width = texture->width, height = texture->height;;)
    {
        bytes += static_cast<unsigned long long>(width) * height * 4;
        if (width == 1 && height == 1)
            return bytes * texture->layers;
        width = std::max(1u, width / 2);
        height = std::max(1u, height / 2);
    }
}

API int __cdecl renderer_mesh_ex(
    Renderer* renderer,
    const Vertex* vertices,
    unsigned vertexCount,
    const unsigned* indices,
    unsigned indexCount,
    DecodedTexture* decodedTexture,
    DecodedTexture* secondaryTexture,
    int mode,
    int slice,
    int dynamic) try
{
    if (renderer == nullptr || vertices == nullptr || indices == nullptr ||
        decodedTexture == nullptr || !decodedTexture->view || vertexCount == 0 || indexCount == 0 ||
        vertexCount > 10000000 || indexCount > 30000000 ||
        mode < Opaque || mode > BeamGlow || (slice && dynamic) ||
        IsPortal(mode) != (secondaryTexture != nullptr) ||
        (secondaryTexture && (!secondaryTexture->view || secondaryTexture->animation || decodedTexture->animation)))
        return E_INVALIDARG;
    for (unsigned i = 0; i < indexCount; ++i)
        if (indices[i] >= vertexCount)
            return E_INVALIDARG;

    Mesh mesh;
    mesh.indexCount = indexCount;
    mesh.mode = mode;
    mesh.dynamic = dynamic != 0;
    for (unsigned i = 0; i < vertexCount; ++i)
    {
        mesh.center.x += vertices[i].x / vertexCount;
        mesh.center.y += vertices[i].y / vertexCount;
        mesh.center.z += vertices[i].z / vertexCount;
    }
    mesh.drawCenter = mesh.center;

    D3D11_BUFFER_DESC vertexDesc{};
    vertexDesc.ByteWidth = vertexCount * sizeof(Vertex);
    vertexDesc.Usage = D3D11_USAGE_IMMUTABLE;
    vertexDesc.BindFlags = D3D11_BIND_VERTEX_BUFFER;
    D3D11_SUBRESOURCE_DATA vertexData{};
    vertexData.pSysMem = vertices;
    HRESULT hr = renderer->device->CreateBuffer(
        &vertexDesc, &vertexData, &mesh.vertices);
    if (FAILED(hr))
        return hr;

    D3D11_BUFFER_DESC indexDesc{};
    indexDesc.ByteWidth = indexCount * sizeof(unsigned);
    indexDesc.Usage = D3D11_USAGE_IMMUTABLE;
    indexDesc.BindFlags = D3D11_BIND_INDEX_BUFFER;
    D3D11_SUBRESOURCE_DATA indexData{};
    indexData.pSysMem = indices;
    hr = renderer->device->CreateBuffer(
        &indexDesc, &indexData, &mesh.indices);
    if (FAILED(hr))
        return hr;

    mesh.texture = decodedTexture->view;
    mesh.textureAnimation = decodedTexture->animation;
    mesh.textureBytes = TextureBytes(decodedTexture);
    if (secondaryTexture)
    {
        mesh.secondaryTexture = secondaryTexture->view;
        mesh.secondaryTextureBytes = TextureBytes(secondaryTexture);
    }

    mesh.bytes =
        static_cast<unsigned long long>(vertexDesc.ByteWidth) +
        static_cast<unsigned long long>(indexDesc.ByteWidth);
    const auto meshBytes = mesh.bytes;
    (slice ? renderer->sliceMeshes : renderer->meshes).push_back(std::move(mesh));
    renderer->meshBytes += meshBytes;
    return S_OK;
}
catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }

API int __cdecl renderer_mesh(
    Renderer* renderer,
    const Vertex* vertices,
    unsigned vertexCount,
    const unsigned* indices,
    unsigned indexCount,
    DecodedTexture* decodedTexture,
    int mode,
    int slice)
{
    return renderer_mesh_ex(renderer, vertices, vertexCount, indices, indexCount, decodedTexture, nullptr, mode, slice, 0);
}

static HRESULT ApplyFrame(
    Renderer* renderer,
    const BatchFrame* frames,
    const BatchFrameEx* extendedFrames,
    unsigned frameCount,
    double ticks,
    volatile LONG* cancelled) try
{
    if (!renderer || !std::isfinite(ticks) || (frameCount && !frames && !extendedFrames) ||
        frameCount > renderer->meshes.size())
        return E_INVALIDARG;

    struct PreparedFrame
    {
        const BatchFrame* update;
        XMFLOAT3 drawCenter;
        XMFLOAT2 uvScale;
        bool useTransform;
    };
    std::vector<PreparedFrame> prepared;
    prepared.reserve(frameCount);
    for (unsigned index = 0; index < frameCount; ++index)
    {
        const auto& frame = extendedFrames ? extendedFrames[index].frame : frames[index];
        const auto uvScale = extendedFrames ? extendedFrames[index].uvScale : XMFLOAT2{ 1, 1 };
        if (frame.batchIndex < 0 || (size_t)frame.batchIndex >= renderer->meshes.size())
            return E_INVALIDARG;
        const auto& mesh = renderer->meshes[frame.batchIndex];
        const auto& transform = frame.transform;
        if (!mesh.dynamic || transform._14 != 0 || transform._24 != 0 || transform._34 != 0 ||
            transform._44 != 1 || !std::isfinite(frame.uvOffset.x) || !std::isfinite(frame.uvOffset.y) ||
            !std::isfinite(uvScale.x) || !std::isfinite(uvScale.y))
            return E_INVALIDARG;
        for (const auto& row : transform.m)
            for (const auto value : row)
                if (!std::isfinite(value))
                    return E_INVALIDARG;

        const auto matrix = XMLoadFloat4x4(&transform);
        PreparedFrame update{ &frame, {}, uvScale, !XMMatrixIsIdentity(matrix) };
        XMStoreFloat3(&update.drawCenter, XMVector3Transform(XMLoadFloat3(&mesh.center), matrix));
        if (!std::isfinite(update.drawCenter.x) || !std::isfinite(update.drawCenter.y) || !std::isfinite(update.drawCenter.z))
            return E_INVALIDARG;
        prepared.push_back(update);
    }

    std::sort(prepared.begin(), prepared.end(), [](const auto& left, const auto& right)
    {
        return left.update->batchIndex < right.update->batchIndex;
    });
    for (size_t index = 1; index < prepared.size(); ++index)
        if (prepared[index - 1].update->batchIndex == prepared[index].update->batchIndex)
            return E_INVALIDARG;

    HRESULT status = renderer->device->GetDeviceRemovedReason();
    if (FAILED(status))
        return status;
    if (cancelled && InterlockedCompareExchange(cancelled, 0, 0) != 0)
        return HRESULT_FROM_WIN32(ERROR_CANCELLED);

    for (const auto& update : prepared)
    {
        auto& mesh = renderer->meshes[update.update->batchIndex];
        mesh.transform = update.update->transform;
        mesh.uvOffset = update.update->uvOffset;
        mesh.uvScale = update.uvScale;
        mesh.drawCenter = update.drawCenter;
        mesh.useTransform = update.useTransform;
    }
    renderer->ticks = ticks;
    return S_OK;
}
catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }

API int __cdecl renderer_apply_frame(
    Renderer* renderer, const BatchFrame* frames, unsigned frameCount, double ticks, volatile LONG* cancelled)
{
    return ApplyFrame(renderer, frames, nullptr, frameCount, ticks, cancelled);
}

API int __cdecl renderer_apply_frame_ex(
    Renderer* renderer, const BatchFrameEx* frames, unsigned frameCount, double ticks, volatile LONG* cancelled)
{
    return ApplyFrame(renderer, nullptr, frames, frameCount, ticks, cancelled);
}

struct ImageComScope {
    HRESULT result = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    ~ImageComScope() { if (SUCCEEDED(result)) CoUninitialize(); }
};
static HRESULT DecodeImage(const unsigned char* png, unsigned pngSize, UINT& width, UINT& height, std::vector<BYTE>& pixels)
{
    ImageComScope com;
    if (!png || !pngSize || pngSize > 64 * 1024 * 1024) return E_INVALIDARG;
    ComPtr<IWICImagingFactory> factory;
    HRESULT hr = CoCreateInstance(
        CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(&factory));
    if (FAILED(hr))
        return hr;

    ComPtr<IWICStream> stream;
    hr = factory->CreateStream(&stream);
    if (FAILED(hr))
        return hr;
    hr = stream->InitializeFromMemory(
        const_cast<BYTE*>(png), static_cast<DWORD>(pngSize));
    if (FAILED(hr))
        return hr;

    ComPtr<IWICBitmapDecoder> decoder;
    hr = factory->CreateDecoderFromStream(
        stream.Get(), nullptr, WICDecodeMetadataCacheOnLoad, &decoder);
    if (FAILED(hr))
        return hr;
    ComPtr<IWICBitmapFrameDecode> frame;
    hr = decoder->GetFrame(0, &frame);
    if (FAILED(hr))
        return hr;
    hr = frame->GetSize(&width, &height);
    if (FAILED(hr) || width == 0 || height == 0 || width > 16384 || height > 16384 || (uint64_t)width * height > 16777216)
        return FAILED(hr) ? hr : E_INVALIDARG;

    WICPixelFormatGUID sourceFormat{};
    hr = frame->GetPixelFormat(&sourceFormat);
    if (FAILED(hr))
        return hr;
    WICPixelFormatGUID rgbaFormat = GUID_WICPixelFormat32bppRGBA;
    ComPtr<IWICBitmapSource> source;
    if (IsEqualGUID(sourceFormat, rgbaFormat))
        hr = frame.As(&source);
    else
    {
        ComPtr<IWICFormatConverter> converter;
        hr = factory->CreateFormatConverter(&converter);
        if (SUCCEEDED(hr))
            hr = converter->Initialize(
                frame.Get(), rgbaFormat, WICBitmapDitherTypeNone, nullptr,
                0.0, WICBitmapPaletteTypeCustom);
        if (SUCCEEDED(hr))
            hr = converter.As(&source);
    }
    if (FAILED(hr))
        return hr;

    const UINT stride = width * 4;
    const UINT bufferSize = stride * height;
    pixels.resize(bufferSize);
    hr = source->CopyPixels(nullptr, stride, bufferSize, pixels.data());
    if (FAILED(hr))
        return hr;

    return S_OK;
}
API int __cdecl renderer_image_decode(const unsigned char* png, unsigned size, void** result, UINT* width, UINT* height)
{
    if (!result || !width || !height) return E_INVALIDARG;
    *result = nullptr;
    *width = *height = 0;
    try {
        std::vector<BYTE> rgba;
        HRESULT hr = DecodeImage(png, size, *width, *height, rgba);
        if (FAILED(hr)) return hr;
        for (size_t i = 0; i < rgba.size(); i += 4) std::swap(rgba[i], rgba[i + 2]);
        auto copy = CoTaskMemAlloc(rgba.size());
        if (!copy) return E_OUTOFMEMORY;
        memcpy(copy, rgba.data(), rgba.size());
        *result = copy;
        return S_OK;
    } catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }
}
API void __cdecl renderer_image_free(void* pixels) { CoTaskMemFree(pixels); }

API int __cdecl renderer_texture_create(
    Renderer* renderer,
    const unsigned char* png,
    unsigned pngSize,
    DecodedTexture** result,
    int* hasTransparency) try
{
    if (renderer == nullptr || result == nullptr || hasTransparency == nullptr ||
        png == nullptr || pngSize == 0 || pngSize > 64 * 1024 * 1024)
        return E_INVALIDARG;
    *result = nullptr;
    *hasTransparency = 0;

    UINT width = 0, height = 0;
    std::vector<BYTE> pixels;
    HRESULT hr = DecodeImage(png, pngSize, width, height, pixels);
    if (FAILED(hr)) return hr;
    const UINT stride = width * 4;
    bool transparent = false;
    for (size_t index = 3; index < pixels.size(); index += 4)
    {
        if (pixels[index] != 255)
        {
            transparent = true;
            break;
        }
    }

    D3D11_TEXTURE2D_DESC textureDesc{};
    textureDesc.Width = width;
    textureDesc.Height = height;
    textureDesc.MipLevels = 0;
    textureDesc.MiscFlags = D3D11_RESOURCE_MISC_GENERATE_MIPS;
    textureDesc.ArraySize = 1;
    textureDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    textureDesc.SampleDesc.Count = 1;
    textureDesc.Usage = D3D11_USAGE_DEFAULT;
    textureDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
    ComPtr<ID3D11Texture2D> texture;
    hr = renderer->device->CreateTexture2D(&textureDesc, nullptr, &texture);
    if (FAILED(hr))
        return hr;

    renderer->context->UpdateSubresource(texture.Get(), 0, nullptr, pixels.data(), stride, 0);
    auto decoded = new DecodedTexture();
    decoded->width = width;
    decoded->height = height;
    decoded->hasTransparency = transparent;
    hr = renderer->device->CreateShaderResourceView(
        texture.Get(), nullptr, &decoded->view);
    if (FAILED(hr))
    {
        delete decoded;
        return hr;
    }
    renderer->context->GenerateMips(decoded->view.Get());
    *hasTransparency = transparent ? 1 : 0;
    *result = decoded;
    return S_OK;
}
catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }

API int __cdecl renderer_texture_create_animation(
    Renderer* renderer,
    const unsigned char* png,
    unsigned pngSize,
    unsigned frameWidth,
    unsigned frameHeight,
    const TextureFrame* frames,
    unsigned frameCount,
    int interpolation,
    DecodedTexture** result,
    int* hasTransparency) try
{
    if (!result || !hasTransparency)
        return E_INVALIDARG;
    *result = nullptr;
    *hasTransparency = 0;
    if (!renderer || !frames || frameCount == 0 || frameCount > 1048576 ||
        !frameWidth || !frameHeight || interpolation < 0 || interpolation > 2)
        return E_INVALIDARG;

    UINT width = 0, height = 0;
    std::vector<BYTE> pixels;
    HRESULT hr = DecodeImage(png, pngSize, width, height, pixels);
    if (FAILED(hr))
        return hr;
    if (width % frameWidth || height % frameHeight)
        return E_INVALIDARG;
    const auto columns = width / frameWidth;
    const auto layers = columns * (height / frameHeight);
    if (layers == 0 || layers > D3D11_REQ_TEXTURE2D_ARRAY_AXIS_DIMENSION)
        return E_INVALIDARG;

    auto animation = std::make_shared<TextureAnimation>();
    animation->interpolation = interpolation;
    animation->frames.reserve(frameCount);
    double endTick = 0;
    for (unsigned index = 0; index < frameCount; ++index)
    {
        const auto& frame = frames[index];
        if (frame.index < 0 || (unsigned)frame.index >= layers || frame.durationTicks <= 0)
            return E_INVALIDARG;
        endTick += frame.durationTicks;
        animation->frames.push_back({ endTick, frame.index });
    }

    D3D11_TEXTURE2D_DESC description{};
    description.Width = frameWidth;
    description.Height = frameHeight;
    description.ArraySize = layers;
    description.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    description.SampleDesc.Count = 1;
    description.Usage = D3D11_USAGE_DEFAULT;
    description.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
    description.MiscFlags = D3D11_RESOURCE_MISC_GENERATE_MIPS;
    ComPtr<ID3D11Texture2D> texture;
    hr = renderer->device->CreateTexture2D(&description, nullptr, &texture);
    if (FAILED(hr))
        return hr;
    texture->GetDesc(&description);

    auto decoded = std::make_unique<DecodedTexture>();
    D3D11_SHADER_RESOURCE_VIEW_DESC view{};
    view.Format = description.Format;
    view.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2DARRAY;
    view.Texture2DArray.MipLevels = description.MipLevels;
    view.Texture2DArray.ArraySize = layers;
    hr = renderer->device->CreateShaderResourceView(texture.Get(), &view, &decoded->view);
    if (FAILED(hr))
        return hr;

    for (UINT layer = 0; layer < layers; ++layer)
    {
        const auto firstRow = layer / columns * frameHeight;
        const auto firstColumn = layer % columns * frameWidth;
        const auto* framePixels = pixels.data() + (firstRow * width + firstColumn) * 4;
        renderer->context->UpdateSubresource(texture.Get(),
            D3D11CalcSubresource(0, layer, description.MipLevels), nullptr, framePixels, width * 4, 0);
    }
    renderer->context->GenerateMips(decoded->view.Get());
    hr = renderer->device->GetDeviceRemovedReason();
    if (FAILED(hr))
        return hr;

    for (size_t index = 3; index < pixels.size(); index += 4)
        if (pixels[index] != 255)
        {
            decoded->hasTransparency = true;
            break;
        }
    decoded->width = frameWidth;
    decoded->height = frameHeight;
    decoded->layers = layers;
    decoded->animation = std::move(animation);
    *hasTransparency = decoded->hasTransparency ? 1 : 0;
    *result = decoded.release();
    return S_OK;
}
catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }

API void __cdecl renderer_texture_destroy(DecodedTexture* texture)
{
    delete texture;
}

API int __cdecl renderer_camera(
    Renderer* renderer,
    float x, float y, float z,
    float targetX, float targetY, float targetZ)
{
    if (renderer == nullptr)
        return E_INVALIDARG;
    renderer->eye[0] = x;
    renderer->eye[1] = y;
    renderer->eye[2] = z;
    renderer->look[0] = targetX;
    renderer->look[1] = targetY;
    renderer->look[2] = targetZ;
    return S_OK;
}

API int __cdecl renderer_draw(Renderer* renderer)
{
    return renderer == nullptr ? E_INVALIDARG : renderer->Draw(true);
}

API unsigned __cdecl renderer_feature(Renderer* renderer)
{
    return renderer == nullptr ? 0 : (unsigned)renderer->feature;
}

API unsigned long long __cdecl renderer_memory(Renderer* renderer)
{
    if (renderer == nullptr)
        return 0;
    // Color + depth + presentation buffers; excludes compositor-managed caches.
    auto bytes = renderer->meshBytes + (unsigned long long)renderer->width * renderer->height * 12;
    std::unordered_set<ID3D11ShaderResourceView*> textures;
    auto addTextures = [&](const std::vector<Mesh>& meshes)
    {
        for (const auto& mesh : meshes)
        {
            if (mesh.texture && textures.insert(mesh.texture.Get()).second)
                bytes += mesh.textureBytes;
            if (mesh.secondaryTexture && textures.insert(mesh.secondaryTexture.Get()).second)
                bytes += mesh.secondaryTextureBytes;
        }
    };
    addTextures(renderer->meshes);
    addTextures(renderer->sliceMeshes);
    return bytes;
}

API int __cdecl renderer_pixels(
    Renderer* renderer, unsigned char* pixels, unsigned size)
{
    if (renderer == nullptr || pixels == nullptr ||
        size < renderer->width * renderer->height * 4)
        return E_INVALIDARG;
    HRESULT hr = renderer->Draw(false);
    if (FAILED(hr))
        return hr;

    auto back = renderer->colorBuffer;
    ComPtr<ID3D11Texture2D> staging;
    D3D11_TEXTURE2D_DESC description;
    back->GetDesc(&description);
    description.Usage = D3D11_USAGE_STAGING;
    description.BindFlags = 0;
    description.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    description.MiscFlags = 0;
    hr = renderer->device->CreateTexture2D(
        &description, nullptr, &staging);
    if (FAILED(hr))
        return hr;
    renderer->context->CopyResource(staging.Get(), back.Get());
    D3D11_MAPPED_SUBRESOURCE mapped{};
    hr = renderer->context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped);
    if (FAILED(hr))
        return hr;
    for (UINT y = 0; y < renderer->height; ++y)
        memcpy(
            pixels + y * renderer->width * 4,
            (const char*)mapped.pData + y * mapped.RowPitch,
            renderer->width * 4);
    renderer->context->Unmap(staging.Get(), 0);
    return S_OK;
}
