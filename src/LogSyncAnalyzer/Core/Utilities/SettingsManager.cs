using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LogSyncAnalyzer.Core.Utilities
{
    public class AppSettings
    {
        public string Theme { get; set; } = "Dark";
        public string DetailPanelPosition { get; set; } = "Right";
        public string SyntaxHighlightMode { get; set; } = "Auto";
        public string ActiveProfile { get; set; } = "Varsayilan";
    }

    public class LayoutProfile
    {
        public string Name { get; set; } = "Varsayilan";
        public string DetailPanelPosition { get; set; } = "Right";
        public string SyntaxHighlightMode { get; set; } = "Auto";
        public string Theme { get; set; } = "Dark";
    }

    public class ProfileStore
    {
        public List<LayoutProfile> Profiles { get; set; } = new()
        {
            new LayoutProfile { Name = "Varsayilan", DetailPanelPosition = "Right", SyntaxHighlightMode = "Auto", Theme = "Dark" },
            new LayoutProfile { Name = "Analiz Modu", DetailPanelPosition = "Bottom", SyntaxHighlightMode = "XML", Theme = "Dark" },
            new LayoutProfile { Name = "Aydinlik", DetailPanelPosition = "Right", SyntaxHighlightMode = "Auto", Theme = "Light" }
        };
    }

    public static class SettingsManager
    {
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LogSyncAnalyzer");

        private static readonly string SettingsFilePath = Path.Combine(SettingsDirectory, "Settings.json");
        private static readonly string ProfilesFilePath = Path.Combine(SettingsDirectory, "Profiles.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string json = File.ReadAllText(SettingsFilePath);
                    return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Ayarlar yuklenirken hata.", ex);
            }
            return new AppSettings();
        }

        public static void Save(AppSettings settings)
        {
            try
            {
                EnsureDirectory();
                var options = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(settings, options));
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Ayarlar kaydedilirken hata.", ex);
            }
        }

        public static ProfileStore LoadProfiles()
        {
            try
            {
                if (File.Exists(ProfilesFilePath))
                {
                    string json = File.ReadAllText(ProfilesFilePath);
                    return JsonSerializer.Deserialize<ProfileStore>(json) ?? new ProfileStore();
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Profiller yuklenirken hata.", ex);
            }
            return new ProfileStore();
        }

        public static void SaveProfiles(ProfileStore store)
        {
            try
            {
                EnsureDirectory();
                var options = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(ProfilesFilePath, JsonSerializer.Serialize(store, options));
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Profiller kaydedilirken hata.", ex);
            }
        }

        public static void Reset()
        {
            try
            {
                if (File.Exists(SettingsFilePath)) File.Delete(SettingsFilePath);
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Ayarlar sifirlanirken hata.", ex);
            }
        }

        private static void EnsureDirectory()
        {
            if (!Directory.Exists(SettingsDirectory))
                Directory.CreateDirectory(SettingsDirectory);
        }
    }
}
