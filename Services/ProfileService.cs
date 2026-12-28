using Gamelist_Manager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IniData = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, string>>;

namespace Gamelist_Manager.Services
{
    public class ProfileService
    {
        #region Fields & Constants

        private static ProfileService? _instance;

        public const string DefaultProfileName = "Default";
        private const string AppIniSection = "App";
        private const string ActiveProfileKey = "ActiveProfile";

        private readonly string _iniFolder;
        private readonly string _profilesFolder;
        private readonly string _appIniPath;

        private static readonly object _profileMigrationLock = new();


        #endregion

        #region Public Properties

        public static ProfileService Instance => _instance ??= new ProfileService();

        public string ActiveProfile { get; private set; }

        public bool NoProfilesExist { get; private set; }

        public string ActiveProfilePath => GetProfilePath(ActiveProfile);

        #endregion

        #region Constructor

        private ProfileService()
        {
            _iniFolder = Path.Combine(AppContext.BaseDirectory, "ini");
            _profilesFolder = Path.Combine(_iniFolder, "Profiles");
            _appIniPath = Path.Combine(_iniFolder, "app.ini");

            Directory.CreateDirectory(_iniFolder);
            Directory.CreateDirectory(_profilesFolder);

            NoProfilesExist = !Directory.EnumerateFiles(_profilesFolder, "*.ini").Any();
            ActiveProfile = ReadActiveProfile();

            if (!NoProfilesExist)
                MigrateProfile(ActiveProfilePath);
        }

        #endregion

        #region Public Methods

        public static bool IsValidProfileName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
                name.IndexOfAny(['/', '\\']) >= 0 || name.Any(char.IsControl) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;

            if (OperatingSystem.IsWindows())
            {
                if (name.EndsWith(' ') || name.EndsWith('.')) return false;
                var stem = name.Split('.')[0];
                if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
                    stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                    stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
                    stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                    (stem.Length == 4 && stem[3] is >= '1' and <= '9' &&
                     (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                      stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))))
                    return false;
            }

            return true;
        }

        public string GetProfilePath(string profileName)
        {
            if (!IsValidProfileName(profileName))
                throw new ArgumentException("Profile names must be valid file names without directory separators.", nameof(profileName));

            return Path.Combine(_profilesFolder, profileName + ".ini");
        }

        public List<string> GetProfiles()
        {
            return Directory.EnumerateFiles(_profilesFolder, "*.ini")
                .Select(f => Path.GetFileNameWithoutExtension(f)!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public void SetActiveProfile(string profileName)
        {
            MigrateProfile(GetProfilePath(profileName));
            ActiveProfile = profileName;
            WriteActiveProfile(profileName);
        }

        public bool CreateProfile(string name, bool copyFromActive)
        {
            if (!IsValidProfileName(name)) return false;

            var newPath = GetProfilePath(name);
            if (File.Exists(newPath)) return false;

            if (copyFromActive)
            {
                var sourcePath = ActiveProfilePath;
                if (File.Exists(sourcePath))
                    File.Copy(sourcePath, newPath);
                else
                    IniFileService.WriteIniFile(newPath, SettingsService.Instance.BuildDefaultSections());
            }
            else
            {
                IniFileService.WriteIniFile(newPath, SettingsService.Instance.BuildDefaultSections());
            }

            return true;
        }

        public bool RenameProfile(string oldName, string newName)
        {
            if (!IsValidProfileName(oldName) || !IsValidProfileName(newName)) return false;

            var oldPath = GetProfilePath(oldName);
            var newPath = GetProfilePath(newName);

            if (!File.Exists(oldPath) || File.Exists(newPath)) return false;

            File.Move(oldPath, newPath);

            if (string.Equals(ActiveProfile, oldName, StringComparison.OrdinalIgnoreCase))
            {
                ActiveProfile = newName;
                WriteActiveProfile(newName);
                SettingsService.Instance.SwitchProfile(newPath);
            }

            return true;
        }

        public bool CreateProfileFromTemplate(string name, Dictionary<string, string> connectionOverrides, bool overwrite = false)
        {
            if (!IsValidProfileName(name)) return false;

            var newPath = GetProfilePath(name);
            if (File.Exists(newPath))
            {
                if (!overwrite) return false;
                File.Delete(newPath);
            }

            var sections = SettingsService.Instance.BuildDefaultSections();

            foreach (var kvp in connectionOverrides)
                sections[SettingKeys.ConnectionSection][kvp.Key] = kvp.Value;

            IniFileService.WriteIniFile(newPath, sections);
            return true;
        }

        // Creates a new profile with default settings and sets its ProfileType in the [Profile]
        // section. Appends a numeric suffix to the name if it is already taken.
        // Returns the final profile name, or null if creation failed.
        public string? CreateTypedProfile(string name, string profileType)
        {
            var candidate = name?.Trim() ?? string.Empty;
            if (!IsValidProfileName(candidate)) return null;

            var finalName = candidate;
            var counter = 2;
            while (File.Exists(GetProfilePath(finalName)))
                finalName = $"{candidate} {counter++}";

            var sections = SettingsService.Instance.BuildDefaultSections();
            sections[SettingKeys.ProfileSection][SettingKeys.ProfileType.Key] = profileType;

            if (profileType == SettingKeys.ProfileTypeEsDe)
                ApplyEsDeDefaults(sections);

            IniFileService.WriteIniFile(GetProfilePath(finalName), sections);
            return finalName;
        }

        // Reads the ProfileType from the given profile's INI file.
        // Reads the ProfileType from the given profile's [Profile] section.
        public string GetProfileType(string profileName)
        {
            var path = GetProfilePath(profileName);
            var profileSection = IniFileService.GetSection(path, SettingKeys.ProfileSection);
            if (profileSection != null && profileSection.TryGetValue(SettingKeys.ProfileType.Key, out var value))
                return value;
            return SettingKeys.ProfileTypeEs;
        }

        // Returns true when the profile is ES-DE type AND has a valid, existing root folder configured.
        public bool IsEsDeRootConfigured(string profileName)
        {
            if (!SettingKeys.GetProfileTypeOption(GetProfileType(profileName)).ShowsEsDePathsSection)
                return true;

            var section = IniFileService.GetSection(GetProfilePath(profileName), SettingKeys.EsDeSection);
            return section != null
                && section.TryGetValue(SettingKeys.EsDeRoot.Key, out var root)
                && !string.IsNullOrWhiteSpace(root)
                && Directory.Exists(root);
        }

        public bool DeleteProfile(string name)
        {
            if (!IsValidProfileName(name)) return false;

            if (string.Equals(name, ActiveProfile, StringComparison.OrdinalIgnoreCase))
                return false;

            if (GetProfiles().Count <= 1)
                return false;

            var path = GetProfilePath(name);
            if (!File.Exists(path)) return false;

            File.Delete(path);
            return true;
        }

        // Creates (or recreates) the Default profile with the given type.
        public void CreateDefaultProfile(string profileType)
        {
            var path = GetProfilePath(DefaultProfileName);
            if (File.Exists(path))
                File.Delete(path);

            var sections = SettingsService.Instance.BuildDefaultSections();
            sections[SettingKeys.ProfileSection][SettingKeys.ProfileType.Key] = profileType;

            if (profileType == SettingKeys.ProfileTypeEsDe)
                ApplyEsDeDefaults(sections);

            IniFileService.WriteIniFile(path, sections);

            SettingsService.Instance.SwitchProfile(path);
        }

        public void ClearNoProfilesFlag()
        {
            NoProfilesExist = false;
        }

        // Reads the active profile, merges the supplied updates, and writes it back.
        public void Save(Dictionary<string, Dictionary<string, string>> updates)
        {
            var existing = IniFileService.ReadIniFile(ActiveProfilePath);
            foreach (var (section, keys) in updates)
            {
                if (!existing.ContainsKey(section))
                    existing[section] = [];
                foreach (var (k, v) in keys)
                    existing[section][k] = v;
            }
            IniFileService.WriteIniFile(ActiveProfilePath, existing);
            MigrateProfile(ActiveProfilePath);
            SettingsService.Instance.InvalidateCache();
        }

        public void SaveRecentFiles(List<string> recentFiles)
        {
            var dict = recentFiles
                .Where(f => !string.IsNullOrEmpty(f))
                .Select((f, i) => (Key: $"file{i + 1}", Value: f))
                .ToDictionary(x => x.Key, x => x.Value);

            // Recent files are an ordered list: replacing the section removes old tail entries.
            var sections = IniFileService.ReadIniFile(ActiveProfilePath);
            sections[SettingKeys.RecentFilesSection] = dict;
            IniFileService.WriteIniFile(ActiveProfilePath, sections);
            MigrateProfile(ActiveProfilePath);
            SettingsService.Instance.InvalidateCache();
        }

        #endregion

        #region Private Methods

        // ES-DE profiles don't use batocera connection defaults or media paths.
        private static void ApplyEsDeDefaults(IniData sections)
        {
            sections[SettingKeys.ConnectionSection][SettingKeys.HostName.Key] = "";
            sections[SettingKeys.ConnectionSection][SettingKeys.UserID.Key] = "";
            sections[SettingKeys.ConnectionSection][SettingKeys.Password.Key] = "";
            sections[SettingKeys.MediaPathsSection].Clear();
        }

        private string ReadActiveProfile()
        {
            var sections = IniFileService.ReadIniFile(_appIniPath);
            if (sections.TryGetValue(AppIniSection, out var section) &&
                section.TryGetValue(ActiveProfileKey, out var name) &&
                IsValidProfileName(name))
            {
                return name;
            }
            return DefaultProfileName;
        }

        private void WriteActiveProfile(string profileName)
        {
            IniFileService.WriteIniFile(_appIniPath, new IniData
            {
                [AppIniSection] = new Dictionary<string, string>
                {
                    [ActiveProfileKey] = profileName
                }
            });
        }

        // Normalises a single profile INI file against the current set of known settings.
        // For sections driven by AllDefinitions: adds missing keys with defaults, removes obsolete keys.
        // For the Scraper section: adds missing known keys only — never removes (source keys are dynamic).
        // For MediaPaths: adds missing keys with defaults only — never removes (user paths are preserved).
        // RecentFiles is left entirely untouched.
        // Writes the file back only if at least one change was made.
        internal static void MigrateProfile(string profilePath)
        {
            if (!File.Exists(profilePath)) return;

            lock (_profileMigrationLock)
            {
                var sections = IniFileService.ReadIniFile(profilePath);
                var changed = false;

                // Convert the old checkbox before default keys are added and obsolete keys removed.
                if (sections.TryGetValue(SettingKeys.ScraperOptionsSection, out var options) &&
                    !options.Keys.Contains(SettingKeys.ScreenScraperNamePriority.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string legacyKey = $"{ScraperRegistry.ScreenScraper.Name}_NamesLanguageFirst";
                    var legacy = options.FirstOrDefault(pair => pair.Key.Equals(legacyKey, StringComparison.OrdinalIgnoreCase));
                    if (bool.TryParse(legacy.Value, out bool languageFirst) && languageFirst)
                    {
                        options[SettingKeys.ScreenScraperNamePriority.Key] = nameof(GameNamePriority.SelectedLanguage);
                        changed = true;
                    }
                }

                // Build the expected key/default map grouped by section from AllDefinitions.
                var expectedBySection = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var def in SettingKeys.AllDefinitions)
                {
                    var (section, key, defaultStr) = def switch
                    {
                        SettingDef<string> s => (s.Section, s.Key, s.Default),
                        SettingDef<bool> b => (b.Section, b.Key, b.Default.ToString()),
                        SettingDef<int> i => (i.Section, i.Key, i.Default.ToString()),
                        _ => throw new InvalidOperationException($"Unsupported SettingDef type: {def.GetType()}")
                    };

                    if (!expectedBySection.TryGetValue(section, out var sectionMap))
                    {
                        sectionMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        expectedBySection[section] = sectionMap;
                    }
                    sectionMap[key] = defaultStr;
                }

                // Add missing keys and prune obsolete keys for each managed section.
                foreach (var (section, expectedKeys) in expectedBySection)
                {
                    if (!sections.TryGetValue(section, out var existing))
                    {
                        existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        sections[section] = existing;
                    }

                    // Add any key that is missing.
                    foreach (var (key, defaultValue) in expectedKeys)
                    {
                        var existingKey = existing.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                        if (existingKey == null)
                        {
                            existing[key] = defaultValue;
                            changed = true;
                        }
                        else if (existingKey != key)
                        {
                            var value = existing[existingKey];
                            existing.Remove(existingKey);
                            existing[key] = value;
                            changed = true;
                        }
                    }

                    // Remove obsolete keys — but NOT in ScrapersSection which has dynamic runtime keys.
                    if (section.Equals(SettingKeys.ScrapersSection, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var obsolete = existing.Keys
                        .Where(k => !expectedKeys.ContainsKey(k))
                        .ToList();
                    foreach (var key in obsolete)
                    {
                        existing.Remove(key);
                        changed = true;
                    }
                }

                // Backfill any missing MediaPaths keys with schema defaults.
                // Existing entries are never modified — user paths and enabled flags are preserved.
                if (!sections.TryGetValue(SettingKeys.MediaPathsSection, out var mediaPaths))
                {
                    mediaPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections[SettingKeys.MediaPathsSection] = mediaPaths;
                }

                foreach (var (key, defaultValue) in SettingKeys.DefaultMediaPaths)
                {
                    if (!mediaPaths.ContainsKey(key))
                    {
                        mediaPaths[key] = defaultValue;
                        changed = true;
                    }
                }

                if (changed)
                    IniFileService.WriteIniFile(profilePath, sections);
            }
        }

        #endregion
    }
}