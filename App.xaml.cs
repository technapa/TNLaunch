using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using TNLauncher.Services;

namespace TNLauncher
{
    public partial class App : Application
    {
        private const string SingleInstanceMutexName = @"Local\TechNapa_TNLauncher_SingleInstance_Mutex";
        private const string ShowWindowEventName = @"Local\TechNapa_TNLauncher_ShowEvent";

        private Mutex? _singleInstanceMutex;
        private bool _ownsMutex;
        private EventWaitHandle? _showWindowEvent;
        private CancellationTokenSource? _ipcCts;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool startHiddenInTray = false;
            string? previewOutPath = null;
            for (int i = 0; i < e.Args.Length; i++)
            {
                var arg = e.Args[i];
                if (string.Equals(arg, "--tray", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                {
                    startHiddenInTray = true;
                }
                else if (string.Equals(arg, "--render-preview", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
                {
                    previewOutPath = e.Args[i + 1];
                }
            }

            string currentDesktop = Win32Interop.GetCurrentDesktopName();
            Win32Interop.DiagnosticLog($"OnStartup: desktop='{currentDesktop}', args='{string.Join(" ", e.Args)}'");

            // Clean up any stale TNLauncher instances stuck on a sandboxed/non-Default desktop
            try
            {
                int myPid = Environment.ProcessId;
                foreach (var p in Process.GetProcessesByName("TNLauncher"))
                {
                    try
                    {
                        if (p.Id == myPid) continue;
                        string otherDesk = Win32Interop.GetProcessDesktopName(p);
                        if (!string.IsNullOrEmpty(otherDesk) &&
                            otherDesk.StartsWith("exebox", StringComparison.OrdinalIgnoreCase))
                        {
                            Win32Interop.DiagnosticLog($"Killing stale exebox instance PID={p.Id} (desktop='{otherDesk}')");
                            p.Kill();
                        }
                    }
                    catch
                    {
                        // Ignore process kill errors
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
                // Ignore enumeration errors
            }

            // Never allow a persistent resident instance to run on a hidden sandbox desktop (exebox-*),
            // because Win32 RegisterHotKey is global to Winsta0 and would steal Alt+Space from the Default desktop!
            if (currentDesktop.StartsWith("exebox", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(previewOutPath))
            {
                Win32Interop.DiagnosticLog("Detected launch on sandboxed exebox desktop without --render-preview; forwarding wakeup to Default desktop and exiting.");
                try
                {
                    using var evt = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
                    evt.Set();
                    Win32Interop.PostMessageW(Win32Interop.HWND_BROADCAST, Win32Interop.WM_TNLAUNCHER_SHOWME, IntPtr.Zero, IntPtr.Zero);
                }
                catch
                {
                    // Ignore wakeup errors
                }
                Shutdown();
                return;
            }

            if (string.IsNullOrWhiteSpace(previewOutPath))
            {
                _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
                _ownsMutex = createdNew;
                _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);

                if (!createdNew)
                {
                    Win32Interop.DiagnosticLog("Existing instance detected; transferring foreground rights and signaling wakeup.");
                    Win32Interop.AllowSetForegroundWindow(Win32Interop.ASFW_ANY);
                    _showWindowEvent.Set();
                    Win32Interop.PostMessageW(Win32Interop.HWND_BROADCAST, Win32Interop.WM_TNLAUNCHER_SHOWME, IntPtr.Zero, IntPtr.Zero);
                    Shutdown();
                    return;
                }
            }

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;

            mainWindow.Show();
            if (startHiddenInTray)
            {
                mainWindow.HideToTray();
            }
            else
            {
                mainWindow.ShowAndFocusLauncher();
            }

            if (!string.IsNullOrWhiteSpace(previewOutPath))
            {
                mainWindow.Dispatcher.BeginInvoke(new Action(() =>
                {
                    mainWindow.ExportWindowPreviewPng(previewOutPath);
                    Shutdown();
                }), System.Windows.Threading.DispatcherPriority.ContextIdle);
                return;
            }

            // Listen for subsequent launches to activate the existing window
            _ipcCts = new CancellationTokenSource();
            var token = _ipcCts.Token;
            Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    if (_showWindowEvent != null && _showWindowEvent.WaitOne(400))
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (MainWindow is MainWindow mw)
                            {
                                Win32Interop.DiagnosticLog("Wakeup event received via EventWaitHandle -> ShowAndFocusLauncher()");
                                mw.ShowAndFocusLauncher();
                            }
                        }));
                    }
                }
            }, token);
        }

        public static void ApplyTheme(bool dark)
        {
            var res = Current.Resources;
            if (!dark)
            {
                // TNBuilder Default Professional Light Theme
                SetBrush(res, "BgBrush", "#EEF1F5");
                SetBrush(res, "PanelBrush", "#FFFFFF");
                SetBrush(res, "PanelAltBrush", "#F5F7FA");
                SetBrush(res, "PanelHoverBrush", "#EAEEF4");
                SetBrush(res, "TextBrush", "#1C2430");
                SetBrush(res, "MutedBrush", "#5C6878");
                SetBrush(res, "BorderBrush", "#D4DCE6");
                SetBrush(res, "BorderStrongBrush", "#B8C4D4");
                SetBrush(res, "AccentBrush", "#0F62FE");
                SetBrush(res, "AccentSoftBrush", "#E0EDFF");
                SetBrush(res, "AccentBorderBrush", "#97C1FF");
                SetBrush(res, "SuccessBrush", "#198038");
                SetBrush(res, "SuccessSoftBrush", "#DEFBE6");
                SetBrush(res, "DangerBrush", "#DA1E28");
                SetBrush(res, "DangerSoftBrush", "#FFF1F1");
                SetBrush(res, "TechNapaOrangeBrush", "#EA670C");
                SetBrush(res, "TechNapaOrangeSoftBrush", "#FFF3EB");
            }
            else
            {
                // TNBuilder Sober Dark Theme (#16191e / #20252d)
                SetBrush(res, "BgBrush", "#16191E");
                SetBrush(res, "PanelBrush", "#20252D");
                SetBrush(res, "PanelAltBrush", "#1B1F26");
                SetBrush(res, "PanelHoverBrush", "#282E38");
                SetBrush(res, "TextBrush", "#E6EAF0");
                SetBrush(res, "MutedBrush", "#8C98A9");
                SetBrush(res, "BorderBrush", "#2E3642");
                SetBrush(res, "BorderStrongBrush", "#3E4856");
                SetBrush(res, "AccentBrush", "#4589FF");
                SetBrush(res, "AccentSoftBrush", "#1D3052");
                SetBrush(res, "AccentBorderBrush", "#2F548F");
                SetBrush(res, "SuccessBrush", "#42BE65");
                SetBrush(res, "SuccessSoftBrush", "#143321");
                SetBrush(res, "DangerBrush", "#FA4D56");
                SetBrush(res, "DangerSoftBrush", "#3B181C");
                SetBrush(res, "TechNapaOrangeBrush", "#F27B24");
                SetBrush(res, "TechNapaOrangeSoftBrush", "#382214");
            }
        }

        private static void SetBrush(ResourceDictionary res, string key, string hex)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            res[key] = new SolidColorBrush(color);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _ipcCts?.Cancel();
            try
            {
                if (_ownsMutex)
                {
                    _singleInstanceMutex?.ReleaseMutex();
                    _ownsMutex = false;
                }
                _singleInstanceMutex?.Dispose();
                _showWindowEvent?.Dispose();
            }
            catch
            {
                // Ignore mutex release on exit
            }
            base.OnExit(e);
        }
    }
}
