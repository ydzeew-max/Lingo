using System;
using System.IO;
using System.Text.Json;
using Lingo.Models;

namespace Lingo.Services
{
    public class SettingsService
    {
        private static readonly string FolderPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Lingo"
        );
        private static readonly string FilePath = Path.Combine(FolderPath, "settings.json");
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public AppSettings CurrentSettings { get; private set; }

        public SettingsService()
        {
            CurrentSettings = Load();
            try
            {
                ShellContextMenuService.EnsureRegisteredOnStartup(CurrentSettings.EnableShellContextMenu);
            }
            catch { }
        }

        public AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json);
                    if (settings != null) return settings;
                }
            }
            catch { }

            return new AppSettings();
        }

        public void Save(AppSettings settings, bool syncShellContextMenu = true)
        {
            try
            {
                CurrentSettings = settings;
                Directory.CreateDirectory(FolderPath);
                string json = JsonSerializer.Serialize(settings, JsonOptions);
                File.WriteAllText(FilePath, json);

                if (syncShellContextMenu)
                {
                    try
                    {
                        ShellContextMenuService.SetContextMenuEnabled(settings.EnableShellContextMenu);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}
