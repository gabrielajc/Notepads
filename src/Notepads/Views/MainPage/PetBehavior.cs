namespace Notepads.Views.MainPage
{
    using System;

    // All positions are relative to the pet canvas. Time is monotonic, in milliseconds.
    internal sealed class PetBehavior
    {
        private const long SleepDelay = 10000;
        private long _sleepAt;
        private double _lastX = double.NaN;
        private double _lastY = double.NaN;

        internal int LookX { get; private set; }
        internal int LookY { get; private set; }

        internal void Reset(long now)
        {
            CenterEyes();
            _sleepAt = now + SleepDelay;
        }

        internal long Remaining(long now) => Math.Max(0, _sleepAt - now);

        internal void CenterEyes()
        {
            _lastX = _lastY = double.NaN;
            LookX = LookY = 0;
        }

        internal bool Move(double x, double y, long now)
        {
            // Windows can report pointer events without any actual movement.
            if (x == _lastX && y == _lastY) return false;
            _lastX = x;
            _lastY = y;
            _sleepAt = now + SleepDelay;

            // Round the angle to one of eight directions. Each pupil travels one pixel.
            double dx = x - 16;
            double dy = y - 18.5;
            if (dx * dx + dy * dy < 16)
            {
                LookX = LookY = 0;
            }
            else
            {
                const double step = Math.PI / 4;
                double angle = Math.Round(Math.Atan2(dy, dx) / step) * step;
                LookX = (int)Math.Round(Math.Cos(angle));
                LookY = (int)Math.Round(Math.Sin(angle));
            }
            return true;
        }
    }
}
