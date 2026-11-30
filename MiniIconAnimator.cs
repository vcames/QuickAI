using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace QuickAI
{
    /// <summary>
    /// Idle animation for the mini icon: breathing scale, glow pulse and a slow periodic spin.
    /// Hovering switches to a continuous fast spin; leaving eases the angle back to zero and
    /// resumes breathing. Only the icon's own Transform and Opacity are touched, never the
    /// window position or size.
    /// </summary>
    public sealed class MiniIconAnimator
    {
        private readonly FrameworkElement _glow;
        private readonly ScaleTransform _scale;
        private readonly RotateTransform _rotate;
        private readonly Func<bool> _canAnimate;

        private readonly int _minIntervalMs;
        private readonly int _maxIntervalMs;
        private readonly double _breathScale;
        private readonly int _rotateEveryN;

        private DispatcherTimer? _timer;
        private readonly Random _rng = new();
        private int _count;
        private bool _running;
        private bool _isSpinning;

        public MiniIconAnimator(
            FrameworkElement glow,
            ScaleTransform scale,
            RotateTransform rotate,
            Func<bool> canAnimate,
            int minIntervalMs = 4000,
            int maxIntervalMs = 9000,
            double breathScale = 1.08,
            int rotateEveryN = 3)
        {
            _glow = glow ?? throw new ArgumentNullException(nameof(glow));
            _scale = scale ?? throw new ArgumentNullException(nameof(scale));
            _rotate = rotate ?? throw new ArgumentNullException(nameof(rotate));
            _canAnimate = canAnimate ?? (() => true);
            _minIntervalMs = minIntervalMs;
            _maxIntervalMs = Math.Max(minIntervalMs, maxIntervalMs);
            _breathScale = breathScale;
            _rotateEveryN = rotateEveryN;
        }

        public void Start()
        {
            _running = true;
            RestartTimerIfIdle();
        }

        public void Stop()
        {
            _running = false;
            _isSpinning = false;
            _timer?.Stop();

            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            _glow.BeginAnimation(UIElement.OpacityProperty, null);
            _scale.ScaleX = _scale.ScaleY = 1;
            _rotate.Angle = 0;
            _glow.Opacity = 0;
        }

        /// <summary>Mouse entered the icon: start a continuous fast spin plus a glow pulse and pause the breathing animation.</summary>
        public void StartSpin()
        {
            if (_isSpinning) return;
            _isSpinning = true;
            _timer?.Stop();

            double start = _rotate.Angle;
            _rotate.BeginAnimation(RotateTransform.AngleProperty, null);

            // Spin: 600 ms per revolution, forever.
            var spin = new DoubleAnimation(start, start + 360, TimeSpan.FromMilliseconds(600))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _rotate.BeginAnimation(RotateTransform.AngleProperty, spin);

            // Glow pulse: same 600 ms cadence as the spin, like an energy ring waking up.
            var glowPulse = new DoubleAnimation(0.15, 0.95, TimeSpan.FromMilliseconds(600))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _glow.BeginAnimation(UIElement.OpacityProperty, glowPulse);
        }

        /// <summary>Mouse left the icon: stop the spin, ease the angle back to zero, fade the glow out and resume breathing.</summary>
        public void StopSpin()
        {
            if (!_isSpinning) return;
            _isSpinning = false;

            double current = _rotate.Angle;
            _rotate.BeginAnimation(RotateTransform.AngleProperty, null);

            double baseAngle = Math.Floor(current / 360) * 360;
            double frac = current - baseAngle;
            double dest = frac > 180 ? baseAngle + 360 : baseAngle;

            var reset = new DoubleAnimation(current, dest, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            reset.Completed += (_, __) =>
            {
                _rotate.Angle = 0;
                _rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            };
            _rotate.BeginAnimation(RotateTransform.AngleProperty, reset);

            // Glow fades out over 150 ms, in sync with the angle reset.
            var glowOff = new DoubleAnimation(_glow.Opacity, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            _glow.BeginAnimation(UIElement.OpacityProperty, glowOff);

            RestartTimerIfIdle();
        }

        private void RestartTimerIfIdle()
        {
            if (_running && !_isSpinning)
            {
                _timer ??= new DispatcherTimer();
                _timer.Tick -= OnTick;
                _timer.Tick += OnTick;
                _timer.Interval = NextInterval();
                _timer.Start();
            }
            else
            {
                _timer?.Stop();
            }
        }

        private TimeSpan NextInterval() =>
            TimeSpan.FromMilliseconds(_rng.Next(_minIntervalMs, _maxIntervalMs + 1));

        private void OnTick(object? s, EventArgs e)
        {
            if (!_running || _isSpinning) return;
            _timer!.Interval = NextInterval();
            if (!_canAnimate()) return;
            PlayBreath();
        }

        private void PlayBreath()
        {
            _count++;
            var dur  = TimeSpan.FromMilliseconds(1100);
            var mid  = TimeSpan.FromMilliseconds(450);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };

            var sx = new DoubleAnimationUsingKeyFrames();
            sx.KeyFrames.Add(new EasingDoubleKeyFrame(1.00, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            sx.KeyFrames.Add(new EasingDoubleKeyFrame(_breathScale, KeyTime.FromTimeSpan(mid), ease));
            sx.KeyFrames.Add(new EasingDoubleKeyFrame(1.00, KeyTime.FromTimeSpan(dur), ease));
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, sx);

            var glow = new DoubleAnimationUsingKeyFrames();
            glow.KeyFrames.Add(new EasingDoubleKeyFrame(0.00, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            glow.KeyFrames.Add(new EasingDoubleKeyFrame(0.85, KeyTime.FromTimeSpan(mid), ease));
            glow.KeyFrames.Add(new EasingDoubleKeyFrame(0.00, KeyTime.FromTimeSpan(dur), ease));
            _glow.BeginAnimation(UIElement.OpacityProperty, glow);

            if (_rotateEveryN > 0 && _count % _rotateEveryN == 0)
            {
                var rot = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                };
                _rotate.BeginAnimation(RotateTransform.AngleProperty, rot);
            }
        }
    }
}