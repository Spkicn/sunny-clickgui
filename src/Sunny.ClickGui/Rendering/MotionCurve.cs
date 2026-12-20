namespace Sunny.ClickGui.Rendering;

public readonly struct CubicBezier
{
    private readonly double _x1, _y1, _x2, _y2;

    public CubicBezier(double x1, double y1, double x2, double y2)
    {
        _x1 = x1;
        _y1 = y1;
        _x2 = x2;
        _y2 = y2;
    }

    public static readonly CubicBezier EaseOut = new(0.16, 1.0, 0.30, 1.0);
    public static readonly CubicBezier EaseInOut = new(0.40, 0.0, 0.20, 1.0);
    public static readonly CubicBezier EaseExit = new(0.32, 0.0, 0.67, 0.0);
    public static readonly CubicBezier EaseSpring = new(0.18, 1.06, 0.32, 1.0);
    public static readonly CubicBezier EaseTactile = new(0.24, 1.20, 0.42, 1.0);

    public double Eval(double t)
    {
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;

        double lo = 0.0, hi = 1.0;
        for (int i = 0; i < 14; i++)
        {
            double mid = (lo + hi) * 0.5;
            double x = Sample(_x1, _x2, mid);
            if (x < t) lo = mid;
            else hi = mid;
        }
        return Sample(_y1, _y2, (lo + hi) * 0.5);
    }

    private static double Sample(double p1, double p2, double u)
    {
        double inv = 1.0 - u;
        return 3.0 * inv * inv * u * p1 + 3.0 * inv * u * u * p2 + u * u * u;
    }
}

public sealed class ScalarAnim
{
    public double Value { get; private set; }
    public double Target { get; private set; }
    public bool IsAnimating { get; private set; }

    private double _from;
    private double _durationMs;
    private long _startTick;
    private CubicBezier _curve = CubicBezier.EaseOut;

    public ScalarAnim(double initial = 0.0)
    {
        Value = Target = _from = initial;
    }

    public void Snap(double val)
    {
        Value = Target = _from = val;
        IsAnimating = false;
    }

    public void AnimateTo(double target, double durationMs, CubicBezier curve, long nowMs)
    {
        if (Math.Abs(Target - target) < 0.0005 && (IsAnimating || Math.Abs(Value - target) < 0.0005))
        {
            return;
        }
        double dist = Math.Abs(target - Value);
        double scaledMs = Math.Max(45.0, durationMs * Math.Clamp(dist, 0.25, 1.0));
        _from = Value;
        Target = target;
        _durationMs = scaledMs;
        _curve = curve;
        _startTick = nowMs;
        IsAnimating = true;
    }

    public bool Step(long nowMs)
    {
        if (!IsAnimating) return false;
        double t = (nowMs - _startTick) / _durationMs;
        if (t >= 1.0)
        {
            Value = Target;
            IsAnimating = false;
            return true;
        }
        double e = _curve.Eval(Math.Clamp(t, 0.0, 1.0));
        Value = _from + (Target - _from) * e;
        return true;
    }
}
