using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TNLauncher.Models;
using TNLauncher.Services;

namespace TNLauncher
{
    public partial class MainWindow : Window
    {
        private readonly LauncherCatalogService _catalog = new();
        private readonly DispatcherTimer _foregroundTrackerTimer;
        private HwndSource? _hwndSource;
        private IntPtr _keyboardHookHandle = IntPtr.Zero;
        private Win32Interop.LowLevelKeyboardProc? _keyboardProc;
        private Win32Interop.NOTIFYICONDATAW _trayData;
        private bool _trayRegistered;
        private IntPtr _trayHIcon = IntPtr.Zero;

        private string _activeTab = "recents";
        private LauncherItem? _editingItem;
        private bool _isCreatingNewItem;
        private bool _isSyncingSettingsUi;
        private bool _isModalDialogOpen;
        private bool _isExplicitExit;
        private bool _isHotKeyRegistered;
        private bool _hotkeyKeyPhysicallyDown;
        private DateTime _lastToggleTime = DateTime.MinValue;

        private const int HOTKEY_ID = 9001;
        private const int HOTKEY_ID_ALTGR = 9002;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_KEYMENU = 0xF100;

        public MainWindow()
        {
            InitializeComponent();

            _catalog.InitializeFast();
            App.ApplyTheme(_catalog.Config);
            RestoreWindowPlacement();
            UpdateThemeLabel();
            UpdateRightDockVisibility();
            SyncSettingsControlsFromConfig();

            _foregroundTrackerTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2.5)
            };
            _foregroundTrackerTimer.Tick += ForegroundTrackerTimer_Tick;
            _foregroundTrackerTimer.Start();

            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);

            InstallGlobalHotkeyAndHook();
            InitializeSystemTray(hwnd);

            SetActiveTab("recents");
            SearchTextBox.Focus();

            // Complete full Start Menu / Recent .lnk indexing asynchronously right after initial render
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _catalog.CompleteDeferredScan();
                RefreshList();
            }), DispatcherPriority.Background);
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_isExplicitExit)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            SaveWindowPlacement();
            base.OnClosing(e);
        }

        // =====================================================================
        // TAILLE ET POSITION DE LA FENÊTRE (charte TN v2)
        // =====================================================================
        private void RestoreWindowPlacement()
        {
            var cfg = _catalog.Config;
            if (double.IsNaN(cfg.WindowWidth) || double.IsNaN(cfg.WindowHeight) ||
                double.IsNaN(cfg.WindowLeft) || double.IsNaN(cfg.WindowTop) ||
                cfg.WindowWidth <= 0 || cfg.WindowHeight <= 0)
                return; // Premier lancement : taille par défaut, fenêtre centrée

            var work = SystemParameters.WorkArea;
            double w = Math.Min(Math.Max(MinWidth, cfg.WindowWidth), Math.Max(MinWidth, work.Width));
            double h = Math.Min(Math.Max(MinHeight, cfg.WindowHeight), Math.Max(MinHeight, work.Height));
            double left = cfg.WindowLeft;
            double top = cfg.WindowTop;

            // Position plus visible (écran débranché, résolution changée) : recentrer sur l'écran principal
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                  SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var titleStrip = new Rect(left + 40, top, Math.Max(1, w - 80), 30);
            if (!screen.IntersectsWith(titleStrip))
            {
                left = work.Left + (work.Width - w) / 2;
                top = work.Top + (work.Height - h) / 2;
            }

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
            Width = w;
            Height = h;
            if (cfg.WindowMaximized)
                WindowState = WindowState.Maximized;
        }

        private void SaveWindowPlacement()
        {
            if (!IsLoaded) return;
            // Agrandie ou réduite : enregistrer les dimensions normales
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return;
            var cfg = _catalog.Config;
            cfg.WindowLeft = bounds.Left;
            cfg.WindowTop = bounds.Top;
            cfg.WindowWidth = bounds.Width;
            cfg.WindowHeight = bounds.Height;
            cfg.WindowMaximized = WindowState == WindowState.Maximized;
            _catalog.SaveConfig();
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            _foregroundTrackerTimer.Stop();
            UninstallGlobalHotkeyAndHook();
            RemoveSystemTray();
        }

        private void ForegroundTrackerTimer_Tick(object? sender, EventArgs e)
        {
            if (!IsVisible)
            {
                _catalog.TrackActiveForegroundWindow();
            }
        }

        // =====================================================================
        // GLOBAL HOTKEY (Alt+Space) & LOW-LEVEL KEYBOARD HOOK
        // =====================================================================
        private void InstallGlobalHotkeyAndHook()
        {
            UninstallGlobalHotkeyAndHook();

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                bool ok = Win32Interop.RegisterHotKey(
                    hwnd,
                    HOTKEY_ID,
                    _catalog.Config.HotkeyModifiers | Win32Interop.MOD_NOREPEAT,
                    _catalog.Config.HotkeyVirtualKey);

                if (!ok)
                {
                    ok = Win32Interop.RegisterHotKey(
                        hwnd,
                        HOTKEY_ID,
                        _catalog.Config.HotkeyModifiers,
                        _catalog.Config.HotkeyVirtualKey);
                }

                _isHotKeyRegistered = ok;
                int regErr = ok ? 0 : Marshal.GetLastWin32Error();

                // Also register AltGr (MOD_ALT | MOD_CONTROL) when the shortcut uses Alt without Ctrl,
                // so French/Belgian AZERTY Right AltGr+Space also triggers TNLauncher seamlessly.
                bool reqAlt = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_ALT) != 0;
                bool reqCtrl = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_CONTROL) != 0;
                if (reqAlt && !reqCtrl)
                {
                    Win32Interop.RegisterHotKey(
                        hwnd,
                        HOTKEY_ID_ALTGR,
                        _catalog.Config.HotkeyModifiers | Win32Interop.MOD_CONTROL | Win32Interop.MOD_NOREPEAT,
                        _catalog.Config.HotkeyVirtualKey);
                }

                Win32Interop.DiagnosticLog($"RegisterHotKey('{_catalog.Config.HotkeyDisplay}', mod=0x{_catalog.Config.HotkeyModifiers:X}, vk=0x{_catalog.Config.HotkeyVirtualKey:X}) => ok={ok} (err={regErr})");
            }

            _keyboardProc = KeyboardHookCallback;
            IntPtr hMod = Win32Interop.GetModuleHandle(null);
            _keyboardHookHandle = Win32Interop.SetWindowsHookEx(
                Win32Interop.WH_KEYBOARD_LL,
                _keyboardProc,
                hMod,
                0);

            int hookErr = _keyboardHookHandle != IntPtr.Zero ? 0 : Marshal.GetLastWin32Error();
            Win32Interop.DiagnosticLog($"SetWindowsHookEx(WH_KEYBOARD_LL) => handle=0x{_keyboardHookHandle:X} (err={hookErr})");

            TopbarHotkeyText.Text = _catalog.Config.HotkeyDisplay;
            StatusRightText.Text = $"Résident dans la barre système ({_catalog.Config.HotkeyDisplay})";
        }

        private void UninstallGlobalHotkeyAndHook()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                Win32Interop.UnregisterHotKey(hwnd, HOTKEY_ID);
                Win32Interop.UnregisterHotKey(hwnd, HOTKEY_ID_ALTGR);
            }
            _isHotKeyRegistered = false;
            _hotkeyKeyPhysicallyDown = false;

            if (_keyboardHookHandle != IntPtr.Zero)
            {
                Win32Interop.UnhookWindowsHookEx(_keyboardHookHandle);
                _keyboardHookHandle = IntPtr.Zero;
            }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == Win32Interop.WM_KEYUP || msg == Win32Interop.WM_SYSKEYUP)
                {
                    var upStruct = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
                    if (upStruct.vkCode == _catalog.Config.HotkeyVirtualKey ||
                        upStruct.vkCode == Win32Interop.VK_MENU ||
                        upStruct.vkCode == Win32Interop.VK_LMENU ||
                        upStruct.vkCode == Win32Interop.VK_RMENU)
                    {
                        _hotkeyKeyPhysicallyDown = false;
                    }
                }
                else if (msg == Win32Interop.WM_KEYDOWN || msg == Win32Interop.WM_SYSKEYDOWN)
                {
                    var hookStruct = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
                    if (hookStruct.vkCode == _catalog.Config.HotkeyVirtualKey)
                    {
                        // Check LLKHF_ALTDOWN (0x20) + WM_SYSKEYDOWN as well as GetAsyncKeyState
                        bool altDown = (hookStruct.flags & 0x20) != 0 ||
                                       msg == Win32Interop.WM_SYSKEYDOWN ||
                                       (Win32Interop.GetAsyncKeyState(Win32Interop.VK_MENU) & 0x8000) != 0 ||
                                       (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LMENU) & 0x8000) != 0 ||
                                       (Win32Interop.GetAsyncKeyState(Win32Interop.VK_RMENU) & 0x8000) != 0;

                        bool ctrlDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_CONTROL) & 0x8000) != 0 ||
                                        (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LCONTROL) & 0x8000) != 0 ||
                                        (Win32Interop.GetAsyncKeyState(Win32Interop.VK_RCONTROL) & 0x8000) != 0;

                        bool shiftDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_SHIFT) & 0x8000) != 0 ||
                                         (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LSHIFT) & 0x8000) != 0 ||
                                         (Win32Interop.GetAsyncKeyState(Win32Interop.VK_RSHIFT) & 0x8000) != 0;

                        bool winDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LWIN) & 0x8000) != 0 ||
                                       (Win32Interop.GetAsyncKeyState(Win32Interop.VK_RWIN) & 0x8000) != 0;

                        bool reqAlt = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_ALT) != 0;
                        bool reqCtrl = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_CONTROL) != 0;
                        bool reqShift = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_SHIFT) != 0;

                        // Allow either standard modifier match OR AltGr (Ctrl+Alt when Alt is requested on AZERTY)
                        bool ctrlMatches = (ctrlDown == reqCtrl) || (reqAlt && !reqCtrl && altDown && ctrlDown);

                        if (!winDown && altDown == reqAlt && ctrlMatches && shiftDown == reqShift)
                        {
                            if (!_hotkeyKeyPhysicallyDown)
                            {
                                _hotkeyKeyPhysicallyDown = true;
                                Dispatcher.BeginInvoke(new Action(ToggleLauncherFromHotkey));
                            }

                            // When RegisterHotKey is active in the kernel, pass to CallNextHookEx so win32k
                            // natively matches RegisterHotKey, grants SetForegroundWindow rights, and suppresses SC_KEYMENU.
                            // When RegisterHotKey failed, swallow the key here in WH_KEYBOARD_LL as fallback.
                            if (!_isHotKeyRegistered)
                            {
                                return (IntPtr)1;
                            }
                        }
                    }
                }
            }

            return Win32Interop.CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
        }

        private void ToggleLauncherFromHotkey()
        {
            if ((DateTime.UtcNow - _lastToggleTime).TotalMilliseconds < 250)
                return;
            _lastToggleTime = DateTime.UtcNow;

            // Since TNLauncher is a Topmost overlay window, if it is visible on screen (even if unfocused),
            // pressing Alt+Space must hide it; if hidden/minimized, pressing Alt+Space must show and focus it.
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                Win32Interop.DiagnosticLog("ToggleLauncherFromHotkey -> HideToTray()");
                HideToTray();
            }
            else
            {
                Win32Interop.DiagnosticLog("ToggleLauncherFromHotkey -> ShowAndFocusLauncher()");
                ShowAndFocusLauncher();
            }
        }

        public void ShowAndFocusLauncher()
        {
            _catalog.TrackActiveForegroundWindow();

            if (!IsVisible)
            {
                Show();
            }
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            // Reset to default view (Recents) and clear query for fast fresh launch
            if (!string.IsNullOrEmpty(SearchTextBox.Text))
            {
                SearchTextBox.Text = string.Empty;
            }
            SetActiveTab("recents");

            Topmost = false;
            Topmost = true;
            Activate();
            Win32Interop.ForceActivateWindow(this);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                SearchTextBox.Focus();
                Keyboard.Focus(SearchTextBox);
                SearchTextBox.SelectAll();
            }), DispatcherPriority.Input);
        }

        public void HideToTray()
        {
            if (IsVisible)
            {
                SaveWindowPlacement();
            }
            Hide();
        }

        // =====================================================================
        // SYSTEM TRAY ICON & NATIVE CONTEXT MENU
        // =====================================================================
        private void InitializeSystemTray(IntPtr hwnd)
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    _trayHIcon = Win32Interop.ExtractIconW(IntPtr.Zero, exePath, 0);
                }

                _trayData = new Win32Interop.NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
                    hWnd = hwnd,
                    uID = 1,
                    uFlags = Win32Interop.NIF_MESSAGE | Win32Interop.NIF_ICON | Win32Interop.NIF_TIP,
                    uCallbackMessage = Win32Interop.WM_TRAYICON,
                    hIcon = _trayHIcon,
                    szTip = $"TNLauncher — Appuyez sur {_catalog.Config.HotkeyDisplay}"
                };

                _trayRegistered = Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_ADD, ref _trayData);
            }
            catch
            {
                // Ignore tray error
            }
        }

        private void RemoveSystemTray()
        {
            if (_trayRegistered)
            {
                Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_DELETE, ref _trayData);
                _trayRegistered = false;
            }
            if (_trayHIcon != IntPtr.Zero)
            {
                Win32Interop.DestroyIcon(_trayHIcon);
                _trayHIcon = IntPtr.Zero;
            }
        }

        private void ShowTrayContextMenu()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            IntPtr hMenu = Win32Interop.CreatePopupMenu();
            if (hMenu == IntPtr.Zero) return;

            try
            {
                Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, (UIntPtr)1, $"Ouvrir TNLauncher ({_catalog.Config.HotkeyDisplay})");
                Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, (UIntPtr)2, "Ajouter un raccourci personnalisé...");
                Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, (UIntPtr)3, "Options & Paramètres");
                Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_SEPARATOR, UIntPtr.Zero, null);
                Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, (UIntPtr)4, "Réindexer les applications");
                Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_SEPARATOR, UIntPtr.Zero, null);
                Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, (UIntPtr)5, "Quitter TNLauncher");

                Win32Interop.GetCursorPos(out var pt);
                Win32Interop.SetForegroundWindow(hwnd);

                int cmd = Win32Interop.TrackPopupMenuEx(
                    hMenu,
                    Win32Interop.TPM_RETURNCMD | Win32Interop.TPM_RIGHTBUTTON | Win32Interop.TPM_BOTTOMALIGN,
                    pt.X,
                    pt.Y,
                    hwnd,
                    IntPtr.Zero);

                switch (cmd)
                {
                    case 1:
                        ShowAndFocusLauncher();
                        break;
                    case 2:
                        ShowAndFocusLauncher();
                        StartNewCustomItemMode();
                        break;
                    case 3:
                        ShowAndFocusLauncher();
                        OpenSettingsPanel();
                        break;
                    case 4:
                        _catalog.RebuildCatalog();
                        RefreshList();
                        break;
                    case 5:
                        _isExplicitExit = true;
                        Application.Current.Shutdown();
                        break;
                }
            }
            finally
            {
                Win32Interop.DestroyMenu(hMenu);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32Interop.WM_HOTKEY)
            {
                int hkId = wParam.ToInt32();
                if (hkId == HOTKEY_ID || hkId == HOTKEY_ID_ALTGR)
                {
                    Win32Interop.DiagnosticLog($"WM_HOTKEY received (id={hkId})");
                    ToggleLauncherFromHotkey();
                    handled = true;
                }
            }
            else if (msg == (int)Win32Interop.WM_TNLAUNCHER_SHOWME)
            {
                Win32Interop.DiagnosticLog("WM_TNLAUNCHER_SHOWME received in WndProc -> ShowAndFocusLauncher()");
                ShowAndFocusLauncher();
                handled = true;
            }
            else if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_KEYMENU)
            {
                // Suppress default Win32 Alt/Alt+Space system menu popup inside TNLauncher
                handled = true;
            }
            else if (msg == Win32Interop.WM_TRAYICON)
            {
                int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
                if (mouseMsg == Win32Interop.WM_LBUTTONUP || mouseMsg == Win32Interop.WM_LBUTTONDBLCLK)
                {
                    ShowAndFocusLauncher();
                    handled = true;
                }
                else if (mouseMsg == Win32Interop.WM_RBUTTONUP || mouseMsg == Win32Interop.WM_CONTEXTMENU)
                {
                    ShowTrayContextMenu();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        // =====================================================================
        // FILTERING, TABS & LIST SYNCHRONIZATION
        // =====================================================================
        private bool _isSyncingNav;

        private void SetActiveTab(string tab)
        {
            _activeTab = tab;

            _isSyncingNav = true;
            try
            {
                RadioButton radio = tab switch
                {
                    "pinned" => NavPinned,
                    "technapa" => NavTechNapa,
                    "custom" => NavCustom,
                    "all" => NavAll,
                    _ => NavRecents
                };
                radio.IsChecked = true;
            }
            finally
            {
                _isSyncingNav = false;
            }

            RefreshList();
        }

        private void NavRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingNav || !IsInitialized) return;
            string tab = sender == NavPinned ? "pinned"
                : sender == NavTechNapa ? "technapa"
                : sender == NavCustom ? "custom"
                : sender == NavAll ? "all"
                : "recents";
            SetActiveTab(tab);
            SearchTextBox.Focus();
        }

        private void CategoryFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            RefreshList();
            SearchTextBox.Focus();
        }

        private void RefreshList()
        {
            if (AppsListBox == null || CategoryFilterCombo == null) return;

            string query = SearchTextBox.Text ?? string.Empty;
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
            ClearSearchButton.Visibility = string.IsNullOrEmpty(query) ? Visibility.Collapsed : Visibility.Visible;

            var filtered = _catalog.FilterItems(query, _activeTab);

            // Filtre par catégorie (les lignes d'action, ex. calcul, restent visibles)
            string category = (CategoryFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            if (!string.IsNullOrEmpty(category))
            {
                filtered = filtered
                    .Where(i => i.IsActionRow || string.Equals(i.Category, category, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                for (int i = 0; i < filtered.Count; i++)
                {
                    filtered[i].ShortcutHint = i < 9 ? $"Alt+{i + 1}" : string.Empty;
                }
            }

            AppsListBox.ItemsSource = filtered;

            int pinnedCount = _catalog.AllItems.Count(i => i.IsPinned && !i.IsHidden);
            int totalCount = _catalog.AllItems.Count(i => !i.IsHidden);
            NavPinned.Content = $"Épinglées ({pinnedCount})";
            NavAll.Content = $"Toutes les applications ({totalCount})";
            TxtBannerMeta.Text = $"{totalCount} applications indexées · {pinnedCount} épinglées";

            EmptyStatePanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            ViewTitleText.Text = !string.IsNullOrEmpty(query)
                ? "Résultats de la recherche"
                : _activeTab switch
                {
                    "recents" => "Dernières applications lancées",
                    "pinned" => "Applications épinglées",
                    "technapa" => "Suite TechNapa (C:\\App)",
                    "custom" => "Raccourcis personnalisés & alias",
                    _ => "Catalogue complet"
                };

            FilterSummaryText.Text = string.IsNullOrEmpty(query)
                ? $"{filtered.Count} affichées"
                : $"{filtered.Count} sur {totalCount}";

            if (filtered.Count > 0)
            {
                AppsListBox.SelectedIndex = 0;
                AppsListBox.ScrollIntoView(filtered[0]);
            }
            else if (!_isCreatingNewItem)
            {
                PopulateEditor(null);
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshList();
        }

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchTextBox.Text = string.Empty;
            SearchTextBox.Focus();
        }

        // =====================================================================
        // LAUNCHING & ITEM ACTIONS
        // =====================================================================
        private void LaunchItem(LauncherItem? item, bool forceAdmin = false)
        {
            if (item == null) return;

            // Special calculator action row
            if (item.TargetPath.StartsWith("calc:", StringComparison.OrdinalIgnoreCase))
            {
                string val = item.TargetPath.Substring(5);
                Clipboard.SetText(val);
                SetStatus($"Résultat « {val} » copié dans le presse-papiers !");
                return;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = item.TargetPath,
                    Arguments = item.Arguments ?? string.Empty,
                    UseShellExecute = true
                };

                if (!string.IsNullOrWhiteSpace(item.WorkingDirectory) && Directory.Exists(item.WorkingDirectory))
                {
                    psi.WorkingDirectory = item.WorkingDirectory;
                }
                else if (File.Exists(item.TargetPath))
                {
                    psi.WorkingDirectory = Path.GetDirectoryName(item.TargetPath) ?? string.Empty;
                }

                bool elevate = forceAdmin || item.RunAsAdmin;
                // S-05 : une entrée enregistrée dont la cible ou les arguments n'ont pas été validés
                // pour l'administrateur (nouvelle entrée, ou config.json modifié hors de l'appli) est confirmée.
                bool needsAdminApproval = elevate && !item.IsActionRow && !_catalog.IsAdminLaunchApproved(item);
                if (elevate)
                {
                    if (needsAdminApproval && !ConfirmAdminLaunch(item))
                    {
                        SetStatus($"Lancement administrateur de {item.Name} annulé.");
                        return;
                    }
                    psi.Verb = "runas";
                }

                Process.Start(psi);

                if (needsAdminApproval)
                {
                    // Validé et lancé (UAC acceptée) : enregistré avec RecordLaunch ci-dessous
                    _catalog.ApproveAdminLaunch(item);
                }

                if (_catalog.Config.CloseAfterLaunch)
                {
                    HideToTray();
                }

                if (!item.IsActionRow)
                {
                    _catalog.RecordLaunch(item);
                }

                SetStatus($"Lancé : {item.Name}");

                if (!_catalog.Config.CloseAfterLaunch)
                {
                    RefreshList();
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Erreur au lancement de {item.Name} : {ex.Message}", isError: true);
            }
        }

        private bool ConfirmAdminLaunch(LauncherItem item)
        {
            string args = string.IsNullOrWhiteSpace(item.Arguments) ? "(aucun)" : item.Arguments;
            string message =
                $"« {item.Name} » va être lancé en tant qu'administrateur.\n\n" +
                $"Programme : {item.TargetPath}\n" +
                $"Arguments : {args}\n\n" +
                "Cette commande n'a pas encore été validée pour l'administrateur, ou elle a changé depuis. " +
                "Vérifiez-la avant de continuer.\n\nLancer en administrateur ?";

            _isModalDialogOpen = true;
            try
            {
                return MessageBox.Show(this, message, "TNLauncher — Confirmer le lancement administrateur",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            finally
            {
                _isModalDialogOpen = false;
            }
        }

        private void LaunchSelected_Click(object sender, RoutedEventArgs e)
        {
            LaunchItem(AppsListBox.SelectedItem as LauncherItem, forceAdmin: false);
        }

        private void LaunchAdminSelected_Click(object sender, RoutedEventArgs e)
        {
            LaunchItem(AppsListBox.SelectedItem as LauncherItem, forceAdmin: true);
        }

        private void AppsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (AppsListBox.SelectedItem is LauncherItem item)
            {
                LaunchItem(item, forceAdmin: false);
            }
        }

        private void RowLaunchButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is LauncherItem item)
            {
                LaunchItem(item, forceAdmin: false);
            }
        }

        private void RowPinButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is LauncherItem item)
            {
                item.IsPinned = !item.IsPinned;
                _catalog.SaveConfig();
                SetStatus(item.IsPinned ? $"« {item.Name} » épinglé en favori." : $"« {item.Name} » retiré des favoris.");
                RefreshList();
            }
        }

        private void TogglePinSelected_Click(object sender, RoutedEventArgs e)
        {
            if (AppsListBox.SelectedItem is LauncherItem item && !item.IsActionRow)
            {
                item.IsPinned = !item.IsPinned;
                _catalog.SaveConfig();
                SetStatus(item.IsPinned ? $"« {item.Name} » épinglé en favori." : $"« {item.Name} » retiré des favoris.");
                RefreshList();
            }
        }

        private void OpenFolderSelected_Click(object sender, RoutedEventArgs e)
        {
            var item = (AppsListBox.SelectedItem as LauncherItem) ?? _editingItem;
            if (item == null || string.IsNullOrWhiteSpace(item.TargetPath))
                return;

            try
            {
                if (File.Exists(item.TargetPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{item.TargetPath}\"",
                        UseShellExecute = true
                    });
                    SetStatus($"Dossier ouvert pour {item.Name}");
                }
                else if (Directory.Exists(item.TargetPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{item.TargetPath}\"",
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Impossible d'ouvrir le dossier : {ex.Message}", isError: true);
            }
        }

        // =====================================================================
        // RIGHT DOCK: ITEM INSPECTOR & CUSTOMIZATION EDITOR
        // =====================================================================
        private void AppsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isCreatingNewItem)
                return;

            if (AppsListBox.SelectedItem is LauncherItem item && !item.IsActionRow)
            {
                PopulateEditor(item);
            }
        }

        private void PopulateEditor(LauncherItem? item)
        {
            _editingItem = item;
            _isCreatingNewItem = false;

            if (item == null)
            {
                EditorHeaderTitle.Text = "Personnaliser l'application";
                EditorPreviewIcon.Source = null;
                EditorPreviewName.Text = "Aucune sélection";
                EditorPreviewStats.Text = "Sélectionnez une ligne ou cliquez sur + Nouveau";
                EditNameBox.Text = string.Empty;
                EditAliasBox.Text = string.Empty;
                EditTargetBox.Text = string.Empty;
                EditArgsBox.Text = string.Empty;
                EditPinnedCheck.IsChecked = false;
                EditAdminCheck.IsChecked = false;
                return;
            }

            EditorHeaderTitle.Text = "Personnaliser l'application";
            EditorPreviewIcon.Source = item.IconImage;
            EditorPreviewName.Text = item.Name;
            EditorPreviewStats.Text = item.LaunchStatsText;

            EditNameBox.Text = item.Name;
            EditAliasBox.Text = item.Alias;
            EditTargetBox.Text = item.TargetPath;
            EditArgsBox.Text = item.Arguments;
            EditPinnedCheck.IsChecked = item.IsPinned;
            EditAdminCheck.IsChecked = item.RunAsAdmin;

            SelectComboByText(EditCategoryCombo, item.Category);
        }

        private void StartNewCustomItemMode()
        {
            if (!_catalog.Config.ShowRightDock)
            {
                _catalog.Config.ShowRightDock = true;
                UpdateRightDockVisibility();
            }

            DetailTabs.SelectedItem = ItemEditorTab;

            _editingItem = null;
            _isCreatingNewItem = true;

            EditorHeaderTitle.Text = "Nouveau raccourci personnalisé";
            EditorPreviewIcon.Source = null;
            EditorPreviewName.Text = "Nouvelle entrée";
            EditorPreviewStats.Text = "Application, script, dossier ou URL";

            EditNameBox.Text = string.Empty;
            EditAliasBox.Text = string.Empty;
            EditTargetBox.Text = string.Empty;
            EditArgsBox.Text = string.Empty;
            SelectComboByText(EditCategoryCombo, "Personnalisé");
            EditPinnedCheck.IsChecked = true;
            EditAdminCheck.IsChecked = false;

            EditNameBox.Focus();
        }

        private void NewCustomItem_Click(object sender, RoutedEventArgs e)
        {
            StartNewCustomItemMode();
        }

        private void BrowseTargetFile_Click(object sender, RoutedEventArgs e)
        {
            _isModalDialogOpen = true;
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = "Sélectionner une application ou un script",
                    Filter = "Applications & Scripts (*.exe;*.bat;*.cmd;*.ps1;*.lnk)|*.exe;*.bat;*.cmd;*.ps1;*.lnk|Tous les fichiers (*.*)|*.*"
                };

                if (dlg.ShowDialog(this) == true)
                {
                    EditTargetBox.Text = dlg.FileName;
                    if (string.IsNullOrWhiteSpace(EditNameBox.Text))
                    {
                        EditNameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
                    }
                    EditorPreviewIcon.Source = Win32Interop.GetFileIcon(dlg.FileName);
                    EditorPreviewName.Text = EditNameBox.Text;
                }
            }
            finally
            {
                _isModalDialogOpen = false;
            }
        }

        private void SaveItemChanges_Click(object sender, RoutedEventArgs e)
        {
            string target = EditTargetBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(target))
            {
                SetStatus("Veuillez renseigner un chemin cible (.exe, dossier ou URL).", isError: true);
                EditTargetBox.Focus();
                return;
            }

            string name = EditNameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = Path.GetFileNameWithoutExtension(target);
            }

            string alias = EditAliasBox.Text.Trim();
            string args = EditArgsBox.Text.Trim();
            string category = (EditCategoryCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Personnalisé";
            bool isPinned = EditPinnedCheck.IsChecked == true;
            bool runAsAdmin = EditAdminCheck.IsChecked == true;

            var saved = _catalog.AddOrUpdateCustomItem(
                _isCreatingNewItem ? null : _editingItem,
                name,
                target,
                args,
                string.Empty,
                alias,
                category,
                isPinned,
                runAsAdmin);

            _isCreatingNewItem = false;
            RefreshList();
            AppsListBox.SelectedItem = saved;
            PopulateEditor(saved);
            SetStatus($"Modifications enregistrées pour « {saved.Name} ».");
        }

        private void RemoveItemFromRecent_Click(object sender, RoutedEventArgs e)
        {
            var item = _editingItem ?? (AppsListBox.SelectedItem as LauncherItem);
            if (item == null || item.IsActionRow)
                return;

            _catalog.RemoveFromRecentOrDelete(item);
            SetStatus($"« {item.Name} » retiré de la liste des dernières applications lancées.");
            RefreshList();
        }

        // =====================================================================
        // SETTINGS & OPTIONS PANEL
        // =====================================================================
        private void OpenSettingsPanel()
        {
            if (!_catalog.Config.ShowRightDock)
            {
                _catalog.Config.ShowRightDock = true;
                UpdateRightDockVisibility();
            }

            DetailTabs.SelectedItem = SettingsTab;
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            if (DetailTabs.SelectedItem == SettingsTab && _catalog.Config.ShowRightDock)
            {
                DetailTabs.SelectedItem = ItemEditorTab;
            }
            else
            {
                OpenSettingsPanel();
            }
        }

        private void DetailTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // L'événement remonte aussi des listes déroulantes internes : ne traiter que le changement d'onglet
            if (!ReferenceEquals(e.OriginalSource, DetailTabs)) return;
            if (DetailTabs.SelectedItem == SettingsTab)
            {
                SyncSettingsControlsFromConfig();
            }
        }

        private void HotkeyBadge_Click(object sender, RoutedEventArgs e)
        {
            OpenSettingsPanel();
        }

        private void SyncSettingsControlsFromConfig()
        {
            _isSyncingSettingsUi = true;
            try
            {
                string hkTag = (_catalog.Config.HotkeyModifiers, _catalog.Config.HotkeyVirtualKey) switch
                {
                    (Win32Interop.MOD_CONTROL, Win32Interop.VK_SPACE) => "CTRL_SPACE",
                    (Win32Interop.MOD_ALT, Win32Interop.VK_Q) => "ALT_Q",
                    (Win32Interop.MOD_ALT, Win32Interop.VK_R) => "ALT_R",
                    (Win32Interop.MOD_CONTROL | Win32Interop.MOD_SHIFT, Win32Interop.VK_SPACE) => "CTRL_SHIFT_SPACE",
                    _ => "ALT_SPACE"
                };
                SelectComboByTag(HotkeyPresetCombo, hkTag);
                SelectComboByTag(DefaultViewCombo, _catalog.Config.DefaultViewMode);
                SelectComboByTag(MaxRecentsCombo, _catalog.Config.MaxRecentItems.ToString());

                TrackWindowsAppsCheck.IsChecked = _catalog.Config.TrackWindowsActiveApps;
                CloseAfterLaunchCheck.IsChecked = _catalog.Config.CloseAfterLaunch;
                HideOnDeactivateCheck.IsChecked = _catalog.Config.HideOnDeactivate;
                StartWithWindowsCheck.IsChecked = _catalog.Config.StartWithWindows;

                _savedColors = (_catalog.Config.AccentColor, _catalog.Config.AccentTextColor, _catalog.Config.BannerColor);
                TxtAccentColor.Text = _catalog.Config.AccentColor;
                TxtAccentTextColor.Text = _catalog.Config.AccentTextColor;
                TxtBannerColor.Text = _catalog.Config.BannerColor;
            }
            finally
            {
                _isSyncingSettingsUi = false;
            }
        }

        // =====================================================================
        // APPARENCE — COULEURS DE CONTRASTE (charte TN v2)
        // =====================================================================
        private (string Accent, string AccentText, string Banner) _savedColors;

        private void ColorBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is TextBox box)
            {
                bool ok = string.IsNullOrWhiteSpace(box.Text) || App.TryParseColor(box.Text, out _);
                box.BorderBrush = (Brush)FindResource(ok ? "BorderBrushKey" : "DangerBrush");
            }
            if (_isSyncingSettingsUi || TxtAccentColor == null || TxtAccentTextColor == null || TxtBannerColor == null)
                return;

            // Aperçu immédiat ; une saisie incomplète garde la couleur précédemment valide
            var cfg = _catalog.Config;
            bool changed = false;
            changed |= TryTakeColor(TxtAccentColor.Text, v => cfg.AccentColor = v, cfg.AccentColor);
            changed |= TryTakeColor(TxtAccentTextColor.Text, v => cfg.AccentTextColor = v, cfg.AccentTextColor);
            changed |= TryTakeColor(TxtBannerColor.Text, v => cfg.BannerColor = v, cfg.BannerColor);
            if (changed)
            {
                App.ApplyTheme(cfg);
                _catalog.SaveConfig();
            }
        }

        private static bool TryTakeColor(string text, Action<string> set, string current)
        {
            string value;
            if (string.IsNullOrWhiteSpace(text)) value = string.Empty;
            else if (App.TryParseColor(text, out _)) value = App.NormalizeColor(text);
            else return false;
            if (string.Equals(value, current, StringComparison.OrdinalIgnoreCase)) return false;
            set(value);
            return true;
        }

        private void AccentSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string hex) TxtAccentColor.Text = hex;
        }

        private void AccentTextSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string hex) TxtAccentTextColor.Text = hex;
        }

        private void BannerSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string hex) TxtBannerColor.Text = hex;
        }

        private void ResetColors_Click(object sender, RoutedEventArgs e)
        {
            TxtAccentColor.Text = string.Empty;
            TxtAccentTextColor.Text = string.Empty;
            TxtBannerColor.Text = string.Empty;
            SetStatus("Couleurs du thème rétablies.");
        }

        private void CancelColors_Click(object sender, RoutedEventArgs e)
        {
            TxtAccentColor.Text = _savedColors.Accent;
            TxtAccentTextColor.Text = _savedColors.AccentText;
            TxtBannerColor.Text = _savedColors.Banner;
            SetStatus("Couleurs enregistrées rétablies.");
        }

        private void HotkeyPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingSettingsUi) return;
            if (HotkeyPresetCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
                return;

            switch (tag)
            {
                case "CTRL_SPACE":
                    _catalog.Config.HotkeyModifiers = Win32Interop.MOD_CONTROL;
                    _catalog.Config.HotkeyVirtualKey = Win32Interop.VK_SPACE;
                    _catalog.Config.HotkeyDisplay = "Ctrl + Espace";
                    break;
                case "ALT_Q":
                    _catalog.Config.HotkeyModifiers = Win32Interop.MOD_ALT;
                    _catalog.Config.HotkeyVirtualKey = Win32Interop.VK_Q;
                    _catalog.Config.HotkeyDisplay = "Alt + Q";
                    break;
                case "ALT_R":
                    _catalog.Config.HotkeyModifiers = Win32Interop.MOD_ALT;
                    _catalog.Config.HotkeyVirtualKey = Win32Interop.VK_R;
                    _catalog.Config.HotkeyDisplay = "Alt + R";
                    break;
                case "CTRL_SHIFT_SPACE":
                    _catalog.Config.HotkeyModifiers = Win32Interop.MOD_CONTROL | Win32Interop.MOD_SHIFT;
                    _catalog.Config.HotkeyVirtualKey = Win32Interop.VK_SPACE;
                    _catalog.Config.HotkeyDisplay = "Ctrl + Shift + Espace";
                    break;
                case "ALT_SPACE":
                default:
                    _catalog.Config.HotkeyModifiers = Win32Interop.MOD_ALT;
                    _catalog.Config.HotkeyVirtualKey = Win32Interop.VK_SPACE;
                    _catalog.Config.HotkeyDisplay = "Alt + Espace";
                    break;
            }

            _catalog.SaveConfig();
            InstallGlobalHotkeyAndHook();
            SetStatus($"Raccourci global mis à jour : {_catalog.Config.HotkeyDisplay}");
        }

        private void DefaultViewCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingSettingsUi) return;
            if (DefaultViewCombo.SelectedItem is ComboBoxItem item && item.Tag is string mode)
            {
                _catalog.Config.DefaultViewMode = mode;
                _catalog.SaveConfig();
                RefreshList();
            }
        }

        private void MaxRecentsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingSettingsUi) return;
            if (MaxRecentsCombo.SelectedItem is ComboBoxItem item &&
                item.Tag is string valStr &&
                int.TryParse(valStr, out int maxItems))
            {
                _catalog.Config.MaxRecentItems = maxItems;
                _catalog.SaveConfig();
                RefreshList();
            }
        }

        private void BehaviorCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSettingsUi) return;
            _catalog.Config.TrackWindowsActiveApps = TrackWindowsAppsCheck.IsChecked == true;
            _catalog.Config.CloseAfterLaunch = CloseAfterLaunchCheck.IsChecked == true;
            _catalog.Config.HideOnDeactivate = HideOnDeactivateCheck.IsChecked == true;
            _catalog.SaveConfig();
        }

        private void StartWithWindowsCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSettingsUi) return;
            bool enable = StartWithWindowsCheck.IsChecked == true;
            _catalog.SetStartWithWindows(enable);
            SetStatus(enable
                ? "Démarrage automatique avec Windows activé."
                : "Démarrage automatique avec Windows désactivé.");
        }

        private void RescanCatalog_Click(object sender, RoutedEventArgs e)
        {
            _catalog.RebuildCatalog();
            RefreshList();
            SetStatus($"Catalogue réindexé ({_catalog.AllItems.Count} applications détectées).");
        }

        private void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            _catalog.ClearRecentHistory();
            RefreshList();
            SetStatus("Historique des dernières applications lancées réinitialisé.");
        }

        // =====================================================================
        // KEYBOARD NAVIGATION & WINDOW EVENTS
        // =====================================================================
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

            // Direct in-window handling of the configured toggle hotkey (e.g. Alt+Space)
            int vk = KeyInterop.VirtualKeyFromKey(actualKey);
            bool reqAlt = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_ALT) != 0;
            bool reqCtrl = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_CONTROL) != 0;
            bool reqShift = (_catalog.Config.HotkeyModifiers & Win32Interop.MOD_SHIFT) != 0;
            bool ctrlMatch = (ctrl == reqCtrl) || (reqAlt && !reqCtrl && alt && ctrl);
            if (vk == (int)_catalog.Config.HotkeyVirtualKey && alt == reqAlt && ctrlMatch && shift == reqShift)
            {
                ToggleLauncherFromHotkey();
                e.Handled = true;
                return;
            }

            // Alt+1 .. Alt+9 quick launch
            if (alt && !ctrl && !shift && actualKey >= Key.D1 && actualKey <= Key.D9)
            {
                int index = actualKey - Key.D1;
                if (AppsListBox.Items.Count > index && AppsListBox.Items[index] is LauncherItem targetItem)
                {
                    LaunchItem(targetItem, forceAdmin: false);
                    e.Handled = true;
                    return;
                }
            }

            // Ctrl+P: Pin/Unpin selected
            if (ctrl && actualKey == Key.P)
            {
                TogglePinSelected_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            // Ctrl+E: Open folder in Explorer
            if (ctrl && actualKey == Key.E)
            {
                OpenFolderSelected_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            // Ctrl+N: New custom item
            if (ctrl && actualKey == Key.N)
            {
                StartNewCustomItemMode();
                e.Handled = true;
                return;
            }

            // F2: Focus Rename/Customize in Right Dock
            if (actualKey == Key.F2)
            {
                if (!_catalog.Config.ShowRightDock)
                {
                    _catalog.Config.ShowRightDock = true;
                    UpdateRightDockVisibility();
                }
                DetailTabs.SelectedItem = ItemEditorTab;
                EditNameBox.Focus();
                EditNameBox.SelectAll();
                e.Handled = true;
                return;
            }

            // Escape: Clear search first, or hide launcher to tray
            if (actualKey == Key.Escape)
            {
                if (!string.IsNullOrEmpty(SearchTextBox.Text))
                {
                    SearchTextBox.Text = string.Empty;
                    SearchTextBox.Focus();
                }
                else
                {
                    HideToTray();
                }
                e.Handled = true;
                return;
            }

            // When typing inside right-dock editor textboxes, don't hijack Up/Down/Enter
            bool inEditorTextBox = Keyboard.FocusedElement is TextBox tb && tb != SearchTextBox;
            if (inEditorTextBox)
                return;

            if (actualKey == Key.Down)
            {
                if (AppsListBox.Items.Count > 0)
                {
                    int next = Math.Min(AppsListBox.Items.Count - 1, AppsListBox.SelectedIndex + 1);
                    AppsListBox.SelectedIndex = next;
                    AppsListBox.ScrollIntoView(AppsListBox.SelectedItem);
                }
                e.Handled = true;
            }
            else if (actualKey == Key.Up)
            {
                if (AppsListBox.Items.Count > 0)
                {
                    int prev = Math.Max(0, AppsListBox.SelectedIndex - 1);
                    AppsListBox.SelectedIndex = prev;
                    AppsListBox.ScrollIntoView(AppsListBox.SelectedItem);
                }
                e.Handled = true;
            }
            else if (actualKey == Key.PageDown)
            {
                if (AppsListBox.Items.Count > 0)
                {
                    int next = Math.Min(AppsListBox.Items.Count - 1, AppsListBox.SelectedIndex + 6);
                    AppsListBox.SelectedIndex = next;
                    AppsListBox.ScrollIntoView(AppsListBox.SelectedItem);
                }
                e.Handled = true;
            }
            else if (actualKey == Key.PageUp)
            {
                if (AppsListBox.Items.Count > 0)
                {
                    int prev = Math.Max(0, AppsListBox.SelectedIndex - 6);
                    AppsListBox.SelectedIndex = prev;
                    AppsListBox.ScrollIntoView(AppsListBox.SelectedItem);
                }
                e.Handled = true;
            }
            else if (actualKey == Key.Enter)
            {
                if (AppsListBox.SelectedItem is LauncherItem selected)
                {
                    LaunchItem(selected, forceAdmin: ctrl && shift);
                }
                e.Handled = true;
            }
            else if (actualKey == Key.Tab && Keyboard.FocusedElement == SearchTextBox)
            {
                string[] tabs = { "recents", "pinned", "technapa", "custom", "all" };
                int idx = Array.IndexOf(tabs, _activeTab);
                int nextIdx = shift
                    ? (idx - 1 + tabs.Length) % tabs.Length
                    : (idx + 1) % tabs.Length;
                SetActiveTab(tabs[nextIdx]);
                e.Handled = true;
            }
            else if (actualKey == Key.Delete && (ctrl || string.IsNullOrEmpty(SearchTextBox.Text)))
            {
                RemoveItemFromRecent_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            }
            else
            {
                DragMove();
            }
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            if (_catalog.Config.HideOnDeactivate && !_isModalDialogOpen && IsVisible)
            {
                HideToTray();
            }
        }

        private void ToggleRightDock_Click(object sender, RoutedEventArgs e)
        {
            _catalog.Config.ShowRightDock = !_catalog.Config.ShowRightDock;
            _catalog.SaveConfig();
            UpdateRightDockVisibility();
        }

        private void UpdateRightDockVisibility()
        {
            if (_catalog.Config.ShowRightDock)
            {
                RightDockColumn.Width = new GridLength(320);
                RightDockBorder.Visibility = Visibility.Visible;
            }
            else
            {
                RightDockColumn.Width = new GridLength(0);
                RightDockBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void ToggleTheme_Click(object sender, RoutedEventArgs e)
        {
            _catalog.Config.DarkTheme = !_catalog.Config.DarkTheme;
            _catalog.SaveConfig();
            App.ApplyTheme(_catalog.Config);
            UpdateThemeLabel();
        }

        private void UpdateThemeLabel()
        {
            ThemeButtonLabel.Text = _catalog.Config.DarkTheme ? "Thème clair" : "Thème sombre";
        }

        private void MinimizeToTray_Click(object sender, RoutedEventArgs e)
        {
            HideToTray();
        }

        private void ExitApp_Click(object sender, RoutedEventArgs e)
        {
            _isExplicitExit = true;
            Application.Current.Shutdown();
        }

        private void SetStatus(string message, bool isError = false)
        {
            StatusMessageText.Text = message;
            DotStatus.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, isError ? "DangerBrush" : "SuccessBrush");
        }

        public void ExportWindowPreviewPng(string outputPath)
        {
            try
            {
                UpdateLayout();
                int w = (int)Math.Max(800, ActualWidth);
                int h = (int)Math.Max(500, ActualHeight);
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(this);

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var fs = File.Create(outputPath);
                encoder.Save(fs);
            }
            catch
            {
                // Ignore preview save error
            }
        }

        private static void SelectComboByText(ComboBox combo, string text)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Content?.ToString(), text, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0)
                combo.SelectedIndex = 0;
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0)
                combo.SelectedIndex = 0;
        }
    }
}
