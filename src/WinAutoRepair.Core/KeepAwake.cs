using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinAutoRepair.Core
{
    /// <summary>Asks Windows not to go to sleep by itself, until it is cleared or disposed.</summary>
    internal interface IPowerRequest : IDisposable
    {
        bool Set();
        bool Clear();
    }

    /// <summary>
    /// Keeps the device awake while a cycle runs on AC power. On battery the device sleeps as always, and closing the lid or
    /// choosing Sleep works on any power: Windows ends the request.
    /// </summary>
    public sealed class KeepAwake : IDisposable
    {
        private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);

        private readonly ISystemInspector _inspector;
        private readonly IPowerRequest _request;
        private readonly Timer _timer;
        private readonly object _lock = new object();
        private bool _held;
        private bool _disposed;

        public KeepAwake(ISystemInspector inspector) : this(inspector, new WindowsPowerRequest("WinAutoRepair maintenance is running"))
        {
        }

        internal KeepAwake(ISystemInspector inspector, IPowerRequest request)
        {
            _inspector = inspector;
            _request = request;
            Update();
            _timer = new Timer(_ => OnTimer(), null, CheckEvery, CheckEvery);
        }

        /// <summary>Runs on a timer thread, where an exception that nobody catches ends the whole service.</summary>
        internal void OnTimer()
        {
            try { Update(); } catch { }
        }

        /// <summary>Looks at the power again: the charger may have been plugged in or out.</summary>
        internal void Update()
        {
            lock (_lock)
            {
                bool wanted = !_disposed && _inspector.GetPowerStatus().OnAcPower;
                if (wanted == _held) return;
                if (wanted) _request.Set(); else _request.Clear();
                _held = wanted;
            }
        }

        public void Dispose()
        {
            _timer.Dispose();
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                Update();
                _request.Dispose();
            }
        }
    }

    /// <summary>Power request of Windows. "powercfg /requests" shows it with its reason while it is set.</summary>
    internal sealed class WindowsPowerRequest : IPowerRequest
    {
        private const int PowerRequestSystemRequired = 1;
        private const uint POWER_REQUEST_CONTEXT_SIMPLE_STRING = 1;

        /// <summary>REASON_CONTEXT with its simple text. The last two fields complete the size of the union.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct REASON_CONTEXT
        {
            public uint Version;
            public uint Flags;
            [MarshalAs(UnmanagedType.LPWStr)] public string SimpleReasonString;
            public IntPtr Unused1;
            public IntPtr Unused2;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PowerSetRequest(IntPtr request, int type);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PowerClearRequest(IntPtr request, int type);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private readonly IntPtr _handle = new IntPtr(-1);

        public WindowsPowerRequest(string reason)
        {
            if (!WindowsSystemInspector.IsWindows) return;
            var context = new REASON_CONTEXT { Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING, SimpleReasonString = reason };
            _handle = PowerCreateRequest(ref context);
        }

        // Without a request (Windows refused it) the cycle runs anyway; the device may then go to sleep in the middle
        private bool IsValid => _handle != new IntPtr(-1) && _handle != IntPtr.Zero;

        public bool Set() => IsValid && PowerSetRequest(_handle, PowerRequestSystemRequired);

        public bool Clear() => IsValid && PowerClearRequest(_handle, PowerRequestSystemRequired);

        public void Dispose()
        {
            if (IsValid) CloseHandle(_handle);
        }
    }
}
