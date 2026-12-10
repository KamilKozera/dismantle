using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dismantle.Core;
using Dismantle.Diagnostics;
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
/// <para>
/// Oszczędzanie zasobów: urządzenie GPU powstaje dopiero przy pierwszym włączeniu przyciemnienia.
/// Gdy przyciemnienie jest wyłączone, wątek śpi (0% CPU); po 20 s zwalnia bufory ekranu
/// (ok. 15 MB na każdy monitor 1440p), a po 3 min także urządzenie GPU. Ponowne włączenie
/// odtwarza je w ułamku sekundy (skompilowany shader zostaje w pamięci).
/// </para>
/// </summary>
internal sealed class OverlayRenderer : IDisposable
{
    private const int MaxHoles = 8;
    private const int ReleaseTargetsAfterMs = 20_000;
    private const int ReleaseDeviceAfterMs = 180_000;

    private static byte[]? s_vertexShader;
    private static byte[]? s_pixelShader;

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
    private bool _targetsReady;

    // Liczniki do `dismantle state` / `dismantle perf`
    private long _framesPresented;
    private int _devicesCreated;
    private int _targetsCreated;
    private string? _adapterName;
    private string? _featureLevel;
    private bool _warp;
    private volatile bool _shown;
    private DateTimeOffset? _lastPresent;
    private double _lastFrameMs;

    public OverlayRenderer(FocusController controller, IEnumerable<OverlayWindow> windows)
    {
        _controller = controller;
        _targets = windows.Select(w => new Target { Hwnd = w.Handle, Monitor = w.Monitor }).ToList();
    }

    /// <summary>Błąd renderowania (np. utrata urządzenia GPU). Wywoływane w wątku renderującym.</summary>
    public event Action<Exception>? Failed;

    /// <summary>Stan renderera do diagnostyki (odczyt z dowolnego wątku - wartości mogą być o klatkę stare).</summary>
    public object Stats => new
    {
        running = _thread is { IsAlive: true },
        visible = _shown,
        device = _device is not null,
        adapter = _adapterName,
        featureLevel = _featureLevel,
        softwareRendering = _warp,
        targetsReady = _targetsReady,
        monitors = _targets.Count,
        framesPresented = Interlocked.Read(ref _framesPresented),
        lastFrameMs = Math.Round(_lastFrameMs, 2),
        lastPresent = _lastPresent,
        devicesCreated = _devicesCreated,
        targetsCreated = _targetsCreated,
        compositorClock = _useCompositorClock,
        releaseTargetsAfterMs = ReleaseTargetsAfterMs,
        releaseDeviceAfterMs = ReleaseDeviceAfterMs,
    };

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
            Loop();
        }
        catch (Exception ex)
        {
            if (!_stop) Failed?.Invoke(ex);
        }
        finally
        {
            HideAll();
            ReleaseTargets();
            ReleaseDevice();
        }
    }

    // ---------------- Urządzenie GPU i bufory ekranu (tworzone na żądanie) ----------------

    private void CreateDevice()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];

        // Rysuj na karcie, do której podłączony jest monitor (w laptopach z dwiema kartami zwykle zintegrowana).
        // Rysowanie na drugiej karcie wymagałoby kopiowania obrazu między kartami i budziłoby ją bez potrzeby.
        using var displayAdapter = FindDisplayAdapter();
        var result = displayAdapter is not null
            ? D3D11.D3D11CreateDevice(displayAdapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out _device, out _context)
            : D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out _device, out _context);
        _warp = false;
        if (result.Failure)
        {
            // Awaryjnie: renderowanie programowe (wolniejsze, ale działa bez sterownika GPU).
            Log.Warn(LogCat.Render, $"Hardware Direct3D 11 device creation failed (HRESULT 0x{(uint)result.Code:X8}); falling back to software rendering (WARP)",
                new { adapter = displayAdapter?.Description1.Description }, code: ErrorCodes.GpuInitFailed.Id);
            var warp = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out _device, out _context);
            if (warp.Failure)
                throw Fail.Because(ErrorCodes.GpuInitFailed,
                    $"Neither a hardware nor a software (WARP) Direct3D 11 device could be created (HRESULT 0x{(uint)warp.Code:X8}).",
                    data: new { hardwareResult = $"0x{(uint)result.Code:X8}", warpResult = $"0x{(uint)warp.Code:X8}" });
            _warp = true;
        }
        using (var dxgi = _device!.QueryInterface<IDXGIDevice>())
        using (var adapter = dxgi.GetAdapter())
        {
            _adapterName = adapter.Description.Description;
            _featureLevel = _device.FeatureLevel.ToString();
        }
        _devicesCreated++;
        Log.Info(LogCat.Render, "Direct3D 11 device created", new { adapter = _adapterName, featureLevel = _featureLevel, software = _warp, count = _devicesCreated });

        using (var dxgiDevice = _device!.QueryInterface<IDXGIDevice>())
        {
            using var adapter = dxgiDevice.GetAdapter();
            _factory = adapter.GetParent<IDXGIFactory2>();
            _composition = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        }

        if (s_vertexShader is null || s_pixelShader is null)
        {
            var source = LoadShaderSource();
            s_vertexShader = Compiler.Compile(source, "VSMain", "Overlay.hlsl", "vs_4_0", ShaderFlags.OptimizationLevel3).ToArray();
            s_pixelShader = Compiler.Compile(source, "PSMain", "Overlay.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3).ToArray();
        }
        _vs = _device.CreateVertexShader(s_vertexShader);
        _ps = _device.CreatePixelShader(s_pixelShader);

        var cbDesc = new BufferDescription((uint)Unsafe.SizeOf<ShaderParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        _constants = _device.CreateBuffer(in cbDesc);
    }

    private void CreateTargets()
    {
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
            t.SwapChain = _factory!.CreateSwapChainForComposition(_device, desc);
            using (var backBuffer = t.SwapChain.GetBuffer<ID3D11Texture2D>(0))
                t.Rtv = _device!.CreateRenderTargetView(backBuffer);

            _composition!.CreateTargetForHwnd(t.Hwnd, true, out t.CompositionTarget).CheckError();
            t.Visual = _composition.CreateVisual();
            t.Visual.SetContent(t.SwapChain).CheckError();
            t.CompositionTarget!.SetRoot(t.Visual).CheckError();
            t.HasLast = false;
        }
        _composition!.Commit().CheckError();
        _targetsReady = true;
        _targetsCreated++;
        Log.Debug(LogCat.Render, "Swap chains created", new { monitors = _targets.Count, sizes = _targets.Select(t => $"{t.Monitor.Bounds.Width:0}x{t.Monitor.Bounds.Height:0}").ToArray() });
    }

    private void ReleaseTargets()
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
            t.HasLast = false;
        }
        if (_targetsReady)
        {
            try { _composition?.Commit(); }
            catch (Exception ex)
            {
                Diag.Expected(ex, LogCat.Render, "DirectComposition commit failed while releasing (the device may be lost)");
            }
            Log.Debug(LogCat.Render, "Swap chains released (idle)", new { afterMs = ReleaseTargetsAfterMs });
        }
        _context?.ClearState();
        _context?.Flush();
        _targetsReady = false;
    }

    private void ReleaseDevice()
    {
        if (_device is not null) Log.Debug(LogCat.Render, "Direct3D device released (idle)", new { afterMs = ReleaseDeviceAfterMs });
        _constants?.Dispose();
        _ps?.Dispose();
        _vs?.Dispose();
        _composition?.Dispose();
        _factory?.Dispose();
        _context?.ClearState();
        _context?.Dispose();
        _device?.Dispose();
        _constants = null;
        _ps = null;
        _vs = null;
        _composition = null;
        _factory = null;
        _context = null;
        _device = null;
    }

    /// <summary>Karta graficzna, do której jest podłączony główny monitor (albo null - wtedy domyślna).</summary>
    private IDXGIAdapter1? FindDisplayAdapter()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            var primary = _targets.FirstOrDefault(t => t.Monitor.IsPrimary)?.Monitor.Handle ?? IntPtr.Zero;
            IDXGIAdapter1? fallback = null;
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                bool hasOutput = false, ownsPrimary = false;
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                {
                    hasOutput = true;
                    if (output.Description.Monitor == primary) ownsPrimary = true;
                    output.Dispose();
                }
                if (ownsPrimary)
                {
                    fallback?.Dispose();
                    return adapter;
                }
                if (hasOutput && fallback is null) fallback = adapter;
                else adapter.Dispose();
            }
            return fallback;
        }
        catch (Exception ex)
        {
            Log.Warn(LogCat.Render, "Could not find the GPU that drives the primary monitor; using the default adapter", ex: ex);
            return null;
        }
    }

    private static string LoadShaderSource()
    {
        using var stream = typeof(OverlayRenderer).Assembly.GetManifestResourceStream("Dismantle.Overlay.hlsl")
            ?? throw new InvalidOperationException("Missing resource Overlay.hlsl");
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

                // Śpij do następnej zmiany; po dłuższej przerwie oddaj pamięć buforów, potem urządzenia GPU.
                int timeout = _targetsReady ? ReleaseTargetsAfterMs : _device is not null ? ReleaseDeviceAfterMs : Timeout.Infinite;
                if (!_wake.WaitOne(timeout))
                {
                    if (_targetsReady) ReleaseTargets();
                    else if (_device is not null) ReleaseDevice();
                }
                last = Stopwatch.GetTimestamp();
                continue;
            }

            if (_device is null) CreateDevice();
            if (!_targetsReady) CreateTargets();

            long frameStart = Stopwatch.GetTimestamp();
            for (int i = 0; i < _targets.Count; i++)
                RenderTarget(_targets[i], frame, i);
            _lastFrameMs = Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds;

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
        Interlocked.Increment(ref _framesPresented);
        _lastPresent = DateTimeOffset.Now;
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
                Log.Info(LogCat.Render, "DCompositionWaitForCompositorClock is not available (Windows 10); pacing frames with DwmFlush");
            }
        }
        if (!_useCompositorClock) Win32.DwmFlush();

        // Zabezpieczenie przed pętlą bez przerwy, gdyby czekanie wróciło natychmiast.
        if (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 2) Thread.Sleep(5);
    }

    private void ShowAll()
    {
        _shown = true;
        foreach (var t in _targets)
        {
            // Asynchronicznie - okna należą do wątku UI.
            Win32.ShowWindowAsync(t.Hwnd, Win32.SW_SHOWNOACTIVATE);
            Win32.SetWindowPos(t.Hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER | Win32.SWP_ASYNCWINDOWPOS);
        }
    }

    private void HideAll()
    {
        _shown = false;
        foreach (var t in _targets) Win32.ShowWindowAsync(t.Hwnd, Win32.SW_HIDE);
    }
}
