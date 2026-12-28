using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Zashik.Core;

public sealed class RingGaugeControl : FrameworkElement
{
    private double _value;
    private string _centerText = "0%";
    private System.Windows.Media.Color _ringColor = System.Windows.Media.Color.FromRgb(30, 158, 115);
    private readonly System.Windows.Media.Color _trackColor = System.Windows.Media.Color.FromRgb(235, 240, 245);
    private readonly System.Windows.Media.Typeface _typeface = new(
        new System.Windows.Media.FontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    public double StrokeThickness { get; set; } = 5.0;

    public void SetState(double percent, string centerText, System.Windows.Media.Color color)
    {
        double clamped = Math.Clamp(percent, 0.0, 100.0);
        if (Math.Abs(_value - clamped) < 0.05 && _centerText == centerText && _ringColor == color)
            return;

        _value = clamped;
        _centerText = centerText;
        _ringColor = color;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 16) return;

        var center = new System.Windows.Point(ActualWidth / 2.0, ActualHeight / 2.0);
        double radius = (size - StrokeThickness) / 2.0;
        if (radius <= 2) return;

        var trackBrush = new SolidColorBrush(_trackColor);
        trackBrush.Freeze();
        var trackPen = new System.Windows.Media.Pen(trackBrush, StrokeThickness);
        trackPen.Freeze();
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        if (_value > 0.4)
        {
            var ringBrush = new SolidColorBrush(_ringColor);
            ringBrush.Freeze();
            var ringPen = new System.Windows.Media.Pen(ringBrush, StrokeThickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            ringPen.Freeze();

            if (_value >= 99.6)
            {
                dc.DrawEllipse(null, ringPen, center, radius, radius);
            }
            else
            {
                double startAngle = -90.0;
                double sweepAngle = (_value / 100.0) * 360.0;
                double startRad = startAngle * Math.PI / 180.0;
                double endRad = (startAngle + sweepAngle) * Math.PI / 180.0;

                var startPt = new System.Windows.Point(
                    center.X + radius * Math.Cos(startRad),
                    center.Y + radius * Math.Sin(startRad));
                var endPt = new System.Windows.Point(
                    center.X + radius * Math.Cos(endRad),
                    center.Y + radius * Math.Sin(endRad));

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(startPt, false, false);
                    ctx.ArcTo(
                        endPt,
                        new System.Windows.Size(radius, radius),
                        0,
                        sweepAngle > 180.0,
                        SweepDirection.Clockwise,
                        true,
                        false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, ringPen, geo);
            }
        }

        var textBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85));
        textBrush.Freeze();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double fontSize = _centerText.Length <= 3 ? 12.6 : _centerText.Length == 4 ? 10.8 : 9.8;

        var ft = new FormattedText(
            _centerText,
            CultureInfo.InvariantCulture,
            System.Windows.FlowDirection.LeftToRight,
            _typeface,
            fontSize,
            textBrush,
            dpi);

        dc.DrawText(ft, new System.Windows.Point(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0));
    }
}
