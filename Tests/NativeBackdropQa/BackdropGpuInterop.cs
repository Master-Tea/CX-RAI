using System;
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;

namespace BackdropBridge
{
    internal static class Gpu
    {
        internal static readonly Guid TextureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        internal static readonly Guid SurfaceId = new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
        [StructLayout(LayoutKind.Sequential)] internal struct TextureDescription
        {
            internal uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, MiscFlags;
        }
        [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISurfaceAccess { [PreserveSig] int GetInterface(ref Guid iid, out IntPtr result); }
        [DllImport("d3d11.dll")] internal static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, IntPtr level, out IntPtr context);
        [DllImport("d3d11.dll")] internal static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr device, out IntPtr inspectable);
        [DllImport("d3d11.dll")] internal static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr surface, out IntPtr inspectable);
        [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int CreateTexture(IntPtr device, ref TextureDescription description, IntPtr initial, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate void GetDescription(IntPtr texture, out TextureDescription description);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int ShareTexture(IntPtr resource, IntPtr attributes, uint access, IntPtr name, out IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int OpenTexture(IntPtr device, IntPtr handle, ref Guid iid, out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int AcquireTexture(IntPtr mutex, ulong key, uint timeout);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int ReleaseTexture(IntPtr mutex, ulong key);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate void CopyTexture(IntPtr context, IntPtr destination, IntPtr source);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate void FlushDevice(IntPtr context);

        internal static T Method<T>(IntPtr owner, int slot) where T : class
        {
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(owner), slot * IntPtr.Size), typeof(T));
        }
        internal static IntPtr Query(IntPtr value, string iid)
        {
            var id = new Guid(iid);
            IntPtr result;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(value, ref id, out result));
            return result;
        }
        internal static IDirect3DDevice WrapDevice(IntPtr device)
        {
            IntPtr dxgi = Query(device, "54ec77fa-1377-44e6-8c32-88fd5f44c84c"), inspectable = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable));
                return (IDirect3DDevice)Marshal.GetObjectForIUnknown(inspectable);
            }
            finally { Marshal.Release(dxgi); if (inspectable != IntPtr.Zero) Marshal.Release(inspectable); }
        }
    }
}
