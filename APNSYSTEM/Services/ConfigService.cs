using System.IO;
using System.Text.Json;
using APNSYSTEM.Models;

namespace APNSYSTEM.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string ConfigDirectory { get; }
    public string ConfigFilePath { get; }
    public string BackupFilePath { get; }

    public ConfigService()
    {
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string candidateDir = Path.Combine(programData, "APNSYSTEM");

        if (TryEnsureWritableDirectory(candidateDir))
        {
            ConfigDirectory = candidateDir;
        }
        else
        {
            ConfigDirectory = Path.Combine(AppContext.BaseDirectory, "config");
            Directory.CreateDirectory(ConfigDirectory);
        }

        ConfigFilePath = Path.Combine(ConfigDirectory, "config.json");
        BackupFilePath = Path.Combine(ConfigDirectory, "config.json.bak");
    }

    public AppConfig Load()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return CreateDefaultConfig();
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            AppConfig? config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            return config is not null ? Normalize(config) : CreateDefaultConfig();
        }
        catch
        {
            // Fallback to backup if main config was corrupted
            if (File.Exists(BackupFilePath))
            {
                try
                {
                    string backupJson = File.ReadAllText(BackupFilePath);
                    AppConfig? backup = JsonSerializer.Deserialize<AppConfig>(backupJson, JsonOptions);
                    if (backup is not null)
                    {
                        return Normalize(backup);
                    }
                }
                catch
                {
                    // Ignore backup read failure and return default
                }
            }

            return CreateDefaultConfig();
        }
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(ConfigDirectory);
        config.LastModified = DateTimeOffset.Now;

        string json = JsonSerializer.Serialize(config, JsonOptions);
        string tempPath = ConfigFilePath + ".tmp";

        File.WriteAllText(tempPath, json);

        if (File.Exists(ConfigFilePath))
        {
            File.Copy(ConfigFilePath, BackupFilePath, overwrite: true);
        }

        File.Move(tempPath, ConfigFilePath, overwrite: true);
    }

    public string ExportReport(SystemReport report)
    {
        string outputPath = Path.Combine(AppContext.BaseDirectory, "report.json");
        string json = JsonSerializer.Serialize(report, JsonOptions);
        File.WriteAllText(outputPath, json);
        return outputPath;
    }

    public static AppConfig CreateDefaultConfig()
    {
        return new AppConfig
        {
            SchemaVersion = 1,
            LastModified = DateTimeOffset.Now,
            Settings = new AppSettings(),
            Seats =
            [
                new SeatConfig { SeatNumber = 1, Name = "Seat 1", IsEnabled = true },
                new SeatConfig { SeatNumber = 2, Name = "Seat 2", IsEnabled = true }
            ],
            Students =
            [
                new StudentProfile
                {
                    Username = "stu1",
                    DisplayName = "Student 1",
                    HomeFolderPath = @"C:\APNSYSTEM\Students\stu1"
                },
                new StudentProfile
                {
                    Username = "stu2",
                    DisplayName = "Student 2",
                    HomeFolderPath = @"C:\APNSYSTEM\Students\stu2"
                }
            ]
        };
    }

    private static AppConfig Normalize(AppConfig config)
    {
        config.Settings ??= new AppSettings();
        config.Seats ??= [];
        config.Students ??= [];

        for (int i = 0; i < config.Seats.Count; i++)
        {
            SeatConfig seat = config.Seats[i];
            if (seat.SeatNumber <= 0)
            {
                seat.SeatNumber = i + 1;
            }
            if (string.IsNullOrWhiteSpace(seat.Name))
            {
                seat.Name = $"Seat {seat.SeatNumber}";
            }
        }

        return config;
    }

    private static bool TryEnsureWritableDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            string probe = Path.Combine(path, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
