using System.Windows;
using System.Windows.Controls;

namespace AdofaiLauncher.App.Controls;

public partial class RangeSlider : UserControl
{
    private bool _syncing;

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(RangeSlider), new PropertyMetadata(0.0, OnRangeChanged));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(RangeSlider), new PropertyMetadata(60.0, OnRangeChanged));

    public static readonly DependencyProperty LowerValueProperty =
        DependencyProperty.Register(nameof(LowerValue), typeof(double), typeof(RangeSlider),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnRangeChanged));

    public static readonly DependencyProperty UpperValueProperty =
        DependencyProperty.Register(nameof(UpperValue), typeof(double), typeof(RangeSlider),
            new FrameworkPropertyMetadata(60.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnRangeChanged));

    public RangeSlider()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncVisuals();
    }

    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double LowerValue { get => (double)GetValue(LowerValueProperty); set => SetValue(LowerValueProperty, value); }
    public double UpperValue { get => (double)GetValue(UpperValueProperty); set => SetValue(UpperValueProperty, value); }

    private static void OnRangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RangeSlider rs)
            rs.SyncVisuals();
    }

    private void LowerSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        var clamped = Math.Min(e.NewValue, UpperValue);
        if (Math.Abs(LowerValue - clamped) > 0.001)
            LowerValue = clamped;
        SyncVisuals();
    }

    private void UpperSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        var clamped = Math.Max(e.NewValue, LowerValue);
        if (Math.Abs(UpperValue - clamped) > 0.001)
            UpperValue = clamped;
        SyncVisuals();
    }

    private void RangeSlider_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateActiveRangeBar();

    private void SyncVisuals()
    {
        _syncing = true;
        try
        {
            var lo = Math.Clamp(LowerValue, Minimum, Maximum);
            var hi = Math.Clamp(UpperValue, lo, Maximum);
            LowerSlider.Value = lo;
            UpperSlider.Value = hi;

            // Keep the thumb that is still movable on top when both meet at an extreme.
            Panel.SetZIndex(LowerSlider, hi <= Minimum + 1 ? 1 : 2);
            Panel.SetZIndex(UpperSlider, hi <= Minimum + 1 ? 2 : 1);
            UpdateActiveRangeBar();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateActiveRangeBar()
    {
        var usableWidth = Math.Max(0, TrackHost.ActualWidth - 16);
        var span = Maximum - Minimum;
        if (span <= 0 || usableWidth <= 0)
        {
            ActiveRangeBar.Width = 0;
            return;
        }

        var startRatio = Math.Clamp((LowerValue - Minimum) / span, 0, 1);
        var endRatio = Math.Clamp((UpperValue - Minimum) / span, startRatio, 1);

        Canvas.SetLeft(ActiveRangeBar, startRatio * usableWidth);
        ActiveRangeBar.Width = Math.Max(0, (endRatio - startRatio) * usableWidth);
    }
}
