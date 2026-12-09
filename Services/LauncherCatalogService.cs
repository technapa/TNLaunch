using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using TNLauncher.Models;

namespace TNLauncher.Services
{
    public class LauncherCatalogService
    {
        private readonly string _appDataDir;
        private readonly string _configPath;
        private readonly List<LauncherItem> _allItems = new();
        private readonly Dictionary<string, LauncherItem> _byKey = new(StringComparer.OrdinalIgnoreCase);
        private string? _lastForegroundExe;

        public LauncherConfig Config { get; private set; } = new();

        public IReadOnlyList<LauncherItem> AllItems => _allItems;

        public LauncherCatalogService()
        {
            _appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "TNLauncher");
            Directory.CreateDirectory(_appDataDir);
            _configPath = Path.Combine(_appDataDir, "config.json");
        }

        public void Initialize()
        {
            LoadConfig();
            RebuildCatalog();
            // Après le chargement du catalogue : SetStartWithWindows sauvegarde la config,
            // et une sauvegarde sur un catalogue vide effaçait les entrées enregistrées (S-09).
            if (Config.StartWithWindows)
            {
                EnsureStartWithWindowsRegistered();
            }
        }

        public void InitializeFast()
        {
            LoadConfig();

            _allItems.Clear();
            _byKey.Clear();

            RestoreSavedItems();
            ScanTechNapaApps();
            AddDefaultSystemUtilities();

            // Après RestoreSavedItems (voir Initialize, S-09)
            if (Config.StartWithWindows)
            {
                EnsureStartWithWindowsRegistered();
            }
        }

        public void CompleteDeferredScan()
        {
            ScanRunningDesktopApps();
            ScanWindowsRecentShortcuts();

            string userStartMenu = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
            string commonStartMenu = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            ScanShortcutDirectory(userStartMenu, "StartMenu");
            ScanShortcutDirectory(commonStartMenu, "StartMenu");
            ScanShortcutDirectory(userDesktop, "Desktop", maxDepth: 1);

            SaveConfig();
        }

        // NaN autorisé : position de fenêtre non encore enregistrée (premier lancement)
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        public void LoadConfig()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    string json = File.ReadAllText(_configPath, Encoding.UTF8);
                    var loaded = JsonSerializer.Deserialize<LauncherConfig>(json, JsonOptions);
                    if (loaded != null)
                    {
                        Config = loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                // Fichier illisible : en garder une copie avant que la prochaine sauvegarde ne l'écrase (S-03)
                BackupUnreadableConfig(ex);
                Config = new LauncherConfig();
            }
        }

        private void BackupUnreadableConfig(Exception ex)
        {
            try
            {
                string backupPath = Path.Combine(
                    _appDataDir,
                    $"config.json.corrompu-{DateTime.Now:yyyyMMdd-HHmmss}");
                File.Copy(_configPath, backupPath, overwrite: false);
                Win32Interop.DiagnosticLog($"config.json illisible ({ex.GetType().Name}: {ex.Message}) ; copie conservée : {backupPath}");
            }
            catch (Exception copyEx)
            {
                Win32Interop.DiagnosticLog($"config.json illisible ({ex.GetType().Name}) et copie de secours impossible : {copyEx.Message}");
            }
        }

        public void SaveConfig()
        {
            try
            {
                // Persist all items that have history, pin, custom flag, alias, or hidden state
                var records = new List<SavedItemRecord>();
                foreach (var item in _allItems)
                {
                    if (item.IsCustom || item.IsPinned || item.IsHidden || item.RunAsAdmin ||
                        item.LaunchCount > 0 || item.LastLaunchedAt.HasValue ||
                        !string.IsNullOrEmpty(item.AdminApprovedFingerprint) ||
                        !string.IsNullOrWhiteSpace(item.Alias) ||
                        !string.IsNullOrWhiteSpace(item.Arguments) ||
                        !string.Equals(item.Name, item.OriginalName, StringComparison.Ordinal))
                    {
                        records.Add(new SavedItemRecord
                        {
                            Id = item.Id,
                            Name = item.Name,
                            TargetPath = item.TargetPath,
                            Arguments = item.Arguments,
                            WorkingDirectory = item.WorkingDirectory,
                            Alias = item.Alias,
                            Category = item.Category,
                            IsPinned = item.IsPinned,
                            IsCustom = item.IsCustom,
                            IsHidden = item.IsHidden,
                            RunAsAdmin = item.RunAsAdmin,
                            LaunchCount = item.LaunchCount,
                            LastLaunchedAt = item.LastLaunchedAt,
                            SourceType = item.SourceType,
                            AdminApprovedFingerprint = item.AdminApprovedFingerprint
                        });
                    }
                }

                Config.SavedItems = records;

                string json = JsonSerializer.Serialize(Config, JsonOptions);
                string tmpPath = _configPath + ".tmp";
                File.WriteAllText(tmpPath, json, Encoding.UTF8);
                File.Move(tmpPath, _configPath, overwrite: true);
            }
            catch (Exception ex)
            {
                // Fichier verrouillé ou disque plein : on continue, mais on le note (S-03)
                Win32Interop.DiagnosticLog($"Échec de l'enregistrement de config.json : {ex.GetType().Name}: {ex.Message}");
            }
        }

        public void RebuildCatalog()
        {
            _allItems.Clear();
            _byKey.Clear();

            RestoreSavedItems();
            ScanTechNapaApps();
            AddDefaultSystemUtilities();
            CompleteDeferredScan();
        }

        private void RestoreSavedItems()
        {
            foreach (var saved in Config.SavedItems)
            {
                if (string.IsNullOrWhiteSpace(saved.TargetPath))
                    continue;

                // Skip missing executables unless it's a custom command/URL
                bool isSpecial = saved.TargetPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                 saved.TargetPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                 saved.TargetPath.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) ||
                                 !Path.IsPathRooted(saved.TargetPath);

                if (!isSpecial && !File.Exists(saved.TargetPath) && !Directory.Exists(saved.TargetPath))
                    continue;

                var item = new LauncherItem
                {
                    Id = string.IsNullOrWhiteSpace(saved.Id) ? MakeKey(saved.TargetPath, saved.Arguments) : saved.Id,
                    Name = saved.Name,
                    OriginalName = saved.Name,
                    TargetPath = saved.TargetPath,
                    Arguments = saved.Arguments ?? string.Empty,
                    WorkingDirectory = saved.WorkingDirectory ?? string.Empty,
                    Alias = saved.Alias ?? string.Empty,
                    Category = string.IsNullOrWhiteSpace(saved.Category) ? "Application" : saved.Category,
                    IsPinned = saved.IsPinned,
                    IsCustom = saved.IsCustom,
                    IsHidden = saved.IsHidden,
                    RunAsAdmin = saved.RunAsAdmin,
                    LaunchCount = saved.LaunchCount,
                    LastLaunchedAt = saved.LastLaunchedAt,
                    SourceType = saved.SourceType ?? "Custom",
                    AdminApprovedFingerprint = saved.AdminApprovedFingerprint ?? string.Empty
                };

                RegisterItem(item);
            }
        }

        private void AddDefaultSystemUtilities()
        {
            AddSystemUtility("Explorateur de fichiers", @"C:\Windows\explorer.exe", "exp, files, dossier", "Système");
            AddSystemUtility("Gestionnaire des tâches", @"C:\Windows\System32\Taskmgr.exe", "tm, taskmgr, processus", "Système");
            AddSystemUtility("Calculatrice Windows", @"C:\Windows\System32\calc.exe", "calc, calculatrice", "Système");
            AddSystemUtility("Paramètres Windows", "ms-settings:", "settings, parametres, config", "Système");
            AddSystemUtility("Panneau de configuration", @"C:\Windows\System32\control.exe", "control, panneau", "Système");
            AddSystemUtility("Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "ps, powershell, terminal", "Développement");
            AddSystemUtility("Invite de commandes (CMD)", @"C:\Windows\System32\cmd.exe", "cmd, console", "Développement");
        }

        private void ScanTechNapaApps()
        {
            const string appRoot = @"C:\App";
            if (!Directory.Exists(appRoot))
                return;

            try
            {
                foreach (var dir in Directory.GetDirectories(appRoot))
                {
                    string folderName = Path.GetFileName(dir);
                    if (string.Equals(folderName, "TNLauncher", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(folderName, "TNLaunch", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string primaryExe = Path.Combine(dir, folderName + ".exe");
                    if (!File.Exists(primaryExe))
                    {
                        var exes = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                            .Where(e =>
                            {
                                string fn = Path.GetFileName(e).ToLowerInvariant();
                                return !fn.Contains("uninstall") &&
                                       !fn.Contains("unins") &&
                                       !fn.Contains("createdump") &&
                                       !fn.Contains("crashpad") &&
                                       !fn.Contains("helper") &&
                                       !fn.Contains("console") &&
                                       !fn.Contains("updater") &&
                                       !fn.StartsWith("vc_");
                            })
                            .OrderByDescending(e =>
                            {
                                string baseName = Path.GetFileNameWithoutExtension(e);
                                return folderName.StartsWith(baseName.Replace("-", ""), StringComparison.OrdinalIgnoreCase) ||
                                       baseName.Replace("-", "").StartsWith(folderName.Split('-')[0], StringComparison.OrdinalIgnoreCase);
                            })
                            .ThenByDescending(e => new FileInfo(e).Length)
                            .ToList();
                        if (exes.Count == 0) continue;
                        primaryExe = exes[0];
                    }

                    string key = MakeKey(primaryExe, string.Empty);
                    string displayName = GetFriendlyExecutableName(primaryExe, folderName);
                    string defaultAlias = MakeDefaultTechNapaAlias(folderName);

                    if (_byKey.TryGetValue(key, out var existing))
                    {
                        existing.SourceType = "TechNapa";
                        if (string.IsNullOrWhiteSpace(existing.Category) || existing.Category == "Application")
                            existing.Category = "TechNapa";
                        if (string.IsNullOrWhiteSpace(existing.Alias))
                            existing.Alias = defaultAlias;
                        if (!existing.LastLaunchedAt.HasValue)
                        {
                            existing.LastLaunchedAt = File.GetLastWriteTime(primaryExe);
                        }
                    }
                    else
                    {
                        var lastWrite = File.GetLastWriteTime(primaryExe);
                        var item = new LauncherItem
                        {
                            Id = key,
                            Name = displayName,
                            OriginalName = displayName,
                            TargetPath = primaryExe,
                            WorkingDirectory = Path.GetDirectoryName(primaryExe) ?? string.Empty,
                            Alias = defaultAlias,
                            Category = "TechNapa",
                            SourceType = "TechNapa",
                            IsPinned = folderName.Equals("OpenBuilder", StringComparison.OrdinalIgnoreCase) ||
                                       folderName.Equals("TNFiles", StringComparison.OrdinalIgnoreCase) ||
                                       folderName.Equals("TNComments", StringComparison.OrdinalIgnoreCase),
                            LastLaunchedAt = lastWrite,
                            LaunchCount = 1
                        };
                        RegisterItem(item);
                    }
                }
            }
            catch
            {
                // Ignore folder access issues
            }
        }

        private void ScanRunningDesktopApps()
        {
            try
            {
                var processes = Process.GetProcesses();
                foreach (var proc in processes)
                {
                    try
                    {
                        if (proc.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                            continue;

                        string? exePath = Win32Interop.GetProcessExecutablePath((uint)proc.Id);
                        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                            continue;

                        if (IsExcludedSystemProcess(exePath))
                            continue;

                        DateTime startTime = DateTime.Now.AddMinutes(-5);
                        try
                        {
                            startTime = proc.StartTime;
                        }
                        catch
                        {
                            // Fallback if access denied on StartTime
                        }

                        RegisterOrUpdateDiscoveredExe(exePath, startTime, incrementIfNew: true);
                    }
                    catch
                    {
                        // Ignore per-process access errors
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }
            catch
            {
                // Ignore process enumeration errors
            }
        }

        private void ScanWindowsRecentShortcuts()
        {
            try
            {
                string recentDir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                if (!Directory.Exists(recentDir))
                    return;

                var lnkFiles = new DirectoryInfo(recentDir)
                    .GetFiles("*.lnk")
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(60);

                foreach (var fi in lnkFiles)
                {
                    var (targetPath, args, _) = Win32Interop.ResolveShortcut(fi.FullName);
                    if (string.IsNullOrWhiteSpace(targetPath))
                        continue;

                    if (targetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(targetPath) &&
                        !IsExcludedSystemProcess(targetPath))
                    {
                        RegisterOrUpdateDiscoveredExe(targetPath, fi.LastWriteTime, incrementIfNew: false);
                    }
                }
            }
            catch
            {
                // Ignore recent folder scan errors
            }
        }

        private void ScanShortcutDirectory(string rootDir, string sourceType, int maxDepth = 4)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
                return;

            try
            {
                foreach (var lnkPath in EnumerateFilesSafe(rootDir, "*.lnk", maxDepth))
                {
                    string fileNameNoExt = Path.GetFileNameWithoutExtension(lnkPath);
                    if (IsNoisyShortcutName(fileNameNoExt))
                        continue;

                    var (targetPath, args, workDir) = Win32Interop.ResolveShortcut(lnkPath);
                    if (string.IsNullOrWhiteSpace(targetPath))
                        continue;

                    if (!targetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(targetPath))
                        continue;

                    if (IsExcludedSystemProcess(targetPath))
                        continue;

                    string key = MakeKey(targetPath, args);
                    if (_byKey.ContainsKey(key))
                        continue;

                    string category = InferCategory(targetPath, fileNameNoExt);
                    var item = new LauncherItem
                    {
                        Id = key,
                        Name = fileNameNoExt,
                        OriginalName = fileNameNoExt,
                        TargetPath = targetPath,
                        Arguments = args,
                        WorkingDirectory = string.IsNullOrWhiteSpace(workDir)
                            ? (Path.GetDirectoryName(targetPath) ?? string.Empty)
                            : workDir,
                        Category = category,
                        SourceType = sourceType
                    };

                    RegisterItem(item);
                }
            }
            catch
            {
                // Ignore directory errors
            }
        }

        public bool TrackActiveForegroundWindow()
        {
            if (!Config.TrackWindowsActiveApps)
                return false;

            string? exePath = Win32Interop.GetForegroundProcessExecutablePath();
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return false;

            if (string.Equals(exePath, _lastForegroundExe, StringComparison.OrdinalIgnoreCase))
                return false;

            if (IsExcludedSystemProcess(exePath))
                return false;

            _lastForegroundExe = exePath;
            return RegisterOrUpdateDiscoveredExe(exePath, DateTime.Now, incrementIfNew: true);
        }

        private bool RegisterOrUpdateDiscoveredExe(string exePath, DateTime timestamp, bool incrementIfNew)
        {
            string key = MakeKey(exePath, string.Empty);
            if (_byKey.TryGetValue(key, out var existing))
            {
                bool changed = false;
                if (!existing.LastLaunchedAt.HasValue || timestamp > existing.LastLaunchedAt.Value)
                {
                    existing.LastLaunchedAt = timestamp;
                    changed = true;
                }
                if (existing.LaunchCount == 0 && incrementIfNew)
                {
                    existing.LaunchCount = 1;
                    changed = true;
                }
                return changed;
            }

            string fallbackName = Path.GetFileNameWithoutExtension(exePath);
            string friendlyName = GetFriendlyExecutableName(exePath, fallbackName);
            string category = InferCategory(exePath, friendlyName);

            var item = new LauncherItem
            {
                Id = key,
                Name = friendlyName,
                OriginalName = friendlyName,
                TargetPath = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
                Category = category,
                SourceType = exePath.StartsWith(@"C:\App\", StringComparison.OrdinalIgnoreCase) ? "TechNapa" : "RunningApp",
                LastLaunchedAt = timestamp,
                LaunchCount = incrementIfNew ? 1 : 0
            };

            RegisterItem(item);
            return true;
        }

        private void AddSystemUtility(string name, string targetPath, string alias, string category)
        {
            string key = MakeKey(targetPath, string.Empty);
            if (_byKey.ContainsKey(key))
                return;

            var item = new LauncherItem
            {
                Id = key,
                Name = name,
                OriginalName = name,
                TargetPath = targetPath,
                Alias = alias,
                Category = category,
                SourceType = "System"
            };
            RegisterItem(item);
        }

        public LauncherItem AddOrUpdateCustomItem(
            LauncherItem? existing,
            string name,
            string targetPath,
            string arguments,
            string workingDir,
            string alias,
            string category,
            bool isPinned,
            bool runAsAdmin)
        {
            string cleanName = string.IsNullOrWhiteSpace(name)
                ? Path.GetFileNameWithoutExtension(targetPath)
                : name.Trim();

            string cleanTarget = targetPath.Trim().Trim('"');
            string cleanArgs = (arguments ?? string.Empty).Trim();
            string cleanWorkDir = (workingDir ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(cleanWorkDir) && File.Exists(cleanTarget))
            {
                cleanWorkDir = Path.GetDirectoryName(cleanTarget) ?? string.Empty;
            }

            if (existing != null)
            {
                string oldKey = MakeKey(existing.TargetPath, existing.Arguments);
                _byKey.Remove(oldKey);

                existing.Name = cleanName;
                existing.TargetPath = cleanTarget;
                existing.Arguments = cleanArgs;
                existing.WorkingDirectory = cleanWorkDir;
                existing.Alias = (alias ?? string.Empty).Trim();
                existing.Category = string.IsNullOrWhiteSpace(category) ? "Personnalisé" : category.Trim();
                existing.IsPinned = isPinned;
                existing.RunAsAdmin = runAsAdmin;
                existing.IconImage = Win32Interop.GetFileIcon(cleanTarget);
                if (runAsAdmin) ApproveAdminLaunch(existing);

                string newKey = MakeKey(cleanTarget, cleanArgs);
                _byKey[newKey] = existing;

                SaveConfig();
                return existing;
            }

            string key = MakeKey(cleanTarget, cleanArgs);
            if (_byKey.TryGetValue(key, out var found))
            {
                found.Name = cleanName;
                found.Arguments = cleanArgs;
                found.WorkingDirectory = cleanWorkDir;
                found.Alias = (alias ?? string.Empty).Trim();
                found.Category = string.IsNullOrWhiteSpace(category) ? found.Category : category.Trim();
                found.IsPinned = isPinned;
                found.RunAsAdmin = runAsAdmin;
                found.IsHidden = false;
                found.IconImage = Win32Interop.GetFileIcon(cleanTarget);
                if (runAsAdmin) ApproveAdminLaunch(found);
                SaveConfig();
                return found;
            }

            var newItem = new LauncherItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = cleanName,
                OriginalName = cleanName,
                TargetPath = cleanTarget,
                Arguments = cleanArgs,
                WorkingDirectory = cleanWorkDir,
                Alias = (alias ?? string.Empty).Trim(),
                Category = string.IsNullOrWhiteSpace(category) ? "Personnalisé" : category.Trim(),
                IsPinned = isPinned,
                IsCustom = true,
                RunAsAdmin = runAsAdmin,
                LastLaunchedAt = DateTime.Now,
                SourceType = "Custom",
                IconImage = Win32Interop.GetFileIcon(cleanTarget)
            };

            if (runAsAdmin) ApproveAdminLaunch(newItem);
            RegisterItem(newItem);
            SaveConfig();
            return newItem;
        }

        // ---------------------------------------------------------------------
        // S-05 : lancement administrateur validé par l'utilisateur.
        // L'empreinte est un HMAC-SHA256 de « cible + arguments » avec une clé aléatoire propre au PC,
        // rangée hors de config.json : modifier une entrée admin dans config.json (sans passer par
        // l'appli) fait réapparaître la demande de confirmation. C'est un garde-fou contre la
        // modification discrète du fichier, pas une protection contre un programme ciblé tournant
        // sous le même compte (il pourrait aussi lire la clé).
        // ---------------------------------------------------------------------
        private byte[]? _adminKey;

        private byte[] GetAdminKey()
        {
            if (_adminKey != null) return _adminKey;

            string keyDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TNLauncher");
            string keyPath = Path.Combine(keyDir, "admin-launch.key");
            try
            {
                if (File.Exists(keyPath))
                {
                    byte[] existing = Convert.FromBase64String(File.ReadAllText(keyPath).Trim());
                    if (existing.Length >= 32)
                    {
                        _adminKey = existing;
                        return _adminKey;
                    }
                }

                Directory.CreateDirectory(keyDir);
                byte[] fresh = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
                File.WriteAllText(keyPath, Convert.ToBase64String(fresh));
                _adminKey = fresh;
            }
            catch (Exception ex)
            {
                // Clé illisible et non enregistrable : clé de session (la confirmation reviendra au prochain démarrage)
                Win32Interop.DiagnosticLog($"Clé de validation admin indisponible : {ex.Message}");
                _adminKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            }
            return _adminKey;
        }

        private string ComputeAdminFingerprint(LauncherItem item)
        {
            string payload = $"{item.TargetPath.Trim()}\0{(item.Arguments ?? string.Empty).Trim()}";
            byte[] mac = System.Security.Cryptography.HMACSHA256.HashData(GetAdminKey(), Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(mac);
        }

        public bool IsAdminLaunchApproved(LauncherItem item) =>
            !string.IsNullOrEmpty(item.AdminApprovedFingerprint) &&
            System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(item.AdminApprovedFingerprint),
                Encoding.ASCII.GetBytes(ComputeAdminFingerprint(item)));

        public void ApproveAdminLaunch(LauncherItem item)
        {
            item.AdminApprovedFingerprint = ComputeAdminFingerprint(item);
        }

        public void RecordLaunch(LauncherItem item)
        {
            item.LaunchCount++;
            item.LastLaunchedAt = DateTime.Now;
            item.IsHidden = false;
            _lastForegroundExe = item.TargetPath;
            SaveConfig();
        }

        public void RemoveFromRecentOrDelete(LauncherItem item)
        {
            if (item.IsCustom)
            {
                _allItems.Remove(item);
                _byKey.Remove(MakeKey(item.TargetPath, item.Arguments));
            }
            else
            {
                item.LastLaunchedAt = null;
                item.LaunchCount = 0;
                item.IsPinned = false;
            }
            SaveConfig();
        }

        public void ClearRecentHistory()
        {
            foreach (var item in _allItems)
            {
                item.LastLaunchedAt = null;
                item.LaunchCount = 0;
            }
            SaveConfig();
        }

        public List<LauncherItem> FilterItems(string query, string activeTab)
        {
            string q = (query ?? string.Empty).Trim();
            var results = new List<LauncherItem>();

            // 1. Check for inline math calculator expression if query is non-empty
            if (!string.IsNullOrEmpty(q) && TryEvaluateMathExpression(q, out string mathResult))
            {
                results.Add(new LauncherItem
                {
                    Id = "action:calc",
                    Name = $"= {mathResult}",
                    TargetPath = $"calc:{mathResult}",
                    Category = "Calculatrice rapide — Entrée pour copier le résultat",
                    SourceType = "System",
                    IsActionRow = true
                });
            }

            // 2. When query is empty, filter strictly by activeTab
            if (string.IsNullOrEmpty(q))
            {
                IEnumerable<LauncherItem> pool = _allItems.Where(i => !i.IsHidden);

                switch (activeTab)
                {
                    case "pinned":
                        results.AddRange(pool
                            .Where(i => i.IsPinned)
                            .OrderByDescending(i => i.LastLaunchedAt ?? DateTime.MinValue)
                            .ThenByDescending(i => i.LaunchCount)
                            .ThenBy(i => i.Name));
                        break;

                    case "technapa":
                        results.AddRange(pool
                            .Where(i => i.IsTechNapaApp)
                            .OrderByDescending(i => i.IsPinned)
                            .ThenByDescending(i => i.LastLaunchedAt ?? DateTime.MinValue)
                            .ThenBy(i => i.Name));
                        break;

                    case "custom":
                        results.AddRange(pool
                            .Where(i => i.IsCustom || i.HasAlias || i.RunAsAdmin)
                            .OrderByDescending(i => i.IsPinned)
                            .ThenByDescending(i => i.LastLaunchedAt ?? DateTime.MinValue)
                            .ThenBy(i => i.Name));
                        break;

                    case "all":
                        results.AddRange(pool
                            .OrderByDescending(i => i.IsPinned)
                            .ThenBy(i => i.Name));
                        break;

                    case "recents":
                    default:
                        if (string.Equals(Config.DefaultViewMode, "PinnedOnly", StringComparison.OrdinalIgnoreCase))
                        {
                            results.AddRange(pool
                                .Where(i => i.IsPinned)
                                .OrderByDescending(i => i.LastLaunchedAt ?? DateTime.MinValue)
                                .ThenBy(i => i.Name));
                        }
                        else if (string.Equals(Config.DefaultViewMode, "RecentsOnly", StringComparison.OrdinalIgnoreCase))
                        {
                            results.AddRange(pool
                                .Where(i => i.LastLaunchedAt.HasValue)
                                .OrderByDescending(i => i.LastLaunchedAt!.Value)
                                .ThenByDescending(i => i.LaunchCount)
                                .Take(Math.Max(5, Config.MaxRecentItems)));
                        }
                        else
                        {
                            // Default "RecentsAndPinned": Recent apps sorted by LastLaunchedAt descending (plus any pinned apps)
                            var recentOrPinned = pool
                                .Where(i => i.LastLaunchedAt.HasValue || i.IsPinned)
                                .OrderByDescending(i => i.LastLaunchedAt ?? DateTime.MinValue)
                                .ThenByDescending(i => i.IsPinned)
                                .ThenByDescending(i => i.LaunchCount)
                                .Take(Math.Max(5, Config.MaxRecentItems))
                                .ToList();

                            results.AddRange(recentOrPinned);
                        }
                        break;
                }
            }
            else
            {
                // Non-empty search query: search across the appropriate scope
                IEnumerable<LauncherItem> pool = _allItems.Where(i => !i.IsHidden);
                if (activeTab == "pinned")
                    pool = pool.Where(i => i.IsPinned);
                else if (activeTab == "technapa")
                    pool = pool.Where(i => i.IsTechNapaApp);
                else if (activeTab == "custom")
                    pool = pool.Where(i => i.IsCustom || i.HasAlias || i.RunAsAdmin);

                string normalizedQuery = RemoveDiacritics(q).ToLowerInvariant();
                var scored = new List<(LauncherItem item, int score)>();
                foreach (var item in pool)
                {
                    int score = ComputeSearchScore(item, normalizedQuery);
                    if (score > 0)
                    {
                        scored.Add((item, score));
                    }
                }

                results.AddRange(scored
                    .OrderByDescending(x => x.score)
                    .ThenByDescending(x => x.item.LastLaunchedAt ?? DateTime.MinValue)
                    .ThenByDescending(x => x.item.LaunchCount)
                    .ThenBy(x => x.item.Name)
                    .Take(60)
                    .Select(x => x.item));

                // Direct path or URL launch fallback if user typed a path or URL
                if ((q.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     q.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                     (q.Length > 3 && Path.IsPathRooted(q) && (File.Exists(q) || Directory.Exists(q)))) &&
                    results.All(r => !string.Equals(r.TargetPath, q, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Insert(0, new LauncherItem
                    {
                        Id = "action:open:" + q,
                        Name = $"Ouvrir « {q} »",
                        TargetPath = q,
                        Category = "Exécution directe",
                        SourceType = "System",
                        IsActionRow = true,
                        IconImage = Win32Interop.GetFileIcon(q)
                    });
                }
            }

            // Assign Alt+1..9 shortcut hints and refresh relative time strings
            for (int i = 0; i < results.Count; i++)
            {
                results[i].RefreshTimeDisplay();
                results[i].ShortcutHint = i < 9 ? $"Alt+{i + 1}" : string.Empty;
            }

            return results;
        }

        private static int ComputeSearchScore(LauncherItem item, string query)
        {
            if (string.IsNullOrEmpty(query))
                return 0;

            string name = RemoveDiacritics(item.Name).ToLowerInvariant();
            string alias = RemoveDiacritics(item.Alias ?? string.Empty).ToLowerInvariant();
            string category = RemoveDiacritics(item.Category ?? string.Empty).ToLowerInvariant();
            string fileName = RemoveDiacritics(Path.GetFileNameWithoutExtension(item.TargetPath) ?? string.Empty).ToLowerInvariant();

            int score = 0;

            // 1. Alias match (highest priority)
            if (!string.IsNullOrWhiteSpace(alias))
            {
                var tokens = alias.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var token in tokens)
                {
                    if (token == query)
                    {
                        score = Math.Max(score, 1200);
                    }
                    else if (token.StartsWith(query, StringComparison.Ordinal))
                    {
                        score = Math.Max(score, 950);
                    }
                }
            }

            // 2. Exact or prefix match on Name
            if (name == query || fileName == query)
            {
                score = Math.Max(score, 1100);
            }
            else if (name.StartsWith(query, StringComparison.Ordinal) || fileName.StartsWith(query, StringComparison.Ordinal))
            {
                score = Math.Max(score, 900);
            }

            // 3. Word-boundary prefix match or CamelCase/Initials match
            if (score < 850)
            {
                var words = name.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Any(w => w.StartsWith(query, StringComparison.Ordinal)))
                {
                    score = Math.Max(score, 800);
                }

                // Acronym / initials match (e.g. "ob" -> "OpenBuilder", "bs" -> "Bambu Studio")
                string initials = GetInitialsAndCapitals(item.Name).ToLowerInvariant();
                if (initials.StartsWith(query, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 820);
                }
            }

            // 4. Substring match in Name, FileName, or Category
            if (score < 700)
            {
                int idx = name.IndexOf(query, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    score = Math.Max(score, 680 - Math.Min(idx * 5, 100));
                }
                else if (fileName.Contains(query, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 600);
                }
                else if (category.Contains(query, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 480);
                }
            }

            // 5. Subsequence fuzzy match on Name (for quick typos / abbreviations)
            if (score == 0 && query.Length >= 2 && IsSubsequence(query, name))
            {
                score = 320;
            }

            if (score == 0)
                return 0;

            // Boosts for Pinned, TechNapa, Recency, and LaunchCount
            if (item.IsPinned)
                score += 90;
            if (item.IsTechNapaApp)
                score += 45;
            if (item.LastLaunchedAt.HasValue)
            {
                double hoursAgo = (DateTime.Now - item.LastLaunchedAt.Value).TotalHours;
                if (hoursAgo < 1) score += 110;
                else if (hoursAgo < 24) score += 75;
                else if (hoursAgo < 168) score += 40;
                else score += 15;
            }
            score += Math.Min(item.LaunchCount * 6, 90);

            return score;
        }

        private static bool IsSubsequence(string needle, string haystack)
        {
            int ni = 0;
            for (int hi = 0; hi < haystack.Length && ni < needle.Length; hi++)
            {
                if (haystack[hi] == needle[ni])
                    ni++;
            }
            return ni == needle.Length;
        }

        private static string GetInitialsAndCapitals(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var sb = new StringBuilder();
            bool prevSep = true;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c) || c == '-' || c == '_')
                {
                    prevSep = true;
                }
                else
                {
                    if (prevSep || char.IsUpper(c) || char.IsDigit(c))
                        sb.Append(c);
                    prevSep = false;
                }
            }
            return sb.ToString();
        }

        private static string RemoveDiacritics(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var normalized = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private static readonly DataTable _calcTable = new();

        private static bool TryEvaluateMathExpression(string input, out string formattedResult)
        {
            formattedResult = string.Empty;
            string expr = input.StartsWith("=") ? input.Substring(1).Trim() : input.Trim();
            if (string.IsNullOrWhiteSpace(expr) || expr.Length > 64)
                return false;

            // Only evaluate if it contains digits, balanced parentheses, and at least one math operator (+, -, *, /, %)
            bool hasDigit = false;
            bool hasOp = false;
            int parenDepth = 0;
            foreach (char c in expr)
            {
                if (char.IsDigit(c)) hasDigit = true;
                else if (c == '+' || c == '-' || c == '*' || c == '/' || c == '%') hasOp = true;
                else if (c == '(') parenDepth++;
                else if (c == ')')
                {
                    parenDepth--;
                    if (parenDepth < 0) return false;
                }
                else if (c != ' ' && c != '.' && c != ',')
                    return false;
            }

            if (parenDepth != 0 || !hasDigit || (!hasOp && !input.StartsWith("=")))
                return false;

            try
            {
                string normalizedExpr = expr.Replace(',', '.');
                object? val = _calcTable.Compute(normalizedExpr, null);
                if (val == null || val is DBNull)
                    return false;

                double d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d))
                    return false;

                formattedResult = d.ToString("G12", CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void RegisterItem(LauncherItem item)
        {
            string key = MakeKey(item.TargetPath, item.Arguments);
            if (_byKey.ContainsKey(key))
                return;

            _byKey[key] = item;
            _allItems.Add(item);
        }

        private static string MakeKey(string targetPath, string? arguments)
        {
            string p = (targetPath ?? string.Empty).Trim().Trim('"').ToLowerInvariant();
            string a = (arguments ?? string.Empty).Trim().ToLowerInvariant();
            return string.IsNullOrEmpty(a) ? p : $"{p}::{a}";
        }

        private static string GetFriendlyExecutableName(string exePath, string fallback)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription) &&
                    !info.FileDescription.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    string desc = info.FileDescription.Trim();
                    int dashIdx = desc.IndexOf(" - ", StringComparison.Ordinal);
                    if (dashIdx > 2 && desc.Length > 32)
                    {
                        desc = desc.Substring(0, dashIdx).Trim();
                    }
                    int parenIdx = desc.IndexOf(" (", StringComparison.Ordinal);
                    if (parenIdx > 2 && desc.Length > 28)
                    {
                        desc = desc.Substring(0, parenIdx).Trim();
                    }
                    return desc;
                }
                if (!string.IsNullOrWhiteSpace(info.ProductName))
                {
                    return info.ProductName.Trim();
                }
            }
            catch
            {
                // Ignore version info errors
            }
            return fallback;
        }

        private static string MakeDefaultTechNapaAlias(string name)
        {
            string clean = name.Split('-')[0].Trim();
            string initials = GetInitialsAndCapitals(clean).ToLowerInvariant();
            if (initials.Length >= 2 && initials.Length <= 6)
                return initials;
            return clean.ToLowerInvariant();
        }

        private static string InferCategory(string targetPath, string name)
        {
            if (targetPath.StartsWith(@"C:\App\", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("TN", StringComparison.Ordinal) ||
                name.Contains("OpenBuilder", StringComparison.OrdinalIgnoreCase))
                return "TechNapa";

            string combined = (targetPath + " " + name).ToLowerInvariant();
            if (combined.Contains("bambu") || combined.Contains("orca") || combined.Contains("prusa") ||
                combined.Contains("blender") || combined.Contains("freecad") || combined.Contains("fusion") ||
                combined.Contains("solidworks") || combined.Contains("quicksurface") || combined.Contains("mesh") ||
                combined.Contains("xtool") || combined.Contains("lightburn"))
                return "CAO & Maker 3D";

            if (combined.Contains("visual studio") || combined.Contains("vscode") || combined.Contains("code.exe") ||
                combined.Contains("git") || combined.Contains("python") || combined.Contains("node") ||
                combined.Contains("terminal") || combined.Contains("powershell") || combined.Contains("antigravity"))
                return "Développement";

            if (combined.Contains("chrome") || combined.Contains("edge") || combined.Contains("firefox") ||
                combined.Contains("brave") || combined.Contains("discord") || combined.Contains("slack"))
                return "Web & Communication";

            if (combined.Contains(@"c:\windows\"))
                return "Système";

            return "Application";
        }

        private static bool IsExcludedSystemProcess(string exePath)
        {
            string fileName = Path.GetFileName(exePath).ToLowerInvariant();
            string lowerPath = exePath.ToLowerInvariant();

            if (fileName == "tnlauncher.exe" ||
                fileName == "tndock.exe" ||
                fileName == "tntaskbar.exe" ||
                fileName == "applicationframehost.exe" ||
                fileName == "shellexperiencehost.exe" ||
                fileName == "startmenuexperiencehost.exe" ||
                fileName == "searchhost.exe" ||
                fileName == "textinputhost.exe" ||
                fileName == "widgetservice.exe" ||
                fileName == "widgets.exe" ||
                fileName == "systemsettings.exe" ||
                fileName == "lockapp.exe" ||
                fileName == "svchost.exe" ||
                fileName == "dwm.exe" ||
                fileName == "conhost.exe" ||
                fileName == "csrss.exe" ||
                fileName == "ctfmon.exe" ||
                fileName == "dllhost.exe" ||
                fileName == "sihost.exe" ||
                fileName == "taskhostw.exe" ||
                fileName == "runtimebroker.exe" ||
                fileName == "backgroundtaskhost.exe" ||
                fileName == "securityhealthsystray.exe" ||
                fileName.Contains("unins") ||
                fileName.Contains("setup") ||
                fileName.Contains("updater") ||
                fileName.Contains("crashpad") ||
                fileName.Contains("helper"))
            {
                return true;
            }

            if (lowerPath.Contains(@"\windows\systemapps\") ||
                lowerPath.Contains(@"\windows\immersivecontrolpanel\"))
            {
                return true;
            }

            return false;
        }

        private static bool IsNoisyShortcutName(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("uninstall") ||
                   lower.Contains("désinstaller") ||
                   lower.Contains("desinstaller") ||
                   lower.Contains("readme") ||
                   lower.Contains("release notes") ||
                   lower.Contains("website") ||
                   lower.Contains("site web") ||
                   lower.Contains("documentation") ||
                   lower.Contains("manual") ||
                   lower.Contains("license");
        }

        private static IEnumerable<string> EnumerateFilesSafe(string root, string pattern, int maxDepth)
        {
            var stack = new Stack<(string dir, int depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                var (currDir, depth) = stack.Pop();
                string[]? files = null;
                try
                {
                    files = Directory.GetFiles(currDir, pattern);
                }
                catch
                {
                    // Skip inaccessible directory
                }

                if (files != null)
                {
                    foreach (var f in files)
                        yield return f;
                }

                if (depth < maxDepth)
                {
                    try
                    {
                        foreach (var sub in Directory.GetDirectories(currDir))
                        {
                            stack.Push((sub, depth + 1));
                        }
                    }
                    catch
                    {
                        // Skip inaccessible directory
                    }
                }
            }
        }

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        // Au démarrage : recrée l'entrée Run seulement si elle a disparu, pour qu'une copie de
        // développement (bin\Debug, aperçu) ne remplace pas le chemin de la version publiée.
        private void EnsureStartWithWindowsRegistered()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                if (key?.GetValue("TNLauncher") == null)
                {
                    SetStartWithWindows(true);
                }
            }
            catch
            {
                // Ignore registry errors
            }
        }

        public void SetStartWithWindows(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key == null) return;

                if (enable)
                {
                    // Chemin du programme réellement exécuté (S-02) : jamais un chemin écrit en dur.
                    string? exePath = Environment.ProcessPath;
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;
                    key.SetValue("TNLauncher", $"\"{exePath}\" --tray");
                }
                else
                {
                    key.DeleteValue("TNLauncher", throwOnMissingValue: false);
                }

                Config.StartWithWindows = enable;
                SaveConfig();
            }
            catch
            {
                // Ignore registry errors
            }
        }
    }
}
