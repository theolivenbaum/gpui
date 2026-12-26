using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

namespace Gpui.Renderer.D3D11.Interop;

// COM interfaces called through their vtables with unmanaged function pointers: no runtime marshalling, no
// reflection, AOT and trim safe (the same approach as the platform backends' plain [LibraryImport] calls). Each
// wrapper is a non-owning pointer; owners call Release exactly once. Slot numbers count every method of the
// interface and its bases in declaration order (d3d11.h, dxgi.h, dxgi1_2.h, dcomp.h), IUnknown's three first.

/// <summary>IUnknown's methods for any interface pointer.</summary>
internal static unsafe class Com
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void** Vtbl(void* ptr) => *(void***)ptr;

    public static int QueryInterface(void* ptr, in Guid iid, void** result)
    {
        fixed (Guid* id = &iid)
        {
            // SAFETY: ptr is a live COM pointer; slot 0 is IUnknown::QueryInterface.
            return ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Vtbl(ptr)[0])(ptr, id, result);
        }
    }

    public static uint AddRef(void* ptr) =>
        // SAFETY: ptr is a live COM pointer; slot 1 is IUnknown::AddRef.
        ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(ptr)[1])(ptr);

    /// <summary>Releases <paramref name="ptr"/> unless it is null, and nulls it.</summary>
    public static void Release<T>(ref T* ptr) where T : unmanaged
    {
        if (ptr is null)
        {
            return;
        }
        void* p = ptr;
        ptr = null;
        // SAFETY: p is a live COM pointer owned by the caller; slot 2 is IUnknown::Release.
        ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(p)[2])(p);
    }

    public static void Release(ref void* ptr)
    {
        if (ptr is null)
        {
            return;
        }
        void* p = ptr;
        ptr = null;
        // SAFETY: as above.
        ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(p)[2])(p);
    }
}

// Typed pointers: opaque structs so a ID3D11Device* can't be passed where a context is expected.
internal struct IDXGIFactory2;
internal struct IDXGIAdapter1;
internal struct IDXGIDevice;
internal struct IDXGISwapChain1;
internal struct ID3D11Device;
internal struct ID3D11DeviceContext;
internal struct ID3D11DeviceContext1;
internal struct ID3D11Resource;
internal struct ID3D11Buffer;
internal struct ID3D11Texture2D;
internal struct ID3D11View;
internal struct ID3D11ShaderResourceView;
internal struct ID3D11RenderTargetView;
internal struct ID3D11DepthStencilView;
internal struct ID3D11VertexShader;
internal struct ID3D11PixelShader;
internal struct ID3D11BlendState;
internal struct ID3D11DepthStencilState;
internal struct ID3D11RasterizerState;
internal struct ID3D11SamplerState;
internal struct ID3DBlob;
internal struct IDCompositionDevice;
internal struct IDCompositionTarget;
internal struct IDCompositionVisual;

[SupportedOSPlatform("windows")]
internal static unsafe class Dxgi
{
    // IDXGIObject: 3 SetPrivateData, 4 SetPrivateDataInterface, 5 GetPrivateData, 6 GetParent.
    // IDXGIFactory: 7 EnumAdapters, 8 MakeWindowAssociation, 9 GetWindowAssociation, 10 CreateSwapChain,
    // 11 CreateSoftwareAdapter. IDXGIFactory1: 12 EnumAdapters1, 13 IsCurrent. IDXGIFactory2: 14 IsWindowedStereoEnabled,
    // 15 CreateSwapChainForHwnd, 16 CreateSwapChainForCoreWindow, 17 GetSharedResourceAdapterLuid,
    // 18-23 stereo/occlusion registration, 24 CreateSwapChainForComposition.
    public static int EnumAdapters1(IDXGIFactory2* factory, uint index, IDXGIAdapter1** adapter) =>
        ((delegate* unmanaged[Stdcall]<IDXGIFactory2*, uint, IDXGIAdapter1**, int>)Com.Vtbl(factory)[12])(factory, index, adapter);

    public static int MakeWindowAssociation(IDXGIFactory2* factory, nint hwnd, uint flags) =>
        ((delegate* unmanaged[Stdcall]<IDXGIFactory2*, nint, uint, int>)Com.Vtbl(factory)[8])(factory, hwnd, flags);

    public static int CreateSwapChainForHwnd(IDXGIFactory2* factory, ID3D11Device* device, nint hwnd, DXGI_SWAP_CHAIN_DESC1* desc, IDXGISwapChain1** swapChain) =>
        ((delegate* unmanaged[Stdcall]<IDXGIFactory2*, ID3D11Device*, nint, DXGI_SWAP_CHAIN_DESC1*, void*, void*, IDXGISwapChain1**, int>)Com.Vtbl(factory)[15])(
            factory, device, hwnd, desc, null, null, swapChain);

    public static int CreateSwapChainForComposition(IDXGIFactory2* factory, ID3D11Device* device, DXGI_SWAP_CHAIN_DESC1* desc, IDXGISwapChain1** swapChain) =>
        ((delegate* unmanaged[Stdcall]<IDXGIFactory2*, ID3D11Device*, DXGI_SWAP_CHAIN_DESC1*, void*, IDXGISwapChain1**, int>)Com.Vtbl(factory)[24])(
            factory, device, desc, null, swapChain);

    // IDXGIAdapter: 7 EnumOutputs, 8 GetDesc, 9 CheckInterfaceSupport. IDXGIAdapter1: 10 GetDesc1.
    public static int CheckInterfaceSupport(IDXGIAdapter1* adapter, in Guid iid, long* umdVersion)
    {
        fixed (Guid* id = &iid)
        {
            return ((delegate* unmanaged[Stdcall]<IDXGIAdapter1*, Guid*, long*, int>)Com.Vtbl(adapter)[9])(adapter, id, umdVersion);
        }
    }

    public static int GetDesc1(IDXGIAdapter1* adapter, DXGI_ADAPTER_DESC1* desc) =>
        ((delegate* unmanaged[Stdcall]<IDXGIAdapter1*, DXGI_ADAPTER_DESC1*, int>)Com.Vtbl(adapter)[10])(adapter, desc);

    // IDXGIDeviceSubObject: 7 GetDevice. IDXGISwapChain: 8 Present, 9 GetBuffer, 10 SetFullscreenState,
    // 11 GetFullscreenState, 12 GetDesc, 13 ResizeBuffers.
    public static int Present(IDXGISwapChain1* swapChain, uint syncInterval, uint flags) =>
        ((delegate* unmanaged[Stdcall]<IDXGISwapChain1*, uint, uint, int>)Com.Vtbl(swapChain)[8])(swapChain, syncInterval, flags);

    public static int GetBuffer(IDXGISwapChain1* swapChain, uint index, in Guid iid, void** surface)
    {
        fixed (Guid* id = &iid)
        {
            return ((delegate* unmanaged[Stdcall]<IDXGISwapChain1*, uint, Guid*, void**, int>)Com.Vtbl(swapChain)[9])(swapChain, index, id, surface);
        }
    }

    public static int ResizeBuffers(IDXGISwapChain1* swapChain, uint count, uint width, uint height, uint format, uint flags) =>
        ((delegate* unmanaged[Stdcall]<IDXGISwapChain1*, uint, uint, uint, uint, uint, int>)Com.Vtbl(swapChain)[13])(swapChain, count, width, height, format, flags);
}

[SupportedOSPlatform("windows")]
internal static unsafe class D3DDevice
{
    // ID3D11Device: 3 CreateBuffer, 4 CreateTexture1D, 5 CreateTexture2D, 6 CreateTexture3D, 7 CreateShaderResourceView,
    // 8 CreateUnorderedAccessView, 9 CreateRenderTargetView, 10 CreateDepthStencilView, 11 CreateInputLayout,
    // 12 CreateVertexShader, 13 CreateGeometryShader, 14 CreateGeometryShaderWithStreamOutput, 15 CreatePixelShader,
    // 16 CreateHullShader, 17 CreateDomainShader, 18 CreateComputeShader, 19 CreateClassLinkage, 20 CreateBlendState,
    // 21 CreateDepthStencilState, 22 CreateRasterizerState, 23 CreateSamplerState, 24-32 queries/counters/formats,
    // 33 CheckFeatureSupport, 34-36 private data, 37 GetFeatureLevel, 38 GetCreationFlags, 39 GetDeviceRemovedReason,
    // 40 GetImmediateContext.
    public static int CreateBuffer(ID3D11Device* d, D3D11_BUFFER_DESC* desc, D3D11_SUBRESOURCE_DATA* data, ID3D11Buffer** buffer) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, D3D11_BUFFER_DESC*, D3D11_SUBRESOURCE_DATA*, ID3D11Buffer**, int>)Com.Vtbl(d)[3])(d, desc, data, buffer);

    public static int CreateTexture2D(ID3D11Device* d, D3D11_TEXTURE2D_DESC* desc, D3D11_SUBRESOURCE_DATA* data, ID3D11Texture2D** texture) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, D3D11_TEXTURE2D_DESC*, D3D11_SUBRESOURCE_DATA*, ID3D11Texture2D**, int>)Com.Vtbl(d)[5])(d, desc, data, texture);

    /// <summary>A view of the whole resource with its own format (no description).</summary>
    public static int CreateShaderResourceView(ID3D11Device* d, void* resource, ID3D11ShaderResourceView** view) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, void*, void*, ID3D11ShaderResourceView**, int>)Com.Vtbl(d)[7])(d, resource, null, view);

    public static int CreateRenderTargetView(ID3D11Device* d, void* resource, ID3D11RenderTargetView** view) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, void*, void*, ID3D11RenderTargetView**, int>)Com.Vtbl(d)[9])(d, resource, null, view);

    public static int CreateDepthStencilView(ID3D11Device* d, void* resource, ID3D11DepthStencilView** view) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, void*, void*, ID3D11DepthStencilView**, int>)Com.Vtbl(d)[10])(d, resource, null, view);

    public static int CreateVertexShader(ID3D11Device* d, void* code, nuint length, ID3D11VertexShader** shader) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, void*, nuint, void*, ID3D11VertexShader**, int>)Com.Vtbl(d)[12])(d, code, length, null, shader);

    public static int CreatePixelShader(ID3D11Device* d, void* code, nuint length, ID3D11PixelShader** shader) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, void*, nuint, void*, ID3D11PixelShader**, int>)Com.Vtbl(d)[15])(d, code, length, null, shader);

    public static int CreateBlendState(ID3D11Device* d, D3D11_BLEND_DESC* desc, ID3D11BlendState** state) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, D3D11_BLEND_DESC*, ID3D11BlendState**, int>)Com.Vtbl(d)[20])(d, desc, state);

    public static int CreateDepthStencilState(ID3D11Device* d, D3D11_DEPTH_STENCIL_DESC* desc, ID3D11DepthStencilState** state) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, D3D11_DEPTH_STENCIL_DESC*, ID3D11DepthStencilState**, int>)Com.Vtbl(d)[21])(d, desc, state);

    public static int CreateRasterizerState(ID3D11Device* d, D3D11_RASTERIZER_DESC* desc, ID3D11RasterizerState** state) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, D3D11_RASTERIZER_DESC*, ID3D11RasterizerState**, int>)Com.Vtbl(d)[22])(d, desc, state);

    public static int CreateSamplerState(ID3D11Device* d, D3D11_SAMPLER_DESC* desc, ID3D11SamplerState** state) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, D3D11_SAMPLER_DESC*, ID3D11SamplerState**, int>)Com.Vtbl(d)[23])(d, desc, state);

    public static int CheckFeatureSupport(ID3D11Device* d, uint feature, void* data, uint size) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, uint, void*, uint, int>)Com.Vtbl(d)[33])(d, feature, data, size);

    public static uint GetFeatureLevel(ID3D11Device* d) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, uint>)Com.Vtbl(d)[37])(d);

    public static int GetDeviceRemovedReason(ID3D11Device* d) =>
        ((delegate* unmanaged[Stdcall]<ID3D11Device*, int>)Com.Vtbl(d)[39])(d);
}

[SupportedOSPlatform("windows")]
internal static unsafe class D3DContext
{
    // ID3D11DeviceChild: 3 GetDevice, 4-6 private data. ID3D11DeviceContext: 7 VSSetConstantBuffers,
    // 8 PSSetShaderResources, 9 PSSetShader, 10 PSSetSamplers, 11 VSSetShader, 12 DrawIndexed, 13 Draw, 14 Map, 15 Unmap,
    // 16 PSSetConstantBuffers, 17 IASetInputLayout, 18 IASetVertexBuffers, 19 IASetIndexBuffer, 20 DrawIndexedInstanced,
    // 21 DrawInstanced, 22 GSSetConstantBuffers, 23 GSSetShader, 24 IASetPrimitiveTopology, 25 VSSetShaderResources,
    // 26 VSSetSamplers, 27 Begin, 28 End, 29 GetData, 30 SetPredication, 31 GSSetShaderResources, 32 GSSetSamplers,
    // 33 OMSetRenderTargets, 34 OMSetRenderTargetsAndUnorderedAccessViews, 35 OMSetBlendState, 36 OMSetDepthStencilState,
    // 37 SOSetTargets, 38 DrawAuto, 39 DrawIndexedInstancedIndirect, 40 DrawInstancedIndirect, 41 Dispatch,
    // 42 DispatchIndirect, 43 RSSetState, 44 RSSetViewports, 45 RSSetScissorRects, 46 CopySubresourceRegion,
    // 47 CopyResource, 48 UpdateSubresource, 49 CopyStructureCount, 50 ClearRenderTargetView,
    // 51-52 ClearUnorderedAccessView*, 53 ClearDepthStencilView, 54-109 mips/other stages/getters, 110 ClearState,
    // 111 Flush. ID3D11DeviceContext1 (after 112 GetType, 113 GetContextFlags, 114 FinishCommandList):
    // 115 CopySubresourceRegion1, 116 UpdateSubresource1, 117 DiscardResource, 118 DiscardView.
    public static void VSSetConstantBuffers(ID3D11DeviceContext* c, uint slot, uint count, ID3D11Buffer** buffers) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, uint, ID3D11Buffer**, void>)Com.Vtbl(c)[7])(c, slot, count, buffers);

    public static void PSSetShaderResources(ID3D11DeviceContext* c, uint slot, uint count, ID3D11ShaderResourceView** views) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, uint, ID3D11ShaderResourceView**, void>)Com.Vtbl(c)[8])(c, slot, count, views);

    public static void PSSetShader(ID3D11DeviceContext* c, ID3D11PixelShader* shader) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11PixelShader*, void*, uint, void>)Com.Vtbl(c)[9])(c, shader, null, 0);

    public static void PSSetSamplers(ID3D11DeviceContext* c, uint slot, uint count, ID3D11SamplerState** samplers) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, uint, ID3D11SamplerState**, void>)Com.Vtbl(c)[10])(c, slot, count, samplers);

    public static void VSSetShader(ID3D11DeviceContext* c, ID3D11VertexShader* shader) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11VertexShader*, void*, uint, void>)Com.Vtbl(c)[11])(c, shader, null, 0);

    public static int Map(ID3D11DeviceContext* c, void* resource, uint subresource, uint mapType, uint flags, D3D11_MAPPED_SUBRESOURCE* mapped) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void*, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)Com.Vtbl(c)[14])(c, resource, subresource, mapType, flags, mapped);

    public static void Unmap(ID3D11DeviceContext* c, void* resource, uint subresource) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void*, uint, void>)Com.Vtbl(c)[15])(c, resource, subresource);

    public static void PSSetConstantBuffers(ID3D11DeviceContext* c, uint slot, uint count, ID3D11Buffer** buffers) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, uint, ID3D11Buffer**, void>)Com.Vtbl(c)[16])(c, slot, count, buffers);

    public static void IASetInputLayout(ID3D11DeviceContext* c, void* layout) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void*, void>)Com.Vtbl(c)[17])(c, layout);

    public static void DrawInstanced(ID3D11DeviceContext* c, uint vertexCount, uint instanceCount, uint startVertex, uint startInstance) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, uint, uint, uint, void>)Com.Vtbl(c)[21])(c, vertexCount, instanceCount, startVertex, startInstance);

    public static void IASetPrimitiveTopology(ID3D11DeviceContext* c, uint topology) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, void>)Com.Vtbl(c)[24])(c, topology);

    public static void VSSetShaderResources(ID3D11DeviceContext* c, uint slot, uint count, ID3D11ShaderResourceView** views) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, uint, ID3D11ShaderResourceView**, void>)Com.Vtbl(c)[25])(c, slot, count, views);

    public static void OMSetRenderTargets(ID3D11DeviceContext* c, uint count, ID3D11RenderTargetView** views, ID3D11DepthStencilView* depth) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, ID3D11RenderTargetView**, ID3D11DepthStencilView*, void>)Com.Vtbl(c)[33])(c, count, views, depth);

    public static void OMSetBlendState(ID3D11DeviceContext* c, ID3D11BlendState* state)
    {
        float* factor = stackalloc float[4];
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11BlendState*, float*, uint, void>)Com.Vtbl(c)[35])(c, state, factor, 0xFFFFFFFF);
    }

    public static void OMSetDepthStencilState(ID3D11DeviceContext* c, ID3D11DepthStencilState* state) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11DepthStencilState*, uint, void>)Com.Vtbl(c)[36])(c, state, 0);

    public static void RSSetState(ID3D11DeviceContext* c, ID3D11RasterizerState* state) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11RasterizerState*, void>)Com.Vtbl(c)[43])(c, state);

    public static void RSSetViewports(ID3D11DeviceContext* c, uint count, D3D11_VIEWPORT* viewports) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, D3D11_VIEWPORT*, void>)Com.Vtbl(c)[44])(c, count, viewports);

    public static void RSSetScissorRects(ID3D11DeviceContext* c, uint count, D3D11_RECT* rects) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, uint, D3D11_RECT*, void>)Com.Vtbl(c)[45])(c, count, rects);

    public static void CopySubresourceRegion(ID3D11DeviceContext* c, void* dst, uint dstSubresource, uint x, uint y, uint z, void* src, uint srcSubresource, D3D11_BOX* box) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void*, uint, uint, uint, uint, void*, uint, D3D11_BOX*, void>)Com.Vtbl(c)[46])(c, dst, dstSubresource, x, y, z, src, srcSubresource, box);

    public static void CopyResource(ID3D11DeviceContext* c, void* dst, void* src) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void*, void*, void>)Com.Vtbl(c)[47])(c, dst, src);

    public static void UpdateSubresource(ID3D11DeviceContext* c, void* dst, uint subresource, D3D11_BOX* box, void* data, uint rowPitch, uint depthPitch) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void*, uint, D3D11_BOX*, void*, uint, uint, void>)Com.Vtbl(c)[48])(c, dst, subresource, box, data, rowPitch, depthPitch);

    public static void ClearRenderTargetView(ID3D11DeviceContext* c, ID3D11RenderTargetView* view, float* color) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11RenderTargetView*, float*, void>)Com.Vtbl(c)[50])(c, view, color);

    public static void ClearDepthStencilView(ID3D11DeviceContext* c, ID3D11DepthStencilView* view, uint flags, float depth, byte stencil) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, ID3D11DepthStencilView*, uint, float, byte, void>)Com.Vtbl(c)[53])(c, view, flags, depth, stencil);

    public static void ClearState(ID3D11DeviceContext* c) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void>)Com.Vtbl(c)[110])(c);

    public static void Flush(ID3D11DeviceContext* c) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext*, void>)Com.Vtbl(c)[111])(c);

    public static void DiscardView(ID3D11DeviceContext1* c, void* view) =>
        ((delegate* unmanaged[Stdcall]<ID3D11DeviceContext1*, void*, void>)Com.Vtbl(c)[118])(c, view);
}

[SupportedOSPlatform("windows")]
internal static unsafe class Blob
{
    // ID3DBlob: 3 GetBufferPointer, 4 GetBufferSize.
    public static void* GetBufferPointer(ID3DBlob* b) => ((delegate* unmanaged[Stdcall]<ID3DBlob*, void*>)Com.Vtbl(b)[3])(b);

    public static nuint GetBufferSize(ID3DBlob* b) => ((delegate* unmanaged[Stdcall]<ID3DBlob*, nuint>)Com.Vtbl(b)[4])(b);
}

[SupportedOSPlatform("windows")]
internal static unsafe class DComp
{
    // IDCompositionDevice: 3 Commit, 4 WaitForCommitCompletion, 5 GetFrameStatistics, 6 CreateTargetForHwnd, 7 CreateVisual.
    public static int Commit(IDCompositionDevice* d) => ((delegate* unmanaged[Stdcall]<IDCompositionDevice*, int>)Com.Vtbl(d)[3])(d);

    public static int CreateTargetForHwnd(IDCompositionDevice* d, nint hwnd, bool topmost, IDCompositionTarget** target) =>
        ((delegate* unmanaged[Stdcall]<IDCompositionDevice*, nint, int, IDCompositionTarget**, int>)Com.Vtbl(d)[6])(d, hwnd, topmost ? 1 : 0, target);

    public static int CreateVisual(IDCompositionDevice* d, IDCompositionVisual** visual) =>
        ((delegate* unmanaged[Stdcall]<IDCompositionDevice*, IDCompositionVisual**, int>)Com.Vtbl(d)[7])(d, visual);

    // IDCompositionTarget: 3 SetRoot.
    public static int SetRoot(IDCompositionTarget* t, IDCompositionVisual* visual) =>
        ((delegate* unmanaged[Stdcall]<IDCompositionTarget*, IDCompositionVisual*, int>)Com.Vtbl(t)[3])(t, visual);

    // IDCompositionVisual: the overloads are laid out in reverse declaration order (MSVC), so 3 SetOffsetX(animation),
    // 4 SetOffsetX(float), 5-6 SetOffsetY, 7-8 SetTransform, 9 SetTransformParent, 10 SetEffect,
    // 11 SetBitmapInterpolationMode, 12 SetBorderMode, 13-14 SetClip, 15 SetContent.
    public static int SetContent(IDCompositionVisual* v, void* content) =>
        ((delegate* unmanaged[Stdcall]<IDCompositionVisual*, void*, int>)Com.Vtbl(v)[15])(v, content);
}
