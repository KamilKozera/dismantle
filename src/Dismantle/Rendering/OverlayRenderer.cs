using System.IO;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dismantle.Core;
using Dismantle.Native;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace Dismantle.Rendering;

[InlineArray(8)]
internal struct Vector4x8
{
    private Vector4 _element;
}

/// <summary>Układ musi odpowiadać cbuffer Params w Overlay.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ShaderParams
{
    public Vector4 DimColor;
    public Vector4 BorderColor;
    public Vector2 Origin;
    public float Feather;
    public float BorderWidth;
    public float Glow;
    public float HoleCount;
    public Vector2 Padding;
    public Vector4x8 Holes;
    public Vector4x8 HoleParams;
}

/// <summary>
/// Wątek renderujący: co klatkę pyta FocusController o stan i, jeśli coś się zmieniło,
/// rysuje shaderem przyciemnienie na każdym monitorze (Direct3D 11 + DirectComposition).
/// Gdy Dismantle jest wyłączony, wątek śpi i nie zużywa procesora.
/// </summary>
internal sealed class OverlayRenderer : IDisposable
{
    private const int MaxHoles = 8;

    private sealed class Target
    {
        public required IntPtr Hwnd;
        public required MonitorInfo Monitor;
        public IDXGISwapChain1? SwapChain;
        public ID3D11RenderTargetView? Rtv;
        public IDCompositionTarget? CompositionTarget;
        public IDCompositionVisual? Visual;
        public ShaderParams Last;
        public bool HasLast;
    }

    private readonly FocusController _controller;
    private readonly List<Target> _targets;
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private volatile bool _stop;
    private bool _useCompositorClock = true;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIFactory2? _factory;
    private IDCompositionDevice? _composition;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11Buffer? _constants;

    public OverlayRenderer(FocusController controller, IEnumerable<OverlayWindow> windows)
    {
        _controller = controller;
        _targets = windows.Select(w => new Target { Hwnd = w.Handle, Monitor = w.Monitor }).ToList();
    }

    /// <summary>Błąd renderowania (np. utrata urządzenia GPU). Wywoływane w wątku renderującym.</summary>
    public event Action<Exception>? Failed;

    public void Start()
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Dismantle render",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    public void Wake() => _wake.Set();

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread?.Join(3000);
        _wake.Dispose();
    }

    private void Run()
    {
        try
        {
            Initialize();
            Loop();
        }
        catch (Exception ex)
        {
            if (!_stop) Failed?.Invoke(ex);
        }
        finally
        {
            HideAll();
            Cleanup();
        }
    }

    // ---------------- Inicjalizacja ----------------

    private void Initialize()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        var result = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out _device, out _context);
        if (result.Failure)
        {
            // Awaryjnie: renderowanie programowe (wolniejsze, ale działa bez sterownika GPU).
            D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out _device, out _context).CheckError();
        }

        using (var dxgiDevice = _device!.QueryInterface<IDXGIDevice>())
        {
            using var adapter = dxgiDevice.GetAdapter();
            _factory = adapter.GetParent<IDXGIFactory2>();
            _composition = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        }

        var source = LoadShaderSource();
        var vsCode = Compiler.Compile(source, "VSMain", "Overlay.hlsl", "vs_4_0", ShaderFlags.OptimizationLevel3);
        var psCode = Compiler.Compile(source, "PSMain", "Overlay.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3);
        _vs = _device.CreateVertexShader(vsCode.Span);
        _ps = _device.CreatePixelShader(psCode.Span);

        var cbDesc = new BufferDescription((uint)Unsafe.SizeOf<ShaderParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        _constants = _device.CreateBuffer(in cbDesc);

        foreach (var t in _targets)
        {
            int w = (int)t.Monitor.Bounds.Width, h = (int)t.Monitor.Bounds.Height;
            if (w <= 0 || h <= 0) continue;

            var desc = new SwapChainDescription1
            {
                Width = (uint)w,
                Height = (uint)h,
                Format = Format.B8G8R8A8_UNorm,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Premultiplied,
                Flags = SwapChainFlags.None,
            };
            t.SwapChain = _factory.CreateSwapChainForComposition(_device, desc);
            using (var backBuffer = t.SwapChain.GetBuffer<ID3D11Texture2D>(0))
                t.Rtv = _device.CreateRenderTargetView(backBuffer);

            _composition.CreateTargetForHwnd(t.Hwnd, true, out t.CompositionTarget).CheckError();
            t.Visual = _composition.CreateVisual();
            t.Visual.SetContent(t.SwapChain).CheckError();
            t.CompositionTarget!.SetRoot(t.Visual).CheckError();
        }
        _composition.Commit().CheckError();
    }

    private static string LoadShaderSource()
    {
        using var stream = typeof(OverlayRenderer).Assembly.GetManifestResourceStream("Dismantle.Overlay.hlsl")
            ?? throw new InvalidOperationException("Brak zasobu Overlay.hlsl");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // ---------------- Pętla ----------------

    private void Loop()
    {
        var frame = new FrameState();
        long last = Stopwatch.GetTimestamp();
        bool shown = false;

        while (!_stop)
        {
            long now = Stopwatch.GetTimestamp();
            double dt = Math.Clamp(Stopwatch.GetElapsedTime(last, now).TotalSeconds, 0, 0.1);
            last = now;

            _controller.Update(dt, frame);

            if (!frame.Visible)
            {
                if (shown)
                {
                    HideAll();
                    shown = false;
                }
                _wake.WaitOne();
                last = Stopwatch.GetTimestamp();
                continue;
            }

            for (int i = 0; i < _targets.Count; i++)
                RenderTarget(_targets[i], frame, i);

            if (!shown)
            {
                ShowAll();
                shown = true;
            }

            WaitForNextFrame();
        }
    }

    private void RenderTarget(Target t, FrameState frame, int index)
    {
        if (t.SwapChain is null || t.Rtv is null) return;

        float factor = frame.Visibility * (index < frame.MonitorFactors.Length ? frame.MonitorFactors[index] : 1f);
        var p = new ShaderParams
        {
            DimColor = new Vector4(frame.DimColor.R, frame.DimColor.G, frame.DimColor.B, frame.DimOpacity * factor),
            BorderColor = new Vector4(frame.BorderColor.R, frame.BorderColor.G, frame.BorderColor.B, frame.BorderOpacity * factor),
            Origin = new Vector2((float)t.Monitor.Bounds.Left, (float)t.Monitor.Bounds.Top),
            Feather = frame.Feather,
            BorderWidth = frame.BorderWidth,
            Glow = frame.Glow,
            HoleCount = Math.Min(frame.Holes.Count, MaxHoles),
        };
        for (int i = 0; i < Math.Min(frame.Holes.Count, MaxHoles); i++)
        {
            var h = frame.Holes[i];
            p.Holes[i] = new Vector4((float)h.Rect.Left, (float)h.Rect.Top, (float)h.Rect.Right, (float)h.Rect.Bottom);
            p.HoleParams[i] = new Vector4((float)h.CornerRadius, 0, 0, 0);
        }

        if (t.HasLast && BytesEqual(ref p, ref t.Last)) return;
        t.Last = p;
        t.HasLast = true;

        var ctx = _context!;
        ctx.UpdateSubresource(in p, _constants!);
        ctx.OMSetRenderTargets(t.Rtv);
        ctx.RSSetViewport(0, 0, (float)t.Monitor.Bounds.Width, (float)t.Monitor.Bounds.Height);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_vs);
        ctx.PSSetShader(_ps);
        ctx.PSSetConstantBuffer(0, _constants);
        ctx.Draw(3, 0);
        t.SwapChain.Present(0, PresentFlags.None).CheckError();
    }

    private static bool BytesEqual(ref ShaderParams a, ref ShaderParams b) =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref a, 1))
            .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref b, 1)));

    private unsafe void WaitForNextFrame()
    {
        long start = Stopwatch.GetTimestamp();
        if (_useCompositorClock)
        {
            try
            {
                IntPtr handle = _wake.SafeWaitHandle.DangerousGetHandle();
                // Krótki limit: gdy ekran stoi, kompozytor może nie "tykać", a i tak chcemy
                // szybko zauważyć ruch myszy (kursor sprzętowy nie budzi kompozytora).
                Win32.DCompositionWaitForCompositorClock(1, &handle, 12);
            }
            catch (EntryPointNotFoundException)
            {
                _useCompositorClock = false; // Windows 10
            }
        }
        if (!_useCompositorClock) Win32.DwmFlush();

        // Zabezpieczenie przed pętlą bez przerwy, gdyby czekanie wróciło natychmiast.
        if (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 2) Thread.Sleep(5);
    }

    private void ShowAll()
    {
        foreach (var t in _targets)
        {
            // Asynchronicznie — okna należą do wątku UI.
            Win32.ShowWindowAsync(t.Hwnd, Win32.SW_SHOWNOACTIVATE);
            Win32.SetWindowPos(t.Hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER | Win32.SWP_ASYNCWINDOWPOS);
        }
    }

    private void HideAll()
    {
        foreach (var t in _targets) Win32.ShowWindowAsync(t.Hwnd, Win32.SW_HIDE);
    }

    private void Cleanup()
    {
        foreach (var t in _targets)
        {
            t.Visual?.Dispose();
            t.CompositionTarget?.Dispose();
            t.Rtv?.Dispose();
            t.SwapChain?.Dispose();
            t.Visual = null;
            t.CompositionTarget = null;
            t.Rtv = null;
            t.SwapChain = null;
        }
        _constants?.Dispose();
        _ps?.Dispose();
        _vs?.Dispose();
        _composition?.Dispose();
        _factory?.Dispose();
        _context?.ClearState();
        _context?.Dispose();
        _device?.Dispose();
    }
}
