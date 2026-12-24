using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace eThangAgent.ComputerUse.Host;

/// <summary>Window capture through Windows.Graphics.Capture: one window's pixels as a
///     BGRA raster, read off the D3D11 texture the platform hands over. The capture sees
///     hardware-accelerated and occluded windows, which the GDI path cannot.
///     <para>NULL IS 'NO RASTER': the window refused the capture, no D3D11 device could be
///     created, or no frame arrived inside the wait. The caller falls back to the GDI path.
///     </para></summary>
internal static partial class WgcWindowCapture
{
  /// <summary>How long one capture waits for its first frame.</summary>
  internal const int FrameWaitMs = 750;

  /// <summary>How long one poll waits between checks for a delivered frame.</summary>
  private const int PollIntervalMs = 10;

  /// <summary>The IID of IDirect3DDxgiInterfaceAccess, the interface a WinRT surface exposes
  ///     its DXGI resource through.</summary>
  private static readonly Guid DxgiInterfaceAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

  /// <summary>The IID of IGraphicsCaptureItem, the interface a capture item is created as.
  ///     </summary>
  private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

  private static readonly StrategyBasedComWrappers Wrappers = new();

  /// <summary>Captures one window's raster at the frame's own size, or null when the
  ///     platform would not give one.</summary>
  /// <param name="window">The window handle to capture.</param>
  /// <param name="timeoutMs">How long to wait for the first frame.</param>
  internal static WindowRaster? TryCapture(nint window, int timeoutMs = FrameWaitMs)
  {
    if (window == 0)
    {
      return null;
    }

    try
    {
      return Capture(window, timeoutMs);
    }
    catch (Exception ex) when (ex is not OutOfMemoryException)
    {
      return null;
    }
  }

  /// <summary>One capture: a D3D11 device, a capture item for the window, a frame pool, and
  ///     the first frame the pool delivers.</summary>
  private static WindowRaster? Capture(nint window, int timeoutMs)
  {
    GraphicsCaptureItem item = ItemFor(window);
    using ID3D11Device device = Device();
    using IDirect3DDevice winrtDevice = WinRtDevice(device);
    using Direct3D11CaptureFramePool pool = Direct3D11CaptureFramePool.Create(winrtDevice,
        DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
    using GraphicsCaptureSession session = pool.CreateCaptureSession(item);
    session.IsCursorCaptureEnabled = false;
    session.StartCapture();
    return FirstFrame(pool, device, timeoutMs);
  }

  /// <summary>The capture item for one window handle.</summary>
  private static GraphicsCaptureItem ItemFor(nint window)
  {
    IObjectReference factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
    IGraphicsCaptureItemInterop interop =
        (IGraphicsCaptureItemInterop)Wrappers.GetOrCreateObjectForComInstance(factory.ThisPtr, CreateObjectFlags.None);
    Guid iid = GraphicsCaptureItemIid;
    Marshal.ThrowExceptionForHR(interop.CreateForWindow(window, ref iid, out nint item));
    return MarshalInspectable<GraphicsCaptureItem>.FromAbi(item);
  }

  /// <summary>The D3D11 device the frame pool renders into.</summary>
  private static ID3D11Device Device() =>
      D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport);

  /// <summary>The WinRT wrapper over the DXGI device the frame pool takes.</summary>
  private static IDirect3DDevice WinRtDevice(ID3D11Device device)
  {
    using IDXGIDevice dxgi = device.QueryInterface<IDXGIDevice>();
    Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out nint inspectable));
    return MarshalInspectable<IDirect3DDevice>.FromAbi(inspectable);
  }

  /// <summary>Polls the pool for its first frame and reads its pixels. The pool is polled
  ///     rather than subscribed to: a frame is delivered on the pool's own schedule and the
  ///     caller wants exactly one, bounded by <paramref name="timeoutMs"/>.</summary>
  private static WindowRaster? FirstFrame(Direct3D11CaptureFramePool pool, ID3D11Device device,
      int timeoutMs)
  {
    long deadline = Environment.TickCount64 + timeoutMs;
    while (Environment.TickCount64 < deadline)
    {
      using Direct3D11CaptureFrame? frame = pool.TryGetNextFrame();
      if (frame is not null)
      {
        return Read(frame, device);
      }

      Thread.Sleep(PollIntervalMs);
    }

    return null;
  }

  /// <summary>Reads the pixels of one frame into a BGRA raster.</summary>
  private static WindowRaster Read(Direct3D11CaptureFrame frame, ID3D11Device device)
  {
    using IDirect3DSurface surface = frame.Surface;
    using ID3D11Texture2D texture = TextureOf(surface);
    Texture2DDescription source = texture.Description;
    using ID3D11Texture2D staging = device.CreateTexture2D(new Texture2DDescription
    {
      Width = source.Width,
      Height = source.Height,
      MipLevels = 1,
      ArraySize = 1,
      Format = Format.B8G8R8A8_UNorm,
      SampleDescription = new SampleDescription(1, 0),
      Usage = ResourceUsage.Staging,
      BindFlags = BindFlags.None,
      CPUAccessFlags = CpuAccessFlags.Read,
      MiscFlags = ResourceOptionFlags.None,
    });
    device.ImmediateContext.CopyResource(staging, texture);
    return Rows(device, staging, (int)source.Width, (int)source.Height);
  }

  /// <summary>Maps the staging texture and copies its rows into a tightly packed BGRA buffer.
  ///     </summary>
  private static WindowRaster Rows(ID3D11Device device, ID3D11Texture2D staging, int width, int height)
  {
    MappedSubresource mapped = device.ImmediateContext.Map(staging, 0, MapMode.Read);
    try
    {
      byte[] pixels = new byte[width * height * 4];
      for (int y = 0; y < height; y++)
      {
        Marshal.Copy(mapped.DataPointer + (y * (int)mapped.RowPitch), pixels, y * width * 4, width * 4);
      }

      return new WindowRaster(pixels, width, height);
    }
    finally
    {
      device.ImmediateContext.Unmap(staging, 0);
    }
  }

  /// <summary>The D3D11 texture behind a WinRT surface.</summary>
  private static ID3D11Texture2D TextureOf(IDirect3DSurface surface)
  {
    nint unknown = ((IWinRTObject)surface).NativeObject.ThisPtr;
    Guid accessIid = DxgiInterfaceAccessIid;
    Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in accessIid, out nint accessPtr));
    IDirect3DDxgiInterfaceAccess access =
        (IDirect3DDxgiInterfaceAccess)Wrappers.GetOrCreateObjectForComInstance(accessPtr, CreateObjectFlags.None);
    Guid textureIid = typeof(ID3D11Texture2D).GUID;
    Marshal.ThrowExceptionForHR(access.GetInterface(ref textureIid, out nint texture));
    return new ID3D11Texture2D(texture);
  }

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("d3d11.dll")]
  private static partial int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

  [GeneratedComInterface]
  [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
  internal partial interface IGraphicsCaptureItemInterop
  {
    [PreserveSig]
    int CreateForWindow(nint window, ref Guid iid, out nint item);
  }

  [GeneratedComInterface]
  [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
  internal partial interface IDirect3DDxgiInterfaceAccess
  {
    [PreserveSig]
    int GetInterface(ref Guid iid, out nint value);
  }
}
