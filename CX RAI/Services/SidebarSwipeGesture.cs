using System;

namespace CX_RAI.Services
{
    internal enum SidebarSwipeState
    {
        Pending,
        Dragging,
        Rejected
    }

    internal sealed class SidebarSwipeGesture
    {
        private const double EdgeWidth = 24;
        private const double DirectionThreshold = 12;
        private const double HorizontalDominance = 1.4;
        private double _startX;
        private double _startY;
        private double _width;
        private double _lastX;
        private long _lastTimestamp;
        private double _velocity;

        public SidebarSwipeState State { get; private set; }
        public bool StartedOpen { get; private set; }
        public double Translation { get; private set; }
        public double OpenProgress => _width > 0 ? 1 + Translation / _width : 0;

        public bool Begin(double x, double y, double width, bool isOpen, long timestamp)
        {
            State = SidebarSwipeState.Rejected;
            if (width <= 0 || double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(width))
                return false;

            // Only the outer edge participates; ordinary scrolling and row actions keep their input.
            if ((!isOpen && (x < 0 || x > EdgeWidth)) ||
                (isOpen && (x < width - EdgeWidth || x > width)))
                return false;

            _startX = _lastX = x;
            _startY = y;
            _width = width;
            _lastTimestamp = timestamp;
            _velocity = 0;
            StartedOpen = isOpen;
            Translation = isOpen ? 0 : -width;
            State = SidebarSwipeState.Pending;
            return true;
        }

        public SidebarSwipeState Move(double x, double y, long timestamp)
        {
            if (State == SidebarSwipeState.Rejected)
                return State;

            double dx = x - _startX;
            double dy = Math.Abs(y - _startY);
            double distance = Math.Abs(dx);
            if (State == SidebarSwipeState.Pending)
            {
                if ((dy >= DirectionThreshold && dy >= distance) ||
                    (distance >= DirectionThreshold && (StartedOpen ? dx > 0 : dx < 0)))
                    return State = SidebarSwipeState.Rejected;

                if (distance < DirectionThreshold || distance < dy * HorizontalDominance)
                    return State;

                State = SidebarSwipeState.Dragging;
            }

            long elapsed = timestamp - _lastTimestamp;
            if (elapsed > 0)
                _velocity = (x - _lastX) / elapsed;
            _lastX = x;
            _lastTimestamp = timestamp;
            Translation = Math.Max(-_width, Math.Min(0, (StartedOpen ? 0 : -_width) + dx));
            return State;
        }

        public bool ShouldOpen(long timestamp)
        {
            if (State != SidebarSwipeState.Dragging)
                return StartedOpen;

            double distance = Math.Abs(_lastX - _startX);
            bool recentFlick = timestamp - _lastTimestamp <= 100 && distance >= 40 && Math.Abs(_velocity) >= 0.45;
            return recentFlick ? _velocity > 0 : OpenProgress >= 0.45;
        }
    }
}
