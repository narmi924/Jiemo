using System.Runtime.InteropServices;

namespace Jiemo;

// DXGI 和 D3D11 的窄接口。设备建在目标显示器所属的显卡上，只回读选区大小的 staging 纹理。
internal sealed unsafe class DesktopFrames : IDisposable
{
    [DllImport("dxgi")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [DllImport("d3d11")]
    private static extern int D3D11CreateDevice(IntPtr adapter, uint type, IntPtr software, uint flags,
        IntPtr levels, uint count, uint sdk, out IntPtr device, out uint level, out IntPtr context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDesc
    {
        public fixed char Name[32];
        public Native.Rect Bounds;
        public int Attached, Rotation;
        public IntPtr Monitor;
    }

    private struct TextureDesc
    {
        public uint Width, Height, Mips, ArraySize, Format, Samples, Quality, Usage, Bind, Cpu, Misc;
    }
    private struct Box { public uint Left, Top, Front, Right, Bottom, Back; }
    private struct Mapped { public IntPtr Data; public uint Pitch, Depth; }
    private struct FrameInfo
    {
        public long Present, MouseUpdate;
        public uint Accumulated, Coalesced, Protected;
        public int MouseX, MouseY, Visible;
        public uint MetadataSize, PointerSize;
    }

    private const int NotFound = unchecked((int)0x887A0002), Timeout = unchecked((int)0x887A0027);
    private IntPtr device, context, duplication, staging;
    private Rectangle crop;
    private int rotation;
    private readonly Size size;
    internal int[] Pixels { get; }
    private static void* Method(IntPtr target, int slot) => (*(void***)target)[slot];

    internal DesktopFrames(Rectangle area)
    {
        size = area.Size;
        Pixels = new int[checked(area.Width * area.Height)];
        var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref factoryId, out var factory));
        try
        {
            for (uint a = 0; ; a++)
            {
                IntPtr adapter;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr,uint,IntPtr*,int>)Method(factory, 7))(factory, a, &adapter);
                if (hr == NotFound) break;
                Marshal.ThrowExceptionForHR(hr);
                try { if (OpenOutput(adapter, area)) return; }
                finally { Marshal.Release(adapter); }
            }
            throw new InvalidOperationException("选区所在显示器已断开。");
        }
        catch { Dispose(); throw; }
        finally { Marshal.Release(factory); }
    }

    private bool OpenOutput(IntPtr adapter, Rectangle area)
    {
        for (uint i = 0; ; i++)
        {
            IntPtr output;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr,uint,IntPtr*,int>)Method(adapter, 7))(adapter, i, &output);
            if (hr == NotFound) return false;
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                OutputDesc desc;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,OutputDesc*,int>)Method(output, 7))(output, &desc));
                var r = desc.Bounds;
                var monitor = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                if (desc.Attached == 0 || !monitor.Contains(area)) continue;
                int x = area.Left - r.Left, y = area.Top - r.Top;
                rotation = desc.Rotation;
                crop = rotation switch
                {
                    2 => new Rectangle(y, monitor.Width - x - area.Width, area.Height, area.Width),
                    3 => new Rectangle(monitor.Width - x - area.Width, monitor.Height - y - area.Height, area.Width, area.Height),
                    4 => new Rectangle(monitor.Height - y - area.Height, x, area.Height, area.Width),
                    _ => new Rectangle(x, y, area.Width, area.Height)
                };
                Marshal.ThrowExceptionForHR(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, 7,
                    out device, out _, out context));
                var outputId = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(output, ref outputId, out var output1));
                try
                {
                    IntPtr result;
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,IntPtr,IntPtr*,int>)Method(output1, 22))(output1, device, &result));
                    duplication = result;
                }
                finally { Marshal.Release(output1); }
                var texture = new TextureDesc { Width = (uint)crop.Width, Height = (uint)crop.Height,
                    Mips = 1, ArraySize = 1, Format = 87, Samples = 1, Usage = 3, Cpu = 0x20000 };
                IntPtr buffer;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,TextureDesc*,IntPtr,IntPtr*,int>)Method(device, 5))(device, &texture, IntPtr.Zero, &buffer));
                staging = buffer;
                return true;
            }
            finally { Marshal.Release(output); }
        }
    }

    internal bool Read(int wait)
    {
        FrameInfo info;
        IntPtr resource;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr,uint,FrameInfo*,IntPtr*,int>)Method(duplication, 8))
            (duplication, (uint)wait, &info, &resource);
        if (hr == Timeout) return false;
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            if (info.Present == 0) return false;
            var textureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(resource, ref textureId, out var texture));
            try
            {
                var box = new Box { Left = (uint)crop.Left, Top = (uint)crop.Top,
                    Right = (uint)crop.Right, Bottom = (uint)crop.Bottom, Front = 0, Back = 1 };
                ((delegate* unmanaged[Stdcall]<IntPtr,IntPtr,uint,uint,uint,uint,IntPtr,uint,Box*,void>)Method(context, 46))
                    (context, staging, 0, 0, 0, 0, texture, 0, &box);
            }
            finally { Marshal.Release(texture); }
        }
        finally
        {
            Marshal.Release(resource);
            ((delegate* unmanaged[Stdcall]<IntPtr,int>)Method(duplication, 14))(duplication);
        }

        Mapped map;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,IntPtr,uint,uint,uint,Mapped*,int>)Method(context, 14))(context, staging, 0, 1, 0, &map));
        try
        {
            fixed (int* target = Pixels)
            {
                for (int y = 0; y < crop.Height; y++)
                {
                    var line = (int*)((byte*)map.Data + y * map.Pitch);
                    if (rotation <= 1)
                        Buffer.MemoryCopy(line, target + y * size.Width, size.Width * 4L, size.Width * 4L);
                    else for (int x = 0; x < crop.Width; x++)
                    {
                        int index = rotation == 2 ? x * size.Width + size.Width - 1 - y :
                                    rotation == 3 ? (size.Height - 1 - y) * size.Width + size.Width - 1 - x :
                                    (size.Height - 1 - x) * size.Width + y;
                        target[index] = line[x];
                    }
                }
            }
        }
        finally { ((delegate* unmanaged[Stdcall]<IntPtr,IntPtr,uint,void>)Method(context, 15))(context, staging, 0); }
        return true;
    }

    private static void Release(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero) { Marshal.Release(ptr); ptr = IntPtr.Zero; }
    }

    public void Dispose()
    {
        Release(ref staging); Release(ref duplication); Release(ref context); Release(ref device);
    }
}
