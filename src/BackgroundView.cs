using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using Forms = System.Windows.Forms;

namespace RoMulti
{
    [ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMsRdpExtendedSettings
    {
        void put_Property([MarshalAs(UnmanagedType.BStr)] string name, [In, MarshalAs(UnmanagedType.Struct)] ref object value);
        [return: MarshalAs(UnmanagedType.Struct)]
        object get_Property([MarshalAs(UnmanagedType.BStr)] string name);
    }

    [ComImport, ComVisible(true), Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IMsTscAxEvents
    {
        [DispId(1)] void OnConnecting();
        [DispId(2)] void OnConnected();
        [DispId(3)] void OnLoginComplete();
        [DispId(4)] void OnDisconnected(int discReason);
        [DispId(10)] void OnFatalError(int errorCode);
        [DispId(22)] void OnLogonError(int lError);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class RdpEventSink : IMsTscAxEvents
    {
        internal Action<string, int> Raised;
        private void Fire(string name, int code) { var h = Raised; if (h != null) h(name, code); }
        public void OnConnecting() { Fire("Connecting", 0); }
        public void OnConnected() { Fire("Connected", 0); }
        public void OnLoginComplete() { Fire("LoginComplete", 0); }
        public void OnDisconnected(int discReason) { Fire("Disconnected", discReason); }
        public void OnFatalError(int errorCode) { Fire("FatalError", errorCode); }
        public void OnLogonError(int lError) { Fire("LogonError", lError); }
    }

    // The Remote Desktop control that is part of Windows.
    internal sealed class RdpControl : Forms.AxHost
    {
        private ConnectionPointCookie _cookie;
        public readonly RdpEventSink Sink = new RdpEventSink();

        // MsRdpClient10NotSafeForScripting
        public RdpControl() : base("A0C63C30-F08D-4AB4-907C-34905D770C7D") { }

        protected override void CreateSink()
        {
            _cookie = new ConnectionPointCookie(GetOcx(), Sink, typeof(IMsTscAxEvents));
        }

        protected override void DetachSink()
        {
            if (_cookie == null) return;
            try { _cookie.Disconnect(); }
            catch (COMException) { }
            _cookie = null;
        }
    }

    // Shows its child as large as fits, always in the shape of the background desktop.
    internal sealed class BackgroundViewFrame : Decorator
    {
        internal static Size Fit(Size available)
        {
            double width = Math.Max(0, available.Width), height = Math.Max(0, available.Height);
            double scale = Math.Min(width / BackgroundView.DesktopWidth, height / BackgroundView.DesktopHeight);
            return new Size(Math.Floor(BackgroundView.DesktopWidth * scale), Math.Floor(BackgroundView.DesktopHeight * scale));
        }

        protected override Size MeasureOverride(Size constraint)
        {
            var size = new Size(
                double.IsInfinity(constraint.Width) ? BackgroundView.DesktopWidth : constraint.Width,
                double.IsInfinity(constraint.Height) ? BackgroundView.DesktopHeight : constraint.Height);
            if (Child != null) Child.Measure(Fit(size));
            return size;
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            if (Child != null)
            {
                Size fit = Fit(arrangeSize);
                Child.Arrange(new Rect(
                    Math.Floor((arrangeSize.Width - fit.Width) / 2), Math.Floor((arrangeSize.Height - fit.Height) / 2),
                    fit.Width, fit.Height));
            }
            return arrangeSize;
        }
    }

    // The live picture of the background desktop. One Element for its whole life: it can be moved
    // to another window while connected. Hide it before its window is minimized, or the session
    // stops drawing and clicking (measured).
    internal sealed class BackgroundView : IDisposable
    {
        public const int DesktopWidth = 1280;
        public const int DesktopHeight = 720;

        private readonly RdpControl _rdp = new RdpControl();
        private readonly WindowsFormsHost _host = new WindowsFormsHost();
        private bool _disposed;

        public event Action SignedIn;
        public event Action<int, string> Dropped;
        public event Action<string, int> Reported;

        public BackgroundView()
        {
            ((ISupportInitialize)_rdp).BeginInit();
            _rdp.Dock = Forms.DockStyle.Fill;
            var panel = new Forms.Panel { Dock = Forms.DockStyle.Fill, BackColor = System.Drawing.Color.Black };
            panel.Controls.Add(_rdp);
            _host.Child = panel;
            ((ISupportInitialize)_rdp).EndInit();
            _rdp.Sink.Raised = OnRdpEvent;
        }

        public FrameworkElement Element { get { return _host; } }
        public bool IsConnected { get; private set; }
        public bool IsVisible { get { return _host.IsVisible; } } // false on another tab too

        public void SetVisible(bool visible)
        {
            _host.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
        }

        // The element must be inside a window that has been shown.
        public void Connect()
        {
            if (_disposed) throw new ObjectDisposedException("BackgroundView");
            _rdp.CreateControl();
            dynamic ocx = _rdp.GetOcx();
            ocx.Server = "localhost";
            ocx.DesktopWidth = DesktopWidth;
            ocx.DesktopHeight = DesktopHeight;
            ocx.ColorDepth = 32;
            dynamic options = ocx.AdvancedSettings9;
            options.EnableCredSspSupport = true;
            options.SmartSizing = true;
            Optional("clipboard", () => { options.RedirectClipboard = false; });
            Optional("printers", () => { options.RedirectPrinters = false; });
            Optional("drives", () => { options.RedirectDrives = false; });
            Optional("sound", () => { options.AudioRedirectionMode = 2; });
            // No wallpaper, window contents while dragging, menu animations, themes or cursor shadow.
            Optional("effects", () => { options.PerformanceFlags = 0x1 | 0x2 | 0x4 | 0x8 | 0x20; });
            object yes = true;
            ((IMsRdpExtendedSettings)_rdp.GetOcx()).put_Property("ConnectToChildSession", ref yes);
            ocx.Connect();
        }

        public void Disconnect()
        {
            if (_disposed || !_rdp.IsHandleCreated) return;
            dynamic ocx = _rdp.GetOcx();
            if ((int)(short)ocx.Connected != 0) ocx.Disconnect();
        }

        private void Optional(string name, Action set)
        {
            try { set(); }
            catch (COMException ex) { Report("option " + name, ex.ErrorCode); }
        }

        private void Report(string name, int code)
        {
            var reported = Reported;
            if (reported != null) reported(name, code);
        }

        private void OnRdpEvent(string name, int code)
        {
            if (_disposed) return;
            Report(name, code);
            if (name == "LoginComplete")
            {
                IsConnected = true;
                var signedIn = SignedIn;
                if (signedIn != null) signedIn();
            }
            else if (name == "Disconnected")
            {
                IsConnected = false;
                string text = "";
                try
                {
                    dynamic ocx = _rdp.GetOcx();
                    text = (string)ocx.GetErrorDescription((uint)code, (uint)(int)ocx.ExtendedDisconnectReason);
                }
                catch (COMException) { }
                var dropped = Dropped;
                // Not from inside the control's own event: the owner may connect again or dispose.
                if (dropped != null) _host.Dispatcher.BeginInvoke(new Action(() => { if (!_disposed) dropped(code, text); }));
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            try { Disconnect(); }
            catch (COMException) { }
            _disposed = true;
            IsConnected = false;
            _host.Dispose();
        }
    }
}
