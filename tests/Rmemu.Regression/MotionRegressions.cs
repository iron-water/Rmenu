using Rmemu.Ui;
using System;

internal static partial class Program
{
    /// <summary>动效引擎：贝塞尔曲线端点/单调性/缓出方向、时间基补间与中途反向。纯数学，不需要窗口。</summary>
    private static void RunMotionRegressions()
    {
        Check(FluentCurve.Standard.Evaluate(0) == 0 && FluentCurve.Standard.Evaluate(1) == 1, "easing curves pin both endpoints");
        Check(FluentCurve.Standard.Evaluate(-1) == 0 && FluentCurve.Standard.Evaluate(2) == 1, "easing curves clamp out-of-range time");
        double mid = FluentCurve.Standard.Evaluate(0.5);
        Check(mid > 0.55 && mid < 1.0, "curveDecelerateMax (0.1,0.9,0.2,1) is fast-out slow-in: mid=" + mid.ToString("F3"));
        double enterMid = FluentCurve.Enter.Evaluate(0.5);
        Check(enterMid > 0.75 && mid > enterMid, "both decelerating curves are well past half-way at mid duration (enter=" + enterMid.ToString("F3") + ", standard=" + mid.ToString("F3") + ")");
        double exitMid = FluentCurve.Exit.Evaluate(0.5);
        Check(exitMid < 0.25 && exitMid > 0, "the WinUI exit curve starts slow and accelerates: mid=" + exitMid.ToString("F3"));
        double last = 0;
        bool monotonic = true;
        for(int i = 1; i <= 100; i++)
        {
            double value = FluentCurve.Standard.Evaluate(i / 100.0);
            if(value < last - 1e-9) monotonic = false;
            last = value;
        }
        Check(monotonic, "easing curve progress is monotonic");

        var tween = new FluentTween();
        tween.Snap(0);
        tween.Start(1, FluentCurve.Standard, 0.2, 10.0);
        Check(tween.Running && Math.Abs(tween.Value) < 1e-9, "a started tween begins at its current value");
        bool running = tween.Advance(10.1);
        Check(running && tween.Value > 0.5 && tween.Value < 1.0, "a time-based tween is already eased past half-way at half duration: " + tween.Value.ToString("F3"));
        Check(!tween.Advance(10.2) && tween.Value == 1, "a tween lands exactly on its target when the duration elapses");

        // 中途反向：从当前值出发，不跳回起点也不跳到终点。
        tween.Snap(0);
        tween.Start(1, FluentCurve.Standard, 0.2, 0);
        tween.Advance(0.1);
        double atReverse = tween.Value;
        tween.Start(0, FluentCurve.Standard, 0.2, 0.1);
        Check(tween.Running && tween.Value == atReverse, "retargeting mid-flight continues from the current value");
        tween.Advance(0.2);
        Check(tween.Value > 0 && tween.Value < atReverse, "a retargeted tween eases back toward the new target");
        tween.Advance(0.3);
        Check(tween.Value == 0 && !tween.Running, "the retargeted tween finishes on the new target");

        // 时长为 0 直接到位（降级路径）。
        var instant = new FluentTween();
        instant.Snap(0);
        instant.Start(1, FluentCurve.Standard, 0, 0);
        Check(!instant.Running && instant.Value == 1, "a zero-duration tween snaps to its target");
    }
}
