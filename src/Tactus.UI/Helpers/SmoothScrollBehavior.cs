using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Tactus.UI.Helpers;

public static class SmoothScrollBehavior
{
    private const double DurationSeconds = 0.100;
    private const double StopThreshold = 0.35;

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SmoothScrollBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(ScrollAnimationState),
            typeof(SmoothScrollBehavior),
            new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer scrollViewer)
            return;

        if ((bool)e.NewValue)
            Attach(scrollViewer);
        else
            Detach(scrollViewer);
    }

    private static void Attach(ScrollViewer sv)
    {
        if (sv.GetValue(StateProperty) is ScrollAnimationState)
            return;

        var state = new ScrollAnimationState(sv);
        sv.SetValue(StateProperty, state);

        sv.PreviewMouseWheel += OnPreviewMouseWheel;
        sv.ScrollChanged += OnScrollChanged;
        sv.PreviewKeyDown += OnPreviewKeyDown;
        sv.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        sv.Unloaded += OnUnloaded;
    }

    private static void Detach(ScrollViewer sv)
    {
        if (sv.GetValue(StateProperty) is not ScrollAnimationState state)
            return;

        state.Stop();
        sv.PreviewMouseWheel -= OnPreviewMouseWheel;
        sv.ScrollChanged -= OnScrollChanged;
        sv.PreviewKeyDown -= OnPreviewKeyDown;
        sv.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        sv.Unloaded -= OnUnloaded;
        sv.ClearValue(StateProperty);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer sv && sv.GetValue(StateProperty) is ScrollAnimationState state)
            state.Stop();
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ScrollViewer sv &&
            sv.GetValue(StateProperty) is ScrollAnimationState state &&
            state.IsAnimating &&
            IsInsideScrollBar(e.OriginalSource as DependencyObject, sv))
        {
            state.Stop();
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.GetValue(StateProperty) is not ScrollAnimationState state || !state.IsAnimating)
            return;

        if (e.Key is Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Up or Key.Down)
            state.Stop();
    }

    private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.GetValue(StateProperty) is not ScrollAnimationState state)
            return;

        if (state.IsApplyingOffset)
            return;

        if (!state.IsAnimating)
        {
            state.SyncToCurrent();
            return;
        }

        if (Math.Abs(e.VerticalChange) > 0.5 && Math.Abs(sv.VerticalOffset - state.LastAppliedOffset) > 0.5)
        {
            state.Stop();
            return;
        }

        if (Math.Abs(e.ExtentHeightChange) > 0.5 || Math.Abs(e.ViewportHeightChange) > 0.5)
            state.ClampTarget();
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv || sv.GetValue(StateProperty) is not ScrollAnimationState state)
            return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            return;

        if (sv.TemplatedParent is TextBoxBase)
            return;

        if (sv.ComputedVerticalScrollBarVisibility == Visibility.Collapsed || sv.ScrollableHeight <= 0)
            return;

        if (!IsPixelScrollable(sv))
            return;

        if (HasScrollableDescendant(e.OriginalSource as DependencyObject, sv, e.Delta))
            return;

        var lines = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines : 3;
        var pixelsPerNotch = Math.Max(48.0, lines * 20.0);
        var step = -(e.Delta / 120.0) * pixelsPerNotch;

        var current = sv.VerticalOffset;
        if ((step < 0 && current <= 0 && !state.IsAnimating) ||
            (step > 0 && current >= sv.ScrollableHeight && !state.IsAnimating))
        {
            return;
        }

        e.Handled = true;
        state.AddDelta(step);
    }

    private static bool IsPixelScrollable(ScrollViewer sv)
    {
        if (!sv.CanContentScroll)
            return true;

        if (sv.TemplatedParent is DependencyObject templatedParent)
            return VirtualizingPanel.GetScrollUnit(templatedParent) == ScrollUnit.Pixel;

        return false;
    }

    private static bool HasScrollableDescendant(DependencyObject? source, ScrollViewer ancestor, int wheelDelta)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, ancestor))
        {
            if (current is ScrollViewer inner && inner.ScrollableHeight > 0.5)
            {
                bool scrollingUp = wheelDelta > 0;
                bool canScrollInner = scrollingUp
                    ? inner.VerticalOffset > 0.5
                    : inner.VerticalOffset < inner.ScrollableHeight - 0.5;
                if (canScrollInner)
                    return true;
            }
            else if (current is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }

            current = GetParentObject(current);
        }

        return false;
    }

    private static bool IsInsideScrollBar(DependencyObject? source, ScrollViewer ancestor)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, ancestor))
        {
            if (current is ScrollBar or Thumb)
                return true;

            current = GetParentObject(current);
        }

        return false;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(child);
            if (visualParent is not null)
                return visualParent;
        }

        return LogicalTreeHelper.GetParent(child);
    }

    private sealed class ScrollAnimationState
    {
        private readonly ScrollViewer _sv;
        private double _startOffset;
        private double _targetOffset;
        private double _lastAppliedOffset;
        private long _startTimestamp;
        private bool _isAnimating;

        public ScrollAnimationState(ScrollViewer sv)
        {
            _sv = sv;
            _lastAppliedOffset = sv.VerticalOffset;
            _targetOffset = sv.VerticalOffset;
        }

        public bool IsAnimating => _isAnimating;
        public bool IsApplyingOffset { get; private set; }
        public double LastAppliedOffset => _lastAppliedOffset;

        public void SyncToCurrent()
        {
            _lastAppliedOffset = _sv.VerticalOffset;
            _targetOffset = _sv.VerticalOffset;
        }

        public void ClampTarget()
        {
            _targetOffset = Math.Clamp(_targetOffset, 0, _sv.ScrollableHeight);
        }

        public void AddDelta(double delta)
        {
            var current = _sv.VerticalOffset;
            var max = _sv.ScrollableHeight;
            if (max <= 0)
            {
                Stop();
                return;
            }

            double nextTarget;
            if (_isAnimating)
            {
                var currentDirection = Math.Sign(_targetOffset - current);
                var incomingDirection = Math.Sign(delta);
                if (currentDirection != 0 && incomingDirection != 0 && currentDirection != incomingDirection)
                    nextTarget = current + delta;
                else
                    nextTarget = _targetOffset + delta;
            }
            else
            {
                nextTarget = current + delta;
            }

            nextTarget = Math.Clamp(nextTarget, 0, max);
            if (Math.Abs(nextTarget - current) < StopThreshold)
            {
                Stop();
                return;
            }

            _startOffset = current;
            _targetOffset = nextTarget;
            _startTimestamp = Stopwatch.GetTimestamp();

            if (!_isAnimating)
            {
                _isAnimating = true;
                CompositionTarget.Rendering += OnRendering;
            }
        }

        public void Stop()
        {
            if (_isAnimating)
            {
                _isAnimating = false;
                CompositionTarget.Rendering -= OnRendering;
            }

            SyncToCurrent();
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_isAnimating)
                return;

            var max = _sv.ScrollableHeight;
            if (max <= 0)
            {
                Stop();
                return;
            }

            _targetOffset = Math.Clamp(_targetOffset, 0, max);

            var elapsedSeconds = (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency;
            var t = Math.Clamp(elapsedSeconds / DurationSeconds, 0.0, 1.0);
            var inv = 1.0 - t;
            var eased = 1.0 - (inv * inv * inv);
            var nextOffset = _startOffset + ((_targetOffset - _startOffset) * eased);

            bool done = t >= 1.0 || Math.Abs(_targetOffset - nextOffset) < StopThreshold;
            var applied = done ? _targetOffset : nextOffset;

            IsApplyingOffset = true;
            try
            {
                _lastAppliedOffset = applied;
                _sv.ScrollToVerticalOffset(applied);
            }
            finally
            {
                IsApplyingOffset = false;
            }

            if (done)
                Stop();
        }
    }
}
