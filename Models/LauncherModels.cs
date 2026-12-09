using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace TNLauncher.Models
{
    public class LauncherItem : INotifyPropertyChanged
    {
        private string _id = string.Empty;
        private string _name = string.Empty;
        private string _originalName = string.Empty;
        private string _targetPath = string.Empty;
        private string _arguments = string.Empty;
        private string _workingDirectory = string.Empty;
        private string _alias = string.Empty;
        private string _category = "Application";
        private bool _isPinned;
        private bool _isCustom;
        private bool _isHidden;
        private bool _runAsAdmin;
        private int _launchCount;
        private DateTime? _lastLaunchedAt;
        private string _sourceType = "StartMenu";
        private string _shortcutHint = string.Empty;
        private ImageSource? _iconImage;
        private bool _iconLoaded;
        private bool _isActionRow;

        public string Id
        {
            get => _id;
            set { _id = value; OnPropertyChanged(); }
        }

        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(); OnPropertyChanged(nameof(Initials)); }
        }

        public string OriginalName
        {
            get => _originalName;
            set { _originalName = value; OnPropertyChanged(); }
        }

        public string TargetPath
        {
            get => _targetPath;
            set
            {
                _targetPath = value;
                _iconLoaded = false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SubTitleText));
            }
        }

        public string Arguments
        {
            get => _arguments;
            set
            {
                _arguments = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SubTitleText));
            }
        }

        public string WorkingDirectory
        {
            get => _workingDirectory;
            set { _workingDirectory = value; OnPropertyChanged(); }
        }

        public string Alias
        {
            get => _alias;
            set
            {
                _alias = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasAlias));
                OnPropertyChanged(nameof(AliasBadgeText));
                OnPropertyChanged(nameof(AliasVisibility));
            }
        }

        public string Category
        {
            get => _category;
            set { _category = value; OnPropertyChanged(); }
        }

        // Empreinte (HMAC) de la cible + des arguments validés par l'utilisateur pour un lancement administrateur (S-05)
        public string AdminApprovedFingerprint { get; set; } = string.Empty;

        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                _isPinned = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PinnedVisibility));
            }
        }

        public bool IsCustom
        {
            get => _isCustom;
            set
            {
                _isCustom = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CustomVisibility));
            }
        }

        public bool IsHidden
        {
            get => _isHidden;
            set { _isHidden = value; OnPropertyChanged(); }
        }

        public bool RunAsAdmin
        {
            get => _runAsAdmin;
            set
            {
                _runAsAdmin = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AdminVisibility));
            }
        }

        public int LaunchCount
        {
            get => _launchCount;
            set
            {
                _launchCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LaunchStatsText));
            }
        }

        public DateTime? LastLaunchedAt
        {
            get => _lastLaunchedAt;
            set
            {
                _lastLaunchedAt = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RelativeLastLaunched));
                OnPropertyChanged(nameof(LaunchStatsText));
            }
        }

        public string SourceType
        {
            get => _sourceType;
            set
            {
                _sourceType = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTechNapaApp));
                OnPropertyChanged(nameof(TechNapaBadgeVisibility));
            }
        }

        [JsonIgnore]
        public string ShortcutHint
        {
            get => _shortcutHint;
            set
            {
                _shortcutHint = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShortcutHintVisibility));
            }
        }

        [JsonIgnore]
        public ImageSource? IconImage
        {
            get
            {
                if (!_iconLoaded && !_isActionRow && !string.IsNullOrWhiteSpace(_targetPath))
                {
                    _iconLoaded = true;
                    _iconImage = Services.Win32Interop.GetFileIcon(_targetPath);
                }
                return _iconImage;
            }
            set
            {
                _iconLoaded = true;
                _iconImage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasIcon));
                OnPropertyChanged(nameof(IconVisibility));
                OnPropertyChanged(nameof(InitialsVisibility));
            }
        }

        [JsonIgnore]
        public bool IsActionRow
        {
            get => _isActionRow;
            set { _isActionRow = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public bool HasIcon => IconImage != null;

        [JsonIgnore]
        public Visibility IconVisibility => IconImage != null ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public Visibility InitialsVisibility => IconImage == null ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public Visibility PinnedVisibility => _isPinned ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public Visibility AdminVisibility => _runAsAdmin ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public Visibility CustomVisibility => _isCustom ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public bool IsTechNapaApp =>
            string.Equals(_sourceType, "TechNapa", StringComparison.OrdinalIgnoreCase) ||
            (_targetPath != null && _targetPath.StartsWith(@"C:\App\", StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(_category, "TechNapa", StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public Visibility TechNapaBadgeVisibility => IsTechNapaApp ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public bool HasAlias => !string.IsNullOrWhiteSpace(_alias);

        [JsonIgnore]
        public string AliasBadgeText => HasAlias ? $"alias: {_alias.Trim()}" : string.Empty;

        [JsonIgnore]
        public Visibility AliasVisibility => HasAlias ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public Visibility ShortcutHintVisibility => !string.IsNullOrEmpty(_shortcutHint) ? Visibility.Visible : Visibility.Collapsed;

        [JsonIgnore]
        public string Initials
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_name)) return "AP";
                var parts = _name.Trim().Split(new[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
                }
                return _name.Length >= 2
                    ? _name.Substring(0, 2).ToUpperInvariant()
                    : _name.ToUpperInvariant();
            }
        }

        [JsonIgnore]
        public string SubTitleText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_arguments))
                    return _targetPath;
                return $"{_targetPath} {_arguments}";
            }
        }

        [JsonIgnore]
        public string RelativeLastLaunched
        {
            get
            {
                if (!_lastLaunchedAt.HasValue)
                    return "Non lancé récemment";

                var diff = DateTime.Now - _lastLaunchedAt.Value;
                if (diff.TotalSeconds < 45)
                    return "À l'instant";
                if (diff.TotalMinutes < 60)
                    return $"Il y a {Math.Max(1, (int)diff.TotalMinutes)} min";
                if (diff.TotalHours < 24 && _lastLaunchedAt.Value.Date == DateTime.Today)
                    return $"Aujourd'hui à {_lastLaunchedAt.Value:HH:mm}";
                if (diff.TotalHours < 48 && _lastLaunchedAt.Value.Date == DateTime.Today.AddDays(-1))
                    return $"Hier à {_lastLaunchedAt.Value:HH:mm}";
                if (diff.TotalDays < 7)
                    return $"Il y a {(int)diff.TotalDays} j ({_lastLaunchedAt.Value:dd/MM HH:mm})";
                return _lastLaunchedAt.Value.ToString("dd/MM/yyyy HH:mm");
            }
        }

        [JsonIgnore]
        public string LaunchStatsText
        {
            get
            {
                if (_isActionRow)
                    return _category;

                string countPart = _launchCount > 0
                    ? (_launchCount == 1 ? "1 lancement" : $"{_launchCount} lancements")
                    : "Catalogue";

                if (_lastLaunchedAt.HasValue)
                {
                    return $"{RelativeLastLaunched} • {countPart}";
                }
                return $"{_category} • {countPart}";
            }
        }

        public void RefreshTimeDisplay()
        {
            OnPropertyChanged(nameof(RelativeLastLaunched));
            OnPropertyChanged(nameof(LaunchStatsText));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        }
    }

    public class SavedItemRecord
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string TargetPath { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string WorkingDirectory { get; set; } = string.Empty;
        public string Alias { get; set; } = string.Empty;
        public string Category { get; set; } = "Application";
        public bool IsPinned { get; set; }
        public bool IsCustom { get; set; }
        public bool IsHidden { get; set; }
        public bool RunAsAdmin { get; set; }
        public int LaunchCount { get; set; }
        public DateTime? LastLaunchedAt { get; set; }
        public string SourceType { get; set; } = "Custom";
        public string AdminApprovedFingerprint { get; set; } = string.Empty;
    }

    public class LauncherConfig
    {
        // Default: Alt (0x0001) + Space (0x20)
        public uint HotkeyModifiers { get; set; } = 0x0001;
        public uint HotkeyVirtualKey { get; set; } = 0x20;
        public string HotkeyDisplay { get; set; } = "Alt + Espace";

        // "RecentsAndPinned", "RecentsOnly", "PinnedOnly"
        public string DefaultViewMode { get; set; } = "RecentsAndPinned";
        public int MaxRecentItems { get; set; } = 25;
        public bool TrackWindowsActiveApps { get; set; } = true;
        public bool HideOnDeactivate { get; set; } = false;
        public bool CloseAfterLaunch { get; set; } = true;
        public bool DarkTheme { get; set; } = false;
        public bool ShowRightDock { get; set; } = true;
        public bool StartWithWindows { get; set; } = false;

        // Charte TN v2 : couleurs de contraste (vide = couleur du thème)
        public string AccentColor { get; set; } = string.Empty;
        public string AccentTextColor { get; set; } = string.Empty;
        public string BannerColor { get; set; } = string.Empty;

        // Charte TN v2 : taille et emplacement de la dernière ouverture (NaN = premier lancement)
        public double WindowLeft { get; set; } = double.NaN;
        public double WindowTop { get; set; } = double.NaN;
        public double WindowWidth { get; set; } = double.NaN;
        public double WindowHeight { get; set; } = double.NaN;
        public bool WindowMaximized { get; set; }

        public List<SavedItemRecord> SavedItems { get; set; } = new();
    }
}
