using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PredatorLite.Core.Abstractions;

namespace PredatorLite.Platform.Windows.SystemIntegration;

public sealed class PredatorKeySource : IDisposable
{
    private const int WhKeyboardLowLevel = 13;
    private const uint WmQuit = 0x0012;
    private const uint PmNoRemove = 0x0000;
    private const int VirtualKeyOffset = 0;
    private const int ScanCodeOffset = 4;
    private const int FlagsOffset = 8;

    private static readonly TimeSpan ThreadShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly object _lifecycleSync = new();
    private readonly IAppLogger _logger;
    private readonly PredatorKeyState _state = new();
    private readonly LowLevelKeyboardProcedure _procedure;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hook;
    private volatile bool _stopRequested;
    private bool _disposed;

    public PredatorKeySource(IAppLogger logger)
    {
        _logger = logger;
        _procedure = OnKeyboardMessage;
    }

    public event EventHandler? ActivationRequested;

    internal int? HookThreadManagedId
    {
        get
        {
            lock (_lifecycleSync)
            {
                return _hookThread is { IsAlive: true } thread
                    ? thread.ManagedThreadId
                    : null;
            }
        }
    }

    public bool Start()
    {
        lock (_lifecycleSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hookThread is not null)
            {
                return true;
            }

            _stopRequested = false;
            TaskCompletionSource<HookStartupResult> startup = new(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Thread thread = new(() => RunHookLoop(startup))
            {
                IsBackground = true,
                Name = "PredatorKeyHook",
                Priority = ThreadPriority.Normal
            };
            thread.Start();

            HookStartupResult result = startup.Task.GetAwaiter().GetResult();
            if (!result.Installed)
            {
                thread.Join(ThreadShutdownTimeout);
                _logger.LogError(
                    "The Predator key hook could not be installed.",
                    new Win32Exception(result.Win32Error));
                return false;
            }

            _hookThread = thread;
            _hookThreadId = result.ThreadId;
            return true;
        }
    }

    public void Dispose()
    {
        Thread? hookThread;
        uint threadId;
        lock (_lifecycleSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stopRequested = true;
            hookThread = _hookThread;
            threadId = _hookThreadId;
            _hookThread = null;
            _hookThreadId = 0;
        }

        if (hookThread is null)
        {
            return;
        }

        if (threadId != 0 && !PostThreadMessage(threadId, WmQuit, IntPtr.Zero, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            if (hookThread.IsAlive)
            {
                _logger.LogError(
                    "The Predator key hook thread could not be signaled to exit.",
                    new Win32Exception(error));
            }
        }

        if (Thread.CurrentThread != hookThread && !hookThread.Join(ThreadShutdownTimeout))
        {
            _logger.LogError("The Predator key hook thread did not exit within the shutdown timeout.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal PredatorKeyDecision ProcessLowLevelInput(IntPtr wParam, IntPtr lParam)
    {
        if (lParam == IntPtr.Zero)
        {
            return default;
        }

        uint scanCode = unchecked((uint)Marshal.ReadInt32(lParam, ScanCodeOffset));
        if (scanCode != PredatorKeyState.PredatorScanCode)
        {
            return default;
        }

        uint virtualKey = unchecked((uint)Marshal.ReadInt32(lParam, VirtualKeyOffset));
        uint flags = unchecked((uint)Marshal.ReadInt32(lParam, FlagsOffset));
        return _state.Handle(
            unchecked((uint)wParam.ToInt64()),
            virtualKey,
            scanCode,
            flags);
    }

    private void RunHookLoop(TaskCompletionSource<HookStartupResult> startup)
    {
        IntPtr hook = IntPtr.Zero;
        try
        {
            // Force Win32 message queue creation before signaling Start() so
            // Dispose() can deterministically stop this thread via WM_QUIT.
            _ = PeekMessage(out _, IntPtr.Zero, 0, 0, PmNoRemove);
            uint threadId = GetCurrentThreadId();
            hook = SetWindowsHookEx(
                WhKeyboardLowLevel,
                _procedure,
                GetModuleHandle(null),
                0);
            if (hook == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                startup.TrySetResult(new HookStartupResult(false, 0, error));
                return;
            }

            _hook = hook;
            startup.TrySetResult(new HookStartupResult(true, threadId, 0));

            while (!_stopRequested && GetMessage(out NativeMessage message, IntPtr.Zero, 0, 0) > 0)
            {
                _ = TranslateMessage(ref message);
                _ = DispatchMessage(ref message);
            }
        }
        catch (Exception exception)
        {
            startup.TrySetResult(new HookStartupResult(false, 0, exception.HResult));
            _logger.LogError("The Predator key hook loop failed unexpectedly.", exception);
        }
        finally
        {
            if (hook != IntPtr.Zero)
            {
                _hook = IntPtr.Zero;
                if (!UnhookWindowsHookEx(hook))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.LogError(
                        "The Predator key hook could not be removed cleanly.",
                        new Win32Exception(error));
                }
            }

            GC.KeepAlive(_procedure);
        }
    }

    private IntPtr OnKeyboardMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0 || _stopRequested)
        {
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        PredatorKeyDecision decision = ProcessLowLevelInput(wParam, lParam);
        if (!decision.ShouldSuppress)
        {
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        if (decision.ShouldActivate)
        {
            try
            {
                ActivationRequested?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                _logger.LogError("The Predator key activation callback failed.", exception);
            }
        }

        return new IntPtr(1);
    }

    private readonly record struct HookStartupResult(bool Installed, uint ThreadId, int Win32Error);

    private delegate IntPtr LowLevelKeyboardProcedure(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr WindowHandle;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(
        int hookId,
        LowLevelKeyboardProcedure procedure,
        IntPtr module,
        uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(
        IntPtr hook,
        int code,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "PeekMessageW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(
        out NativeMessage message,
        IntPtr windowHandle,
        uint messageFilterMin,
        uint messageFilterMax,
        uint removeMessage);

    [DllImport("user32.dll", EntryPoint = "GetMessageW", CharSet = CharSet.Unicode)]
    private static extern int GetMessage(
        out NativeMessage message,
        IntPtr windowHandle,
        uint messageFilterMin,
        uint messageFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMessage message);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref NativeMessage message);

    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(
        uint threadId,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}

internal sealed class PredatorKeyState
{
    internal const uint KeyDownMessage = 0x0100;
    internal const uint KeyUpMessage = 0x0101;
    internal const uint SystemKeyDownMessage = 0x0104;
    internal const uint SystemKeyUpMessage = 0x0105;
    internal const uint PredatorScanCode = 0x75;
    internal const uint PacketVirtualKey = 0xE7;
    internal const uint LowerIntegrityInjectedFlag = 0x02;
    internal const uint InjectedFlag = 0x10;

    private bool _isPressed;

    public PredatorKeyDecision Handle(uint message, uint virtualKey, uint scanCode, uint flags)
    {
        const uint injectedFlags = LowerIntegrityInjectedFlag | InjectedFlag;
        if (scanCode != PredatorScanCode ||
            virtualKey == PacketVirtualKey ||
            (flags & injectedFlags) != 0)
        {
            return default;
        }

        if (message is KeyDownMessage or SystemKeyDownMessage)
        {
            _isPressed = true;
            return new PredatorKeyDecision(ShouldSuppress: true, ShouldActivate: false);
        }

        if (message is not (KeyUpMessage or SystemKeyUpMessage))
        {
            return default;
        }

        bool shouldActivate = _isPressed;
        _isPressed = false;
        return new PredatorKeyDecision(ShouldSuppress: true, ShouldActivate: shouldActivate);
    }
}

internal readonly record struct PredatorKeyDecision(bool ShouldSuppress, bool ShouldActivate);
