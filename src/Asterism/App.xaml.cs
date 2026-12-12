using System.IO;
using System.IO.Pipes;
using System.Windows;
using Asterism.Core;
using Microsoft.Win32;

namespace Asterism;

public partial class App : System.Windows.Application
{
    private readonly string _dataDir;
    private readonly string _startedVia;
    private readonly bool _startInTray;

    private AsterismEngine? _engine;
    private MainWindow? _mainWindow;
    private CancellationTokenSource? _pipeCts;

    public App(string? dataDir = null, string startedVia = "Started manually", bool startInTray = false)
    {
        _dataDir = dataDir ?? TimeHelper.DefaultDataDir;
        _startedVia = startedVia;
        _startInTray = startInTray;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            System.Windows.Controls.ToolTipService.ToolTipOpeningEvent,
            new System.Windows.Controls.ToolTipEventHandler((_, args) =>
            {
                if (_engine is not null && !_engine.Config.Data.Settings.ShowTooltips)
                    args.Handled = true;
            }));

        AsterismEngine.AppVersion = AppInfo.Version;
        _engine = new AsterismEngine(dataDir: _dataDir, startedVia: _startedVia);
        if (Program.RestoreMessage is { } restored)
        {
            bool failed = restored.StartsWith("WARN:", StringComparison.Ordinal);
            _engine.LogLine(failed ? "WARN" : "INFO", failed ? restored[5..] : restored);
        }

        // Only the real copy (default data folder) may repair the startup entry, never a test copy run with --data-dir.
        bool isDefaultData = Path.GetFullPath(_dataDir).TrimEnd('\\').Equals(Path.GetFullPath(TimeHelper.DefaultDataDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (isDefaultData && StartupRegistry.RepairMissingTarget() is { } repaired) _engine.LogLine("INFO", repaired);

        // Theme from Settings (system, light or dark); MainWindow re-applies it when the setting changes.
        ThemeHelper.ApplyTheme(Resources, _engine.Config.Data.Settings.Theme);
        SystemEvents.UserPreferenceChanged += OnSystemThemeChanged;

        _mainWindow = new MainWindow(_engine, _startInTray);
        MainWindow = _mainWindow;
        if (!_startInTray)
            _mainWindow.Show();

        StartActivationPipeListener();

        // First start: no settings yet, so the guided setup opens over the main window.
        if (_mainWindow.NeedsGuidedSetup())
            _mainWindow.Dispatcher.BeginInvoke(() => _mainWindow.ShowGuidedSetup(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private void OnSystemThemeChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        // Only matters when the setting is "system"; for light or dark ApplyTheme changes nothing.
        Dispatcher.Invoke(() => ThemeHelper.ApplyTheme(Resources, _engine?.Config.Data.Settings.Theme ?? "system"));
    }

    private void StartActivationPipeListener()
    {
        _pipeCts = new CancellationTokenSource();
        var token = _pipeCts.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Program.ActivatePipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    _ = await reader.ReadLineAsync(token);
                    Dispatcher.Invoke(() => _mainWindow?.RestoreFromTray());
                }
                catch (OperationCanceledException) { break; }
                catch (IOException)
                {
                    // A second copy connected and left early; wait briefly and listen again.
                    try { await Task.Delay(500, token); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }, token);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemThemeChanged;
        _pipeCts?.Cancel();
        _engine?.Dispose();
        base.OnExit(e);
    }
}
