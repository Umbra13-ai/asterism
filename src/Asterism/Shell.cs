using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Asterism.Core;

namespace Asterism;

/// <summary>What the views need from the main window.</summary>
public interface IHubShell
{
    AsterismEngine Engine { get; }
    /// <summary>Opens the owner's inbox panel (or brings it forward).</summary>
    void ShowOwnerInbox();
    ScheduleSnapshot Schedules { get; }
    Window Window { get; }
    /// <summary>The status snapshot from the last refresh.</summary>
    HubStatusSnapshot Snapshot { get; }
    void ShowToast(string message);
    void Navigate(string view);
    void OpenRecipient(string recipientId);
    void OpenGroup(string groupId);
    /// <summary>Opens New Scheduled Wake, with the agent or group preselected when given.</summary>
    void NewSchedule(string? target, bool isGroup);
    void EditSchedule(ScheduleConfig schedule);
    /// <summary>Opens Give an agent access, with the agent preselected when given.</summary>
    void GiveAccess(string? agent);
    /// <summary>Opens the Activity page with one alert expanded.</summary>
    void ShowActivity(string alertId);
    void ShowRecipientMenu(string recipientId, FrameworkElement placementTarget, bool atMouse);
    void AddRecipient();
    void ToggleRecipientEnabled(string recipientId);
    void DuplicateRecipient(string recipientId);
    void DeleteRecipient(string recipientId);
    void RenameRecipient(string recipientId);
    void OpenLog();
    /// <summary>Pauses or resumes alerts, as the sidebar button does.</summary>
    void TogglePause();
    /// <summary>Turns the wake limits on or off, as the sidebar switch does.</summary>
    void SetWakeLimits(bool on);
    /// <summary>Sends a harmless test alert to one agent.</summary>
    void SendTestAlert(string recipientId);
    /// <summary>Writes a welcome note into the agent's home folder: what Asterism is, its folders and how to reply. It alerts the agent too.</summary>
    void SendWelcomeNote(string recipientId);
    /// <summary>Opens Settings at one section: general, alerts, email, integrations or advanced.</summary>
    void ShowSettings(string section);
    /// <summary>Applies a settings change; on refusal shows the reason as a toast and returns false.</summary>
    bool UpdateConfig(Action<HubConfig> change);
    /// <summary>Refreshes every view from the engine now.</summary>
    void RefreshNow();
    Task<DiscoveredSession?> PickSessionAsync(string kind, string platformLabel, List<(string Label, string Path)> pinned);
    void CopyToClipboard(string text, string toast);
    /// <summary>A newer release found by the update check (not one the user skipped), or null.</summary>
    UpdateInfo? AvailableUpdate { get; }
    string UpdateStatus { get; }
    /// <summary>While an update downloads, a line such as "Downloading Asterism 1.0.7… 40%"; otherwise null.</summary>
    string? UpdateProgress { get; }
    void CheckForUpdatesNow();
    void InstallUpdate();
    void SkipUpdate();
}

/// <summary>The glowing status dot: green and pulsing while running, amber when paused, red when something needs attention.</summary>
public sealed class PulseDot : Decorator
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(string), typeof(PulseDot), new PropertyMetadata("running", (d, _) => ((PulseDot)d).Apply()));

    /// <summary>running, paused or attention.</summary>
    public string State
    {
        get => (string)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private readonly Ellipse _dot = new() { Width = 8, Height = 8 };
    private readonly DropShadowEffect _glow = new() { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.9 };
    private readonly ScaleTransform _scale = new(1, 1, 4, 4);
    private Storyboard? _pulse;

    public PulseDot()
    {
        VerticalAlignment = VerticalAlignment.Center;
        _dot.Effect = _glow;
        _dot.RenderTransform = _scale;
        Child = _dot;
        Loaded += (_, _) => { ThemeHelper.ThemeChanged += Apply; Apply(); };
        Unloaded += (_, _) => { ThemeHelper.ThemeChanged -= Apply; _pulse?.Stop(this); };
    }

    private void Apply()
    {
        var key = State switch { "paused" => "AmberBrush", "attention" => "RedBrush", _ => "GreenBrush" };
        _dot.SetResourceReference(Shape.FillProperty, key);
        if (TryFindResource(key) is SolidColorBrush b) _glow.Color = b.Color;

        _pulse?.Stop(this);
        _dot.Opacity = 1;
        _scale.ScaleX = _scale.ScaleY = 1;
        if (State == "paused" || !IsLoaded) return;

        var duration = new Duration(TimeSpan.FromSeconds(1.1));
        var fade = new DoubleAnimation(1, 0.55, duration) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        var shrinkX = new DoubleAnimation(1, 0.88, duration) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        var shrinkY = shrinkX.Clone();
        Storyboard.SetTarget(fade, _dot);
        Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        Storyboard.SetTarget(shrinkX, _dot);
        Storyboard.SetTargetProperty(shrinkX, new PropertyPath("RenderTransform.ScaleX"));
        Storyboard.SetTarget(shrinkY, _dot);
        Storyboard.SetTargetProperty(shrinkY, new PropertyPath("RenderTransform.ScaleY"));
        _pulse = new Storyboard();
        _pulse.Children.Add(fade);
        _pulse.Children.Add(shrinkX);
        _pulse.Children.Add(shrinkY);
        _pulse.Begin(this, true);
    }
}
