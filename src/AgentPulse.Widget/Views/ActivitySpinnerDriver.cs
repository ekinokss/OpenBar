using AgentPulse.Core.Presentation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AgentPulse.Widget.Views;

/// <summary>
/// One lightweight dispatcher timer shared by the flyout and preview. It only
/// updates spinner glyph Text properties; no row, flyout or provider snapshot is
/// rebuilt for a frame. Targets are grouped so the flyout and preview control
/// only their own visibility: closing the flyout must not pause an
/// independently visible taskbar preview.
/// </summary>
public sealed class ActivitySpinnerDriver : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, List<TextBlock>> _groups = new(StringComparer.Ordinal);
    private readonly SpinnerTargetGroups _targets = new();
    private int _frame;
    private bool _disposed;

    public ActivitySpinnerDriver(DispatcherQueue dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (!dispatcher.HasThreadAccess)
        {
            throw new InvalidOperationException("The spinner driver must be created on the UI thread.");
        }

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(ActivitySpinner.FrameIntervalMilliseconds),
        };
        _timer.Tick += (_, _) => OnTick();
    }

    public void SetTargets(string group, IEnumerable<TextBlock> targets)
    {
        if (_disposed)
        {
            return;
        }

        var list = targets
            .Where(target => target is not null)
            .Distinct()
            .ToList();
        _groups[group] = list;
        _targets.SetTargets(group, list.Count);
        ApplyFrame();
        Synchronize();
    }

    public void SetGroupVisible(string group, bool visible)
    {
        if (_disposed)
        {
            return;
        }

        _targets.SetVisible(group, visible);
        Synchronize();
    }

    public void RemoveGroup(string group)
    {
        if (_disposed)
        {
            return;
        }

        _groups.Remove(group);
        _targets.RemoveGroup(group);
        Synchronize();
    }

    public void Stop()
    {
        _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _groups.Clear();
        _targets.Clear();
    }

    private void OnTick()
    {
        if (_disposed)
        {
            _timer.Stop();
            return;
        }

        if (!_targets.ShouldAnimate(ReducedMotion.AnimationsEnabled))
        {
            _timer.Stop();
            _frame = 0;
            ApplyFrame();
            return;
        }

        _frame = ActivitySpinner.NextFrame(_frame);
        ApplyFrame();
    }

    private void Synchronize()
    {
        if (!_targets.ShouldAnimate(ReducedMotion.AnimationsEnabled))
        {
            _timer.Stop();
            if (!ReducedMotion.AnimationsEnabled)
            {
                _frame = 0;
                ApplyFrame();
            }

            return;
        }

        ApplyFrame();
        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    private void ApplyFrame()
    {
        var text = ActivitySpinner.FrameAt(_frame);
        foreach (var group in _groups)
        {
            if (!_targets.IsVisible(group.Key))
            {
                continue;
            }

            foreach (var target in group.Value)
            {
                if (!string.Equals(target.Text, text, StringComparison.Ordinal))
                {
                    target.Text = text;
                }
            }
        }
    }
}
