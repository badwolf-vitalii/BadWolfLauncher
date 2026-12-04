using System;
using System.IO;
using System.Threading;
using System.Windows;
using BadWolfLauncher.Core;
using BadWolfLauncher.Services;
using BadWolfLauncher.ViewModels;

namespace BadWolfLauncher;

public partial class App : System.Windows.Application
{
    private readonly bool _skipStartup;
    private Mutex? _instance;
    private bool _ownsMutex;
    private MainWindow? _window;

    public App() : this(false) { }

    internal App(bool skipStartup) => _skipStartup = skipStartup;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (_skipStartup) return;
        base.OnStartup(e);
        try
        {
            _instance = new Mutex(true, @"Local\BadWolfLauncher.SingleInstance", out _ownsMutex);
            if (!_ownsMutex) { Shutdown(); return; }

            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BadWolfLauncher");
            var viewModel = new MainViewModel(new ShortcutStore(Path.Combine(directory, "shortcuts.db")),
                new SettingsStore(Path.Combine(directory, "settings.json")));
            _window = new MainWindow(viewModel, favicons: new WebsiteFaviconService(Path.Combine(directory, "Favicons")));
            MainWindow = _window;
            _window.InitializeBackground();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not start BadWolfLauncher.\n\n" + ex.Message,
                "BadWolfLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _window?.Dispose();
        if (_ownsMutex) _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
