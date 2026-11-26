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

        // Charte TN v2 : thème clair/sombre puis couleurs de contraste choisies dans les Options.
        public static void ApplyTheme(Models.LauncherConfig config) =>
            ApplyTheme(config.DarkTheme, config.AccentColor, config.BannerColor, config.AccentTextColor);

        public static void ApplyTheme(bool dark, string? accentHex, string? bannerHex, string? accentTextHex)
        {
            ApplyBasePalette(dark);
            var res = Current.Resources;

            if (TryParseColor(accentHex, out var accent))
            {
                res["AccentBrush"] = Solid(accent);
                res["AccentHoverBrush"] = Solid(Mix(accent, Colors.Black, dark ? 0.12 : 0.18));
                var panel = ((SolidColorBrush)res["PanelBrush"]).Color;
                res["AccentSoftBrush"] = Solid(Mix(panel, accent, dark ? 0.28 : 0.13));
                res["AccentTextBrush"] = Solid(ReadableOn(accent));
            }

            // Couleur imposée pour le texte et les icônes sur l'accent (ex. orange + blanc)
            if (TryParseColor(accentTextHex, out var accentText))
                res["AccentTextBrush"] = Solid(accentText);

            if (TryParseColor(bannerHex, out var banner))
            {
                // Bandeau personnalisé : texte blanc/noir selon le contraste, méta atténuée, filet décalé de 10 %
                bool lightBanner = ReadableOn(banner) != Colors.White;
                var text = lightBanner ? Color.FromRgb(0x1C, 0x24, 0x30) : Colors.White;
                var shift = lightBanner ? Colors.Black : Colors.White;
                res["BannerBrush"] = Solid(banner);
                res["BannerTextBrush"] = Solid(text);
                res["BannerMutedBrush"] = Solid(Mix(text, banner, 0.30));
                res["BannerBorderBrush"] = Solid(Mix(banner, shift, 0.10));
                res["BannerButtonBrush"] = Solid(Colors.Transparent);
                res["BannerButtonHoverBrush"] = Solid(Mix(banner, shift, 0.12));
            }
        }

        public static bool TryParseColor(string? hex, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string h = hex.Trim();
            if (!h.StartsWith('#')) h = "#" + h;
            if (h.Length != 7) return false;
            try
            {
                color = (Color)ColorConverter.ConvertFromString(h);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string NormalizeColor(string? text) =>
            TryParseColor(text, out var c) ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : string.Empty;

        private static double Luminance(Color c)
        {
            static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }

        // Blanc ou noir selon le meilleur contraste (WCAG) sur la couleur donnée
        private static Color ReadableOn(Color bg)
        {
            double l = Luminance(bg);
            double contrastWhite = 1.05 / (l + 0.05);
            double contrastBlack = (l + 0.05) / 0.05;
            return contrastWhite >= contrastBlack ? Colors.White : Color.FromRgb(0x16, 0x18, 0x1D);
        }

        private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));

        private static SolidColorBrush Solid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static void ApplyBasePalette(bool dark)
        {
            var res = Current.Resources;
            if (dark)
            {
                SetBrush(res, "BgBrush", "#16191E");
                SetBrush(res, "PanelBrush", "#20252D");
                SetBrush(res, "PanelAltBrush", "#1B1F26");
                SetBrush(res, "PanelHoverBrush", "#2A313C");
                SetBrush(res, "TextBrush", "#E6ECF5");
                SetBrush(res, "MutedBrush", "#94A3B8");
                SetBrush(res, "BorderBrushKey", "#2E3744");
                SetBrush(res, "BorderStrongBrush", "#3E4A5B");
                SetBrush(res, "AccentBrush", "#3B82F6");
                SetBrush(res, "AccentHoverBrush", "#2563EB");
                SetBrush(res, "AccentSoftBrush", "#1E3A5F");
                SetBrush(res, "AccentTextBrush", "#FFFFFF");
                SetBrush(res, "SuccessBrush", "#22C55E");
                SetBrush(res, "SuccessSoftBrush", "#143824");
                SetBrush(res, "DangerBrush", "#EF4444");
                SetBrush(res, "DangerSoftBrush", "#3F1A1D");
                SetBrush(res, "WarningBrush", "#F97316");
                SetBrush(res, "WarningSoftBrush", "#3D2412");
                SetBrush(res, "BannerBrush", "#1B1F26");
                SetBrush(res, "BannerTextBrush", "#E6ECF5");
                SetBrush(res, "BannerMutedBrush", "#94A3B8");
                SetBrush(res, "BannerBorderBrush", "#2E3744");
                res["BannerButtonBrush"] = Solid(Colors.Transparent);
                res["BannerButtonHoverBrush"] = Solid(Mix(Color.FromRgb(0x1B, 0x1F, 0x26), Colors.White, 0.12));
                SetBrush(res, "PillBrush", "#2A303A");
                SetBrush(res, "PillHoverBrush", "#353C48");
                SetBrush(res, "CardBorderBrush", "#2E3744");
            }
            else
            {
                SetBrush(res, "BgBrush", "#EEF1F5");
                SetBrush(res, "PanelBrush", "#FFFFFF");
                SetBrush(res, "PanelAltBrush", "#F5F7FA");
                SetBrush(res, "PanelHoverBrush", "#EAEEF4");
                SetBrush(res, "TextBrush", "#1C2430");
                SetBrush(res, "MutedBrush", "#5C6878");
                SetBrush(res, "BorderBrushKey", "#D4DCE6");
                SetBrush(res, "BorderStrongBrush", "#B8C4D4");
                SetBrush(res, "AccentBrush", "#0F62FE");
                SetBrush(res, "AccentHoverBrush", "#0043CE");
                SetBrush(res, "AccentSoftBrush", "#E0EDFF");
                SetBrush(res, "AccentTextBrush", "#FFFFFF");
                SetBrush(res, "SuccessBrush", "#198038");
                SetBrush(res, "SuccessSoftBrush", "#DEFBE6");
                SetBrush(res, "DangerBrush", "#DA1E28");
                SetBrush(res, "DangerSoftBrush", "#FFD7D9");
                SetBrush(res, "WarningBrush", "#EA670C");
                SetBrush(res, "WarningSoftBrush", "#FFF1E6");
                SetBrush(res, "BannerBrush", "#F5F7FA");
                SetBrush(res, "BannerTextBrush", "#1C2430");
                SetBrush(res, "BannerMutedBrush", "#5C6878");
                SetBrush(res, "BannerBorderBrush", "#E3E8EF");
                res["BannerButtonBrush"] = Solid(Colors.Transparent);
                res["BannerButtonHoverBrush"] = Solid(Mix(Color.FromRgb(0xF5, 0xF7, 0xFA), Colors.Black, 0.12));
                SetBrush(res, "PillBrush", "#F0F2F5");
                SetBrush(res, "PillHoverBrush", "#E3E7ED");
                SetBrush(res, "CardBorderBrush", "#E3E8EF");
            }
        }

        private static void SetBrush(ResourceDictionary res, string key, string hex)
        {
            res[key] = Solid((Color)ColorConverter.ConvertFromString(hex));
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
