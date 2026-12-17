using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    /// <summary>
    /// 极轻量的共享动效时钟：只在有动画进行时运行（约 60fps），全部动画结束后自动停表，
    /// 不给静止界面增加任何定时器开销。动画本身由控件实现 <see cref="IAnimated"/>。
    /// </summary>
    internal static class FluentMotion
    {
        internal interface IAnimated
        {
            /// <summary>推进一帧（seconds 为本帧时长）；返回 false 表示动画结束。</summary>
            bool Advance(double seconds);
        }

        private static readonly Timer timer = new Timer { Interval = 15 };
        private static readonly List<IAnimated> active = new List<IAnimated>();
        private static long lastTick;

        static FluentMotion() { timer.Tick += OnTick; }

        internal static void Play(IAnimated target)
        {
            if(target == null) return;
            for(int i = 0; i < active.Count; i++) if(ReferenceEquals(active[i], target)) return;
            active.Add(target);
            if(!timer.Enabled)
            {
                lastTick = Environment.TickCount64;
                timer.Start();
            }
        }

        internal static void Cancel(IAnimated target)
        {
            for(int i = active.Count - 1; i >= 0; i--) if(ReferenceEquals(active[i], target)) active.RemoveAt(i);
            if(active.Count == 0) timer.Stop();
        }

        private static void OnTick(object sender, EventArgs e)
        {
            long now = Environment.TickCount64;
            double seconds = Math.Min(0.05, Math.Max(0.001, (now - lastTick) / 1000.0));
            lastTick = now;
            for(int i = active.Count - 1; i >= 0; i--)
            {
                bool keep;
                try { keep = active[i].Advance(seconds); }
                catch(Exception) { keep = false; }
                if(!keep) active.RemoveAt(i);
            }
            if(active.Count == 0) timer.Stop();
        }
    }

    /// <summary>WinUI 风格的快速缓出曲线与颜色混合工具。</summary>
    internal static class FluentEase
    {
        /// <summary>三次缓出：1-(1-t)^3，贴合 WinUI 的快速进入、柔和收尾。</summary>
        internal static double Out(double t)
        {
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            double u = 1 - t;
            return 1 - u * u * u;
        }

        /// <summary>按本帧时长把进度推向目标值；速度对应约 120ms 走完全程。</summary>
        internal static double Approach(double current, double target, double seconds, double duration = 0.12)
        {
            double step = seconds / Math.Max(0.01, duration);
            if(current < target) return Math.Min(target, current + step);
            if(current > target) return Math.Max(target, current - step);
            return target;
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
    }
}
