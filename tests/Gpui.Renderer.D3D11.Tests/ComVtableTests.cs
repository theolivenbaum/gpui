using System.Runtime.InteropServices;
using Gpui.Renderer.D3D11.Interop;

namespace Gpui.Renderer.D3D11.Tests;

/// <summary>
/// The COM wrappers call fixed vtable slots. These tests call each wrapper on a fake object whose vtable has a
/// recorder in one slot and no-ops elsewhere, find the slot the call reached, and compare it with the slot counted by
/// hand from the method order in d3d11.h, dxgi.h, dxgi1_2.h and dcomp.h. A wrong slot would call another method on
/// Windows (and usually crash), so this catches miscounts on any OS.
/// </summary>
public sealed unsafe class ComVtableTests
{
    private const int Slots = 128;

    [ThreadStatic]
    private static bool t_hit;

    [UnmanagedCallersOnly]
    private static int Recorder(void* self)
    {
        t_hit = true;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int Noop(void* self) => 0;

    /// <summary>The vtable slot <paramref name="call"/> reaches on its object.</summary>
    private static int SlotOf(Action<nint> call)
    {
        void** vtable = (void**)NativeMemory.AllocZeroed(Slots, (nuint)sizeof(void*));
        // The object: a pointer to the vtable, followed by room the wrappers never touch.
        void** obj = (void**)NativeMemory.AllocZeroed(4, (nuint)sizeof(void*));
        try
        {
            obj[0] = vtable;
            int found = -1;
            for (int slot = 0; slot < Slots; slot++)
            {
                for (int i = 0; i < Slots; i++)
                {
                    vtable[i] = i == slot ? (delegate* unmanaged<void*, int>)&Recorder : (delegate* unmanaged<void*, int>)&Noop;
                }
                t_hit = false;
                call((nint)obj);
                if (t_hit)
                {
                    Assert.True(found < 0, $"the call reached slots {found} and {slot}");
                    found = slot;
                }
            }
            return found;
        }
        finally
        {
            NativeMemory.Free(obj);
            NativeMemory.Free(vtable);
        }
    }

    public static TheoryData<string, int> ExpectedSlots => new()
    {
        // IUnknown.
        { "Release", 2 },
        // IDXGIFactory2 (IDXGIObject 3-6, IDXGIFactory 7-11, IDXGIFactory1 12-13, IDXGIFactory2 14-24).
        { "IDXGIFactory::MakeWindowAssociation", 8 },
        { "IDXGIFactory1::EnumAdapters1", 12 },
        { "IDXGIFactory2::CreateSwapChainForHwnd", 15 },
        { "IDXGIFactory2::CreateSwapChainForComposition", 24 },
        // IDXGIAdapter1.
        { "IDXGIAdapter::CheckInterfaceSupport", 9 },
        { "IDXGIAdapter1::GetDesc1", 10 },
        // IDXGISwapChain (IDXGIDeviceSubObject::GetDevice is 7).
        { "IDXGISwapChain::Present", 8 },
        { "IDXGISwapChain::GetBuffer", 9 },
        { "IDXGISwapChain::ResizeBuffers", 13 },
        // ID3D11Device.
        { "ID3D11Device::CreateBuffer", 3 },
        { "ID3D11Device::CreateTexture2D", 5 },
        { "ID3D11Device::CreateShaderResourceView", 7 },
        { "ID3D11Device::CreateRenderTargetView", 9 },
        { "ID3D11Device::CreateDepthStencilView", 10 },
        { "ID3D11Device::CreateVertexShader", 12 },
        { "ID3D11Device::CreatePixelShader", 15 },
        { "ID3D11Device::CreateBlendState", 20 },
        { "ID3D11Device::CreateDepthStencilState", 21 },
        { "ID3D11Device::CreateRasterizerState", 22 },
        { "ID3D11Device::CreateSamplerState", 23 },
        { "ID3D11Device::CheckFeatureSupport", 33 },
        { "ID3D11Device::GetFeatureLevel", 37 },
        { "ID3D11Device::GetDeviceRemovedReason", 39 },
        // ID3D11DeviceContext (ID3D11DeviceChild 3-6).
        { "ID3D11DeviceContext::VSSetConstantBuffers", 7 },
        { "ID3D11DeviceContext::PSSetShaderResources", 8 },
        { "ID3D11DeviceContext::PSSetShader", 9 },
        { "ID3D11DeviceContext::PSSetSamplers", 10 },
        { "ID3D11DeviceContext::VSSetShader", 11 },
        { "ID3D11DeviceContext::Map", 14 },
        { "ID3D11DeviceContext::Unmap", 15 },
        { "ID3D11DeviceContext::PSSetConstantBuffers", 16 },
        { "ID3D11DeviceContext::IASetInputLayout", 17 },
        { "ID3D11DeviceContext::DrawInstanced", 21 },
        { "ID3D11DeviceContext::IASetPrimitiveTopology", 24 },
        { "ID3D11DeviceContext::VSSetShaderResources", 25 },
        { "ID3D11DeviceContext::OMSetRenderTargets", 33 },
        { "ID3D11DeviceContext::OMSetBlendState", 35 },
        { "ID3D11DeviceContext::OMSetDepthStencilState", 36 },
        { "ID3D11DeviceContext::RSSetState", 43 },
        { "ID3D11DeviceContext::RSSetViewports", 44 },
        { "ID3D11DeviceContext::RSSetScissorRects", 45 },
        { "ID3D11DeviceContext::CopySubresourceRegion", 46 },
        { "ID3D11DeviceContext::CopyResource", 47 },
        { "ID3D11DeviceContext::UpdateSubresource", 48 },
        { "ID3D11DeviceContext::ClearRenderTargetView", 50 },
        { "ID3D11DeviceContext::ClearDepthStencilView", 53 },
        { "ID3D11DeviceContext::ClearState", 110 },
        { "ID3D11DeviceContext::Flush", 111 },
        { "ID3D11DeviceContext1::DiscardView", 118 },
        // ID3DBlob.
        { "ID3DBlob::GetBufferPointer", 3 },
        { "ID3DBlob::GetBufferSize", 4 },
        // DirectComposition.
        { "IDCompositionDevice::Commit", 3 },
        { "IDCompositionDevice::CreateTargetForHwnd", 6 },
        { "IDCompositionDevice::CreateVisual", 7 },
        { "IDCompositionTarget::SetRoot", 3 },
        { "IDCompositionVisual::SetContent", 15 },
    };

    [Theory]
    [MemberData(nameof(ExpectedSlots))]
    public void WrapperCallsTheMethodsSlot(string method, int slot) => Assert.Equal(slot, SlotOf(Call(method)));

    [Fact]
    public void QueryInterfaceAndAddRefAreTheFirstSlots()
    {
        Assert.Equal(0, SlotOf(p =>
        {
            void* result;
            Com.QueryInterface((void*)p, Iid.IdxgiDevice, &result);
        }));
        Assert.Equal(1, SlotOf(p => Com.AddRef((void*)p)));
    }

    private static Action<nint> Call(string method) => method switch
    {
        "Release" => p =>
        {
            void* ptr = (void*)p;
            Com.Release(ref ptr);
        },
        "IDXGIFactory::MakeWindowAssociation" => p => Dxgi.MakeWindowAssociation((IDXGIFactory2*)p, 0, 0),
        "IDXGIFactory1::EnumAdapters1" => p => Dxgi.EnumAdapters1((IDXGIFactory2*)p, 0, null),
        "IDXGIFactory2::CreateSwapChainForHwnd" => p => Dxgi.CreateSwapChainForHwnd((IDXGIFactory2*)p, null, 0, null, null),
        "IDXGIFactory2::CreateSwapChainForComposition" => p => Dxgi.CreateSwapChainForComposition((IDXGIFactory2*)p, null, null, null),
        "IDXGIAdapter::CheckInterfaceSupport" => p => Dxgi.CheckInterfaceSupport((IDXGIAdapter1*)p, Iid.IdxgiDevice, null),
        "IDXGIAdapter1::GetDesc1" => p => Dxgi.GetDesc1((IDXGIAdapter1*)p, null),
        "IDXGISwapChain::Present" => p => Dxgi.Present((IDXGISwapChain1*)p, 0, 0),
        "IDXGISwapChain::GetBuffer" => p => Dxgi.GetBuffer((IDXGISwapChain1*)p, 0, Iid.Id3d11Texture2D, null),
        "IDXGISwapChain::ResizeBuffers" => p => Dxgi.ResizeBuffers((IDXGISwapChain1*)p, 0, 0, 0, 0, 0),
        "ID3D11Device::CreateBuffer" => p => D3DDevice.CreateBuffer((ID3D11Device*)p, null, null, null),
        "ID3D11Device::CreateTexture2D" => p => D3DDevice.CreateTexture2D((ID3D11Device*)p, null, null, null),
        "ID3D11Device::CreateShaderResourceView" => p => D3DDevice.CreateShaderResourceView((ID3D11Device*)p, null, null),
        "ID3D11Device::CreateRenderTargetView" => p => D3DDevice.CreateRenderTargetView((ID3D11Device*)p, null, null),
        "ID3D11Device::CreateDepthStencilView" => p => D3DDevice.CreateDepthStencilView((ID3D11Device*)p, null, null),
        "ID3D11Device::CreateVertexShader" => p => D3DDevice.CreateVertexShader((ID3D11Device*)p, null, 0, null),
        "ID3D11Device::CreatePixelShader" => p => D3DDevice.CreatePixelShader((ID3D11Device*)p, null, 0, null),
        "ID3D11Device::CreateBlendState" => p => D3DDevice.CreateBlendState((ID3D11Device*)p, null, null),
        "ID3D11Device::CreateDepthStencilState" => p => D3DDevice.CreateDepthStencilState((ID3D11Device*)p, null, null),
        "ID3D11Device::CreateRasterizerState" => p => D3DDevice.CreateRasterizerState((ID3D11Device*)p, null, null),
        "ID3D11Device::CreateSamplerState" => p => D3DDevice.CreateSamplerState((ID3D11Device*)p, null, null),
        "ID3D11Device::CheckFeatureSupport" => p => D3DDevice.CheckFeatureSupport((ID3D11Device*)p, 0, null, 0),
        "ID3D11Device::GetFeatureLevel" => p => D3DDevice.GetFeatureLevel((ID3D11Device*)p),
        "ID3D11Device::GetDeviceRemovedReason" => p => D3DDevice.GetDeviceRemovedReason((ID3D11Device*)p),
        "ID3D11DeviceContext::VSSetConstantBuffers" => p => D3DContext.VSSetConstantBuffers((ID3D11DeviceContext*)p, 0, 0, null),
        "ID3D11DeviceContext::PSSetShaderResources" => p => D3DContext.PSSetShaderResources((ID3D11DeviceContext*)p, 0, 0, null),
        "ID3D11DeviceContext::PSSetShader" => p => D3DContext.PSSetShader((ID3D11DeviceContext*)p, null),
        "ID3D11DeviceContext::PSSetSamplers" => p => D3DContext.PSSetSamplers((ID3D11DeviceContext*)p, 0, 0, null),
        "ID3D11DeviceContext::VSSetShader" => p => D3DContext.VSSetShader((ID3D11DeviceContext*)p, null),
        "ID3D11DeviceContext::Map" => p => D3DContext.Map((ID3D11DeviceContext*)p, null, 0, 0, 0, null),
        "ID3D11DeviceContext::Unmap" => p => D3DContext.Unmap((ID3D11DeviceContext*)p, null, 0),
        "ID3D11DeviceContext::PSSetConstantBuffers" => p => D3DContext.PSSetConstantBuffers((ID3D11DeviceContext*)p, 0, 0, null),
        "ID3D11DeviceContext::IASetInputLayout" => p => D3DContext.IASetInputLayout((ID3D11DeviceContext*)p, null),
        "ID3D11DeviceContext::DrawInstanced" => p => D3DContext.DrawInstanced((ID3D11DeviceContext*)p, 0, 0, 0, 0),
        "ID3D11DeviceContext::IASetPrimitiveTopology" => p => D3DContext.IASetPrimitiveTopology((ID3D11DeviceContext*)p, 0),
        "ID3D11DeviceContext::VSSetShaderResources" => p => D3DContext.VSSetShaderResources((ID3D11DeviceContext*)p, 0, 0, null),
        "ID3D11DeviceContext::OMSetRenderTargets" => p => D3DContext.OMSetRenderTargets((ID3D11DeviceContext*)p, 0, null, null),
        "ID3D11DeviceContext::OMSetBlendState" => p => D3DContext.OMSetBlendState((ID3D11DeviceContext*)p, null),
        "ID3D11DeviceContext::OMSetDepthStencilState" => p => D3DContext.OMSetDepthStencilState((ID3D11DeviceContext*)p, null),
        "ID3D11DeviceContext::RSSetState" => p => D3DContext.RSSetState((ID3D11DeviceContext*)p, null),
        "ID3D11DeviceContext::RSSetViewports" => p => D3DContext.RSSetViewports((ID3D11DeviceContext*)p, 0, null),
        "ID3D11DeviceContext::RSSetScissorRects" => p => D3DContext.RSSetScissorRects((ID3D11DeviceContext*)p, 0, null),
        "ID3D11DeviceContext::CopySubresourceRegion" => p => D3DContext.CopySubresourceRegion((ID3D11DeviceContext*)p, null, 0, 0, 0, 0, null, 0, null),
        "ID3D11DeviceContext::CopyResource" => p => D3DContext.CopyResource((ID3D11DeviceContext*)p, null, null),
        "ID3D11DeviceContext::UpdateSubresource" => p => D3DContext.UpdateSubresource((ID3D11DeviceContext*)p, null, 0, null, null, 0, 0),
        "ID3D11DeviceContext::ClearRenderTargetView" => p => D3DContext.ClearRenderTargetView((ID3D11DeviceContext*)p, null, null),
        "ID3D11DeviceContext::ClearDepthStencilView" => p => D3DContext.ClearDepthStencilView((ID3D11DeviceContext*)p, null, 0, 0, 0),
        "ID3D11DeviceContext::ClearState" => p => D3DContext.ClearState((ID3D11DeviceContext*)p),
        "ID3D11DeviceContext::Flush" => p => D3DContext.Flush((ID3D11DeviceContext*)p),
        "ID3D11DeviceContext1::DiscardView" => p => D3DContext.DiscardView((ID3D11DeviceContext1*)p, null),
        "ID3DBlob::GetBufferPointer" => p => Blob.GetBufferPointer((ID3DBlob*)p),
        "ID3DBlob::GetBufferSize" => p => Blob.GetBufferSize((ID3DBlob*)p),
        "IDCompositionDevice::Commit" => p => DComp.Commit((IDCompositionDevice*)p),
        "IDCompositionDevice::CreateTargetForHwnd" => p => DComp.CreateTargetForHwnd((IDCompositionDevice*)p, 0, false, null),
        "IDCompositionDevice::CreateVisual" => p => DComp.CreateVisual((IDCompositionDevice*)p, null),
        "IDCompositionTarget::SetRoot" => p => DComp.SetRoot((IDCompositionTarget*)p, null),
        "IDCompositionVisual::SetContent" => p => DComp.SetContent((IDCompositionVisual*)p, null),
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, null),
    };

    [Fact]
    public void InterfaceIdsMatchTheHeaders()
    {
        // The IIDs as d3d11.h, dxgi.h, dxgi1_2.h, dxgidebug.h and dcomp.h print them.
        Assert.Equal(Guid.Parse("50c83a1c-e072-4c48-87b0-3630fa36a6d0"), Iid.IdxgiFactory2);
        Assert.Equal(Guid.Parse("29038f61-3839-4626-91fd-086879011a05"), Iid.IdxgiAdapter1);
        Assert.Equal(Guid.Parse("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), Iid.IdxgiDevice);
        Assert.Equal(Guid.Parse("d67441c7-672a-476f-9e82-cd55b44949ce"), Iid.IdxgiInfoQueue);
        Assert.Equal(Guid.Parse("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), Iid.Id3d11Texture2D);
        Assert.Equal(Guid.Parse("bb2c6faa-b5fb-4082-8e6b-388b8cfa90e1"), Iid.Id3d11DeviceContext1);
        Assert.Equal(Guid.Parse("c37ea93a-e7aa-450d-b16f-9746cb0407f3"), Iid.IdCompositionDevice);
    }
}
