using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    /// <summary>
    /// 共享动效时钟（WinUI 3 / Fluent 2 风格）。
    /// - 时间基补间：按单调时钟算进度，掉一帧只会少画一帧、不会改变总时长；旧实现按"每帧加固定步长"，
    ///   计时器一抖速度就忽快忽慢，看起来就是"顿"。
    /// - 缓动曲线：三次贝塞尔，参数取自 Fluent 2 / WinUI 3 的 cubic-bezier 令牌（见 <see cref="FluentCurve"/>）。
    /// - 只在有动画进行时运行，全部结束自动停表；运行时把系统计时器分辨率临时提到 1ms，
    ///   否则 WinForms 计时器受 15.6ms 系统节拍限制，167ms 的过渡只画得到约 8 帧。
    /// </summary>
    public static class FluentMotion
    {
        /// <summary>可动画对象：由控件自己实现，时钟只负责在动画期间按帧回调。</summary>
        public interface IAnimated
        {
            /// <summary><paramref name="now"/> 为 <see cref="Now"/> 的秒数；返回 false 表示没有进行中的动画。</summary>
            bool Advance(double now);
        }

        // WinUI 3 标准时长：ControlFasterAnimationDuration / ControlFastAnimationDuration / ControlNormalAnimationDuration
        internal const double Faster = 0.083;
        internal const double Fast = 0.167;
        internal const double Normal = 0.25;

        // 约 120Hz：60Hz 显示器上足够稳，多余的帧会被 WM_PAINT 自然合并。
        // 不用 System.Windows.Forms.Timer：实测 .NET 11 的 WinForms Timer 即使 timeBeginPeriod(1)
        // 仍按 ~16.5ms 派发，8ms 的间隔会退化成一帧一帧地跳。改由后台线程精确 8ms 节拍，
        // 通过隐藏控件的 BeginInvoke 把一帧送回 UI 线程（带合并，不会堆消息）。
        private const int FrameIntervalMs = 8;
        private const uint GetClientAreaAnimation = 0x1042;

        private static readonly List<IAnimated> active = new List<IAnimated>(); // 只在 UI 线程访问
        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static readonly object clockGate = new object();
        private static readonly Action tickAction = Tick;
        private static Thread clockThread;
        private static volatile bool clockRunning;
        private static bool timerResolutionRaised;
        private static Control dispatcher;
        private static int tickPending;

        /// <summary>单调时钟秒数（与 <see cref="IAnimated.Advance"/> 的 now 同一时基）。</summary>
        internal static double Now => clock.Elapsed.TotalSeconds;

        /// <summary>系统是否允许动效：高对比度或关闭了"显示动画"时直接落到终态（WinUI 同样尊重该设置）。</summary>
        internal static bool AnimationsEnabled
        {
            get
            {
                if(SystemInformation.HighContrast) return false;
                try
                {
                    if(SystemParametersInfo(GetClientAreaAnimation, 0, out bool enabled, 0)) return enabled;
                }
                catch(DllNotFoundException) { }
                catch(EntryPointNotFoundException) { }
                return true;
            }
        }

        internal static void Play(IAnimated target)
        {
            if(target == null) return;
            for(int i = 0; i < active.Count; i++) if(ReferenceEquals(active[i], target)) return;
            EnsureDispatcher();
            active.Add(target);
            StartClock();
        }

        internal static void Cancel(IAnimated target)
        {
            for(int i = active.Count - 1; i >= 0; i--) if(ReferenceEquals(active[i], target)) active.RemoveAt(i);
            if(active.Count == 0) StopClock();
        }

        /// <summary>隐藏的派发控件（只用来把后台节拍送进 UI 消息循环）。必须在 UI 线程调用。</summary>
        private static void EnsureDispatcher()
        {
            if(dispatcher != null && !dispatcher.IsDisposed) return;
            dispatcher = new Control { Name = "FluentMotionDispatcher" };
            IntPtr unused = dispatcher.Handle; // 强制创建消息窗口句柄
        }

        private static void StartClock()
        {
            lock(clockGate)
            {
                clockRunning = true;
                if(clockThread != null && clockThread.IsAlive) return;
                RaiseTimerResolution(true);
                clockThread = new Thread(ClockLoop)
                {
                    IsBackground = true,
                    Name = "Rmenu.FluentMotion"
                };
                clockThread.Start();
            }
        }

        private static void StopClock()
        {
            lock(clockGate)
            {
                clockRunning = false;
                if(clockThread != null && clockThread.IsAlive) clockThread.Join(120);
                clockThread = null;
                Interlocked.Exchange(ref tickPending, 0);
                RaiseTimerResolution(false);
            }
        }

        private static void ClockLoop()
        {
            while(clockRunning)
            {
                Thread.Sleep(FrameIntervalMs);
                if(!clockRunning) break;
                Control target = dispatcher;
                if(target == null || target.IsDisposed) break;
                if(Interlocked.Exchange(ref tickPending, 1) != 0) continue; // 上一帧还没被处理：合并掉
                try { target.BeginInvoke(tickAction); }
                catch(InvalidOperationException) { Interlocked.Exchange(ref tickPending, 0); break; } // 含 ObjectDisposedException
            }
        }

        private static void Tick()
        {
            Interlocked.Exchange(ref tickPending, 0);
            double now = Now;
            for(int i = active.Count - 1; i >= 0; i--)
            {
                bool keep;
                try { keep = active[i].Advance(now); }
                catch(Exception) { keep = false; }
                if(!keep) active.RemoveAt(i);
            }
            if(active.Count == 0) StopClock();
        }

        private static void RaiseTimerResolution(bool enable)
        {
            if(timerResolutionRaised == enable) return;
            try
            {
                if(enable) timeBeginPeriod(1);
                else timeEndPeriod(1);
                timerResolutionRaised = enable;
            }
            catch(DllNotFoundException) { }
            catch(EntryPointNotFoundException) { }
        }

        /// <summary>应用退出时复位时钟状态（成对调用 timeEndPeriod）。</summary>
        internal static void Shutdown()
        {
            StopClock();
            active.Clear();
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);
        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint timeEndPeriod(uint period);
    }

    /// <summary>
    /// 三次贝塞尔缓动曲线：cubic-bezier(x1, y1, x2, y2)，与 Fluent 2 / WinUI 3 的曲线令牌一致。
    /// 参考：Microsoft Learn "Timing and easing"（Controls 标准时长与进入/退出曲线）、Fluent 2 motion tokens。
    /// </summary>
    internal sealed class FluentCurve
    {
        private readonly double x1, y1, x2, y2;

        internal FluentCurve(double x1, double y1, double x2, double y2)
        {
            this.x1 = x1; this.y1 = y1; this.x2 = x2; this.y2 = y2;
        }

        /// <summary>Fluent 2 curveDecelerateMax：cubic-bezier(0.1, 0.9, 0.2, 1)。指针悬停、状态切换的标准曲线：起步快、收尾缓。</summary>
        internal static readonly FluentCurve Standard = new FluentCurve(0.1, 0.9, 0.2, 1);
        /// <summary>WinUI "Fast Out, Slow In"：cubic-bezier(0, 0, 0, 1)。进入场景/出现的元素。</summary>
        internal static readonly FluentCurve Enter = new FluentCurve(0, 0, 0, 1);
        /// <summary>WinUI "Slow Out, Fast In"：cubic-bezier(1, 0, 1, 1)。退出场景/消失的元素。</summary>
        internal static readonly FluentCurve Exit = new FluentCurve(1, 0, 1, 1);
        /// <summary>Fluent 2 curveEasyEase：cubic-bezier(0.33, 0, 0.67, 1)。对称的位移/尺寸变化。</summary>
        internal static readonly FluentCurve EasyEase = new FluentCurve(0.33, 0, 0.67, 1);

        /// <summary>给定归一化时间 t∈[0,1]，返回缓动后的进度。</summary>
        internal double Evaluate(double t)
        {
            if(t <= 0) return 0;
            if(t >= 1) return 1;
            // 先牛顿迭代解 x(u)=t，再取 y(u)。控制点 x∈[0,1] 时 x(u) 单调，收敛稳定。
            double u = t;
            for(int i = 0; i < 8; i++)
            {
                double error = SampleX(u) - t;
                if(Math.Abs(error) < 1e-6) break;
                double derivative = SampleDX(u);
                if(Math.Abs(derivative) < 1e-6) break;
                u -= error / derivative;
                if(u < 0) u = 0; else if(u > 1) u = 1;
            }
            return SampleY(u);
        }

        private double SampleX(double u)
        {
            double v = 1 - u;
            return 3 * v * v * u * x1 + 3 * v * u * u * x2 + u * u * u;
        }
        private double SampleDX(double u)
        {
            double v = 1 - u;
            return 3 * v * v * x1 + 6 * v * u * (x2 - x1) + 3 * u * u * (1 - x2);
        }
        private double SampleY(double u)
        {
            double v = 1 - u;
            return 3 * v * v * u * y1 + 3 * v * u * u * y2 + u * u * u;
        }
    }

    /// <summary>
    /// 时间基补间值：记住起点/终点/起始时刻/时长/曲线，每帧按真实时间求进度。
    /// 中途反向（悬停进出快速切换、连续点击）会从当前值重新出发，不会跳回 0 或跳到终点。
    /// </summary>
    internal struct FluentTween
    {
        private double from, to, current, start, duration;
        private FluentCurve curve;
        private bool running;

        internal double Value => current;
        internal bool Running => running;

        /// <summary>不做动画，直接落到指定值。</summary>
        internal void Snap(double value)
        {
            from = to = current = value;
            running = false;
        }

        /// <summary>开始向 target 过渡；系统关闭动效时直接到位。</summary>
        internal void Start(double target, FluentCurve easing, double seconds, double now)
        {
            if(seconds <= 0 || !FluentMotion.AnimationsEnabled) { Snap(target); return; }
            if(running && Math.Abs(target - to) < 1e-9) return; // 已经在去同一目标
            from = current;
            to = target;
            if(Math.Abs(to - from) < 1e-9) { current = to; running = false; return; }
            curve = easing ?? FluentCurve.Standard;
            duration = seconds;
            start = now;
            running = true;
        }

        /// <summary>推进到 now；返回是否仍在动画中。</summary>
        internal bool Advance(double now)
        {
            if(!running) return false;
            double t = duration <= 0 ? 1 : (now - start) / duration;
            // 容忍浮点误差：差 1e-9 以内视为已到终点，免得为了几乎不可见的一帧多跑一轮。
            if(t >= 1 - 1e-9) { current = to; running = false; return false; }
            if(t < 0) t = 0;
            current = from + (to - from) * curve.Evaluate(t);
            return true;
        }
    }

    /// <summary>颜色混合与轻量缓出工具（沿用旧名，调用点无需改动）。</summary>
    internal static class FluentEase
    {
        internal static double Out(double t)
        {
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            double u = 1 - t;
            return 1 - u * u * u;
        }

        internal static Color Mix(Color from, Color to, double amount)
        {
            if(amount <= 0) return from;
            if(amount >= 1) return to;
            return Color.FromArgb(from.A,
                (int)Math.Round(from.R + (to.R - from.R) * amount),
                (int)Math.Round(from.G + (to.G - from.G) * amount),
                (int)Math.Round(from.B + (to.B - from.B) * amount));
        }

        /// <summary>保留颜色 RGB、只按比例改透明度（用于强调色指示条等淡入淡出）。</summary>
        internal static Color WithAlpha(Color color, double alpha)
        {
            int value = (int)Math.Round(255 * (alpha < 0 ? 0 : alpha > 1 ? 1 : alpha));
            return Color.FromArgb(value, color.R, color.G, color.B);
        }
    }
}
