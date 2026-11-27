using System;
using System.IO;
using System.Linq;
using System.Windows;
using AccessibleDocWriter.Core.Settings;
using HueThemeKit;

namespace AccessibleDocWriter;

public partial class App : Application
{
    /// <summary>The one settings file, next to the exe: removing the app's folder removes every trace.</summary>
    public static string SettingsPath { get; } = Path.Combine(AppContext.BaseDirectory, "AccessibleDocWriter.json");

    public static AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        HueContrast.Follow(this);
        Settings = AppSettings.Load(SettingsPath);

        var window = new AccessibleDocWriter.MainWindow(e.Args.FirstOrDefault());
        this.MainWindow = window;
        window.Show();
    }

    /// <summary>False when the folder cannot be written; the settings then last for this run only.</summary>
    public static bool SaveSettings() => Settings.Save(SettingsPath);
}
